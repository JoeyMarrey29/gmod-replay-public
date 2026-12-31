using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace GmodDemo.Parser;

/// <summary>
/// Collects events while walking demo packets.
/// </summary>
/// <remarks>
/// Chat in the JSON is engine <c>player_say</c> only
/// (<see href="https://wiki.facepunch.com/gmod/gameevent/player_say">wiki</see>).
/// Custom gamemode chat is Lua <c>net</c> and goes in the net log, not here.
/// </remarks>
public sealed partial class EventCollector
{
    public EventCollector()
    {
        _entityNetworkNames = _precache.NetworkStrings;
        _entities.ClassNamesVersion = _entityNetworkNames;
        _entities.Fires.ResolveClass = index =>
            index is { } i && i > 0 && _entityNetworkNames.TryGetValue(i, out var name) ? name : null;
    }

    private readonly NetMessageWalker _walker = new();
    private readonly NetMessageLog _netLog = new();
    private readonly PerpheadsMessageDecoder _perpheads = new();
    private List<GameEvent> _events = [];
    private readonly List<PacketCommand> _pendingPackets = [];
    private readonly Dictionary<int, string> _entityClass = [];
    private readonly Dictionary<int, int?> _lastHeldWeapon = [];
    private readonly EntityWorld _entities = new();
    private readonly VoiceTrack _voice = new();
    private readonly PrecacheTables _precache = new();
    private readonly List<SoundRow> _sounds = [];
    private readonly Dictionary<int, List<(int Tick, int? PlayerId)>> _slotHistory = [];
    public TempEntityDecoder TempEntities { get; } = new();
    private readonly Gluapack _gluapack = new();
    private GameEventList? _gameEvents;
    private Vec3? _lastOrigin;
    private Vec3? _lastAngles;
    private string? _recorderName;
    private (int Entity, int PlayerId)? _recorderBodyId;
    private bool _tablesLoaded;

    // Entity decoding on a thread of its own (DecodeEntitiesOnThread). The thread owns the
    // entity world, _entityClass and _lastHeldWeapon; its events wait in _entityEvents, each
    // packet's run noted with the place in _events it is spliced into by FinishStream.
    private bool _entitiesOnThread;
    private EntityThread? _entityThread;
    private readonly List<GameEvent> _entityEvents = [];
    private readonly List<(int At, int Start, int End)> _entityRuns = [];
    private IReadOnlyDictionary<int, string> _entityNetworkNames;

    public IReadOnlyList<GameEvent> Events => _events;

    internal void AddEvent(GameEvent gameEvent) => _events.Add(gameEvent);

    /// <summary>Every sound the server started, changed or stopped (svc_Sounds), in order.</summary>
    public IReadOnlyList<SoundRow> Sounds => _sounds;

    public IReadOnlyList<DemoPlayer> Players { get; private set; } = [];

    public EntityWorld Entities => _entities;

    public EntityDecodeStats EntityStats => _entities.Stats;

    public VoiceTrack Voice => _voice;

    public PrecacheTables Precache => _precache;

    public Gluapack Gluapack => _gluapack;

    public NetMessageLog NetLog => _netLog;

    /// <summary>Structured Perpheads messages: networked variables and clothing data.</summary>
    public PerpheadsMessageDecoder Perpheads => _perpheads;

    public GameEventList? GameEvents => _gameEvents;

    public void SetRecorderName(string? name) => _recorderName = name;

    /// <summary>
    /// Decodes entity packets on a thread of their own from here on, beside the rest of each
    /// packet. Their events are put in the event list where they would have been added, by
    /// <see cref="FinishStream"/>; call it once the stream is read, before reading the events or
    /// the entity state.
    /// </summary>
    public void DecodeEntitiesOnThread() => _entitiesOnThread = true;

    /// <summary>Waits for the entity thread and puts its events in place.</summary>
    public void FinishStream()
    {
        if (_entityThread is { } thread)
        {
            _entityThread = null;
            thread.Finish();
        }

        if (_entityRuns.Count == 0)
        {
            return;
        }

        var events = CollectionsMarshal.AsSpan(_events);
        var entityEvents = CollectionsMarshal.AsSpan(_entityEvents);
        var merged = new List<GameEvent>(events.Length + entityEvents.Length);
        var next = 0;
        foreach (var (at, start, end) in _entityRuns)
        {
            merged.AddRange(events[next..at]);
            merged.AddRange(entityEvents[start..end]);
            next = at;
        }

        merged.AddRange(events[next..]);
        _events = merged;
        _entityEvents.Clear();
        _entityRuns.Clear();
    }

    public void AddDataTables(DataTablesCommand command)
    {
        // The entity world is the entity thread's until it has drained.
        if (_entityThread is { } thread)
        {
            _entityThread = null;
            thread.Finish();
        }

        _entities.LoadTables(command.Payload);
        _tablesLoaded = _entities.Tables is { Overflowed: false, Classes.Count: > 0 };
        if (!_tablesLoaded)
        {
            return;
        }

        _entities.Calibrate(_pendingPackets
            .Select(p => (
                p.Tick,
                p.Payload,
                p.Type == DemoCommandType.Packet ? (Vec3?)p.Info.EffectiveViewOrigin : null))
            .ToList());

        foreach (var packet in _pendingPackets)
        {
            QueueEntityPacket(packet);
        }

        _pendingPackets.Clear();
    }

    public void AddConsole(ConsoleCommand command)
    {
        var text = command.Command.Trim();
        if (text.Length == 0)
        {
            return;
        }

        _netLog.AddConsole(command.Tick, text);
        if (IsNoise(text))
        {
            return;
        }

        _events.Add(new ConsoleEvent(command.Tick, text));
    }

    public void AddPacket(PacketCommand packet)
    {
        var mark = Profiler.Now();
        if (packet.Type == DemoCommandType.Packet)
        {
            MaybeAddCamera(packet);
        }
        Profiler.Add("ev:camera", mark);

        if (packet.Type is DemoCommandType.Packet or DemoCommandType.Signon)
        {
            mark = Profiler.Now();
            AddNetMessages(packet);
            Profiler.Add("ev:net_messages", mark);
            mark = Profiler.Now();
            _precache.AddPayload(packet.Payload);
            Profiler.Add("ev:precache", mark);
            if (packet.Type == DemoCommandType.Signon)
            {
                _gameEvents ??= GameEventList.TryFind(packet.Payload);
                _voice.TryReadInitFromPayload(packet.Payload);
            }

            if (_tablesLoaded)
            {
                mark = Profiler.Now();
                QueueEntityPacket(packet);
                Profiler.Add("ev:entities", mark);
            }
            else
            {
                _pendingPackets.Add(packet);
            }
        }
    }

    private void MaybeAddCamera(PacketCommand packet)
    {
        var origin = packet.Info.EffectiveViewOrigin;
        var angles = packet.Info.EffectiveViewAngles;
        if (_lastOrigin is { } previousOrigin && _lastAngles is { } previousAngles
            && NearlyEqual(origin, previousOrigin) && NearlyEqual(angles, previousAngles))
        {
            return;
        }

        _lastOrigin = origin;
        _lastAngles = angles;
        _events.Add(new CameraMoveEvent(packet.Tick, origin, angles));
    }

    private static bool IsNoise(string command)
    {
        // The engine writes this fade command on almost every tick; it is not player input.
        return command.StartsWith("soundfade ", StringComparison.OrdinalIgnoreCase)
            || command.Equals("gameui_preventescapetoshow", StringComparison.OrdinalIgnoreCase)
            || command.Equals("gameui_allowescapetoshow", StringComparison.OrdinalIgnoreCase);
    }

    private static bool NearlyEqual(Vec3 a, Vec3 b) =>
        Math.Abs(a.X - b.X) < 0.01f
        && Math.Abs(a.Y - b.Y) < 0.01f
        && Math.Abs(a.Z - b.Z) < 0.01f;
}
