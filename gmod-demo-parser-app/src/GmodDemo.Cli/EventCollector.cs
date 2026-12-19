using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace GmodDemo.Parser;

/// <summary>
/// Compact gameplay events derived from already-decoded fields. Anything still behind an
/// undecoded bitstream is omitted rather than guessed.
/// </summary>
public abstract record GameEvent(int T, string Type, int? P = null, int? E = null)
{
    // Settable inside the parser: binding sets them on the event itself instead of a copy.
    public int? P { get; internal set; } = P;

    public bool PlayerBindingKnown { get; internal set; }

    /// <summary>Sets the player the event is bound to (only the list of events holds it).</summary>
    internal GameEvent Bind(int? player)
    {
        P = player;
        PlayerBindingKnown = true;
        return this;
    }
}

public sealed record CameraMoveEvent(int T, Vec3 Origin, Vec3 Angles, int? P = null)
    : GameEvent(T, "camera", P);

public sealed record ChatEvent(int T, string Text, int? P = null, int? SenderEntity = null, int? UserId = null, bool TeamOnly = false)
    : GameEvent(T, "chat", P);

public sealed record ConsoleEvent(int T, string Command)
    : GameEvent(T, "console");

public sealed record MoveEvent(int T, int Entity, Vec3 Origin, int? P = null)
    : GameEvent(T, "move", P, Entity);

public sealed record LookEvent(int T, int Entity, Vec3 Angles, int? P = null)
    : GameEvent(T, "look", P, Entity);

public sealed record AnimEvent(int T, int Entity, int? Sequence, float? Cycle, float? PlaybackRate, int? P = null)
    : GameEvent(T, "anim", P, Entity);

public sealed record StateEvent(
    int T,
    int Entity,
    int? Health,
    int? LifeState,
    int? Flags,
    int? Team,
    int? ModelIndex,
    int? Skin,
    int? Body,
    int? P = null) : GameEvent(T, "state", P, Entity);

public sealed record SpawnEvent(
    int T,
    int Entity,
    string ClassName,
    bool IsPlayer,
    int? P = null,
    string? Name = null,
    int? Owner = null,
    bool IsWeapon = false,
    bool IsDoor = false,
    bool IsVehicle = false,
    int? ModelIndex = null,
    int? CreationId = null,
    int? MapCreatedId = null,
    float? CreationTime = null,
    float? ModelScale = null,
    int? RealClassIndex = null,
    int? Parent = null,
    string? GmodString0 = null,
    string? GmodString1 = null,
    string? GmodString2 = null,
    string? GmodString3 = null,
    Vec3? Origin = null,
    int? Health = null,
    string? HeldWeapon = null,
    Vec3? Angles = null,
    int? Skin = null,
    int? Body = null) : GameEvent(T, "spawn", P, Entity);

public sealed record RemoveEvent(int T, int Entity, bool Deleted, int? P = null)
    : GameEvent(T, "remove", P, Entity);

public sealed record WeaponEvent(int T, int Entity, int? Weapon, string? Name, int? P = null)
    : GameEvent(T, "weapon", P, Entity);

public sealed record OwnerEvent(int T, int Entity, int? Owner, string? Name, int? P = null)
    : GameEvent(T, "owner", P, Entity);

public sealed record PlayerVehicleEvent(int T, int Entity, int? Vehicle, int? Parent, int? P = null)
    : GameEvent(T, "playerVehicle", P, Entity);

public sealed record DoorEvent(int T, int Entity, Vec3? Origin, int? DoorState, int? P = null, bool Hidden = false)
    : GameEvent(T, "door", P, Entity);

public sealed record VisibilityEvent(int T, int Entity, bool Hidden)
    : GameEvent(T, "visibility", null, Entity);

/// <summary>A func_breakable_surf breaking, or panels of it falling out (see EntityGlassChange).</summary>
public sealed record GlassEvent(int T, EntityGlassChange Glass)
    : GameEvent(T, "glass", null, Glass.Entity);

/// <summary>A rope entering or changing (see EntityRopeChange).</summary>
public sealed record RopeEvent(int T, EntityRopeChange Rope)
    : GameEvent(T, "rope", null, Rope.Entity);

/// <summary>A physgun beam switching on or off, or taking hold of something (see EntityBeamChange).</summary>
public sealed record BeamEvent(int T, EntityBeamChange Beam)
    : GameEvent(T, "beam", null, Beam.Entity);

public sealed record SourceGameEvent(
    int T,
    int Id,
    string? Name,
    IReadOnlyDictionary<string, object?> Keys,
    int? P = null,
    int? E = null) : GameEvent(T, "game", P, E);

public sealed record VoiceEvent(int T, int Slot, bool Proximity, int Bytes, int? P = null)
    : GameEvent(T, "voice", P);

/// <summary>
/// Collects events while walking demo packets.
/// </summary>
/// <remarks>
/// Chat in the JSON is engine <c>player_say</c> only
/// (<see href="https://wiki.facepunch.com/gmod/gameevent/player_say">wiki</see>).
/// Custom gamemode chat is Lua <c>net</c> and goes in the net log, not here.
/// </remarks>
public sealed class EventCollector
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

    private void QueueEntityPacket(PacketCommand packet)
    {
        var work = new EntityWork(packet, _precache.InstanceBaselines, _precache.NetworkStrings, _events.Count);
        if (_entitiesOnThread)
        {
            (_entityThread ??= new EntityThread(DecodeEntityWork, ApplyEntityWork, ConvertEntityWork)).Add(work);
        }
        else
        {
            _entities.InstanceBaselines = work.InstanceBaselines;
            _entityNetworkNames = work.NetworkNames;
            _entities.ClassNamesVersion = work.NetworkNames;
            AddEntityPacket(work.Packet, _events, null);
        }
    }

    // Entity thread, first stage: reads the packet's updates.
    private EntityWorld.DecodedPacket DecodeEntityWork(EntityWork work)
    {
        _entities.InstanceBaselines = work.InstanceBaselines;
        return _entities.DecodePacket(work.Packet.Payload);
    }

    // Entity thread, second stage: applies them.
    private AppliedEntityPacket ApplyEntityWork(EntityWork work, EntityWorld.DecodedPacket decoded)
    {
        _entityNetworkNames = work.NetworkNames;
        _entities.ClassNamesVersion = work.NetworkNames;
        var applied = ApplyEntityPacket(work.Packet, decoded);
        _entities.Recycle(decoded);
        return applied;
    }

    // Entity thread, third stage: turns the changes into events.
    private void ConvertEntityWork(EntityWork work, AppliedEntityPacket applied)
    {
        var start = _entityEvents.Count;
        ConvertEntityChanges(applied, _entityEvents);
        if (_entityEvents.Count > start)
        {
            _entityRuns.Add((work.EventsBefore, start, _entityEvents.Count));
        }
    }

    private readonly record struct EntityWork(
        PacketCommand Packet,
        IReadOnlyDictionary<int, byte[]> InstanceBaselines,
        IReadOnlyDictionary<int, string> NetworkNames,
        int EventsBefore);

    /// <summary>
    /// Three threads in a line, fed in batches and kept in order: one reads each packet's entity
    /// updates, the next applies them, the last turns the changes into events. The queues after
    /// the first are bounded, so reading stays at most a few thousand packets ahead.
    /// </summary>
    private sealed class EntityThread
    {
        private const int BatchSize = 64;
        private readonly BlockingCollection<List<EntityWork>> _queue = [];
        private readonly BlockingCollection<List<(EntityWork, EntityWorld.DecodedPacket)>> _decoded = new(boundedCapacity: 32);
        private readonly BlockingCollection<List<(EntityWork, AppliedEntityPacket)>> _applied = new(boundedCapacity: 32);
        private readonly Task _decodeTask;
        private readonly Task _applyTask;
        private readonly Task _convertTask;
        private readonly CancellationTokenSource _applyFailed = new();
        private readonly CancellationTokenSource _convertFailed = new();
        private List<EntityWork> _batch = new(BatchSize);

        public EntityThread(
            Func<EntityWork, EntityWorld.DecodedPacket> decode,
            Func<EntityWork, EntityWorld.DecodedPacket, AppliedEntityPacket> apply,
            Action<EntityWork, AppliedEntityPacket> convert)
        {
            _decodeTask = Task.Factory.StartNew(
                () =>
                {
                    try
                    {
                        foreach (var batch in _queue.GetConsumingEnumerable())
                        {
                            var mark = Profiler.Now();
                            var decoded = new List<(EntityWork, EntityWorld.DecodedPacket)>(batch.Count);
                            foreach (var work in batch)
                            {
                                decoded.Add((work, decode(work)));
                            }

                            Profiler.Add("entity_decode_thread", mark);
                            _decoded.Add(decoded, _applyFailed.Token);
                        }
                    }
                    finally
                    {
                        _decoded.CompleteAdding();
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            _applyTask = Task.Factory.StartNew(
                () =>
                {
                    try
                    {
                        foreach (var batch in _decoded.GetConsumingEnumerable())
                        {
                            var mark = Profiler.Now();
                            var applied = new List<(EntityWork, AppliedEntityPacket)>(batch.Count);
                            foreach (var (work, decoded) in batch)
                            {
                                applied.Add((work, apply(work, decoded)));
                            }

                            Profiler.Add("entity_apply_thread", mark);
                            _applied.Add(applied, _convertFailed.Token);
                        }
                    }
                    catch
                    {
                        // Stops the reading thread waiting on a full queue.
                        _applyFailed.Cancel();
                        throw;
                    }
                    finally
                    {
                        _applied.CompleteAdding();
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            _convertTask = Task.Factory.StartNew(
                () =>
                {
                    try
                    {
                        foreach (var batch in _applied.GetConsumingEnumerable())
                        {
                            var mark = Profiler.Now();
                            foreach (var (work, applied) in batch)
                            {
                                convert(work, applied);
                            }

                            Profiler.Add("entity_convert_thread", mark);
                        }
                    }
                    catch
                    {
                        // Stops the applying thread waiting on a full queue.
                        _convertFailed.Cancel();
                        throw;
                    }
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }

        public void Add(EntityWork work)
        {
            _batch.Add(work);
            if (_batch.Count == BatchSize)
            {
                _queue.Add(_batch);
                _batch = new List<EntityWork>(BatchSize);
            }
        }

        public void Finish()
        {
            if (_batch.Count > 0)
            {
                _queue.Add(_batch);
            }

            _queue.CompleteAdding();
            // Every thread is waited for. The failure reported is the last stage's that failed
            // (the stages before it then stop at their next hand-over).
            try
            {
                _convertTask.Wait();
            }
            catch (AggregateException)
            {
            }

            try
            {
                _applyTask.Wait();
            }
            catch (AggregateException)
            {
            }

            try
            {
                _decodeTask.Wait();
            }
            catch (AggregateException)
            {
            }

            if (_convertTask.IsFaulted)
            {
                _convertTask.GetAwaiter().GetResult();
            }

            if (_applyTask.IsFaulted)
            {
                _applyTask.GetAwaiter().GetResult();
            }

            _decodeTask.GetAwaiter().GetResult();
        }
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

    /// <summary>
    /// Fills compact player indexes on events that can be attributed. Camera events belong to
    /// the recorder (matched by demo header client name). Entity events use the player slot
    /// recovered from the packed userinfo run (entity = slot + 1), after that run has been
    /// checked against the recorder's entity. Player edicts in 1..128 with no GUID still get
    /// a compact id: Source allocates those edicts as slot + 1 even when userinfo has no
    /// <c>STEAM_</c> blob (bots, SourceTV, or a GUID the scan missed).
    /// </summary>
    public IReadOnlyList<DemoPlayer> BindPlayers(IReadOnlyList<DemoPlayer> players)
    {
        FinishStream();
        _slotHistory.Clear();
        var sortMark = Profiler.Now();
        SortEventsForBinding();
        Profiler.Add("bind:sort_events", sortMark);
        int? recorderId = null;
        DemoPlayer? recorder = null;
        if (_recorderName is { Length: > 0 } name)
        {
            recorder = players.FirstOrDefault(p =>
                string.Equals(p.Name, name, StringComparison.Ordinal));
            recorderId = recorder?.Id;
        }

        // Entity snapshots describe the final occupant, not the occupant at each event tick.
        // Resolve player entities against the connection lifecycle below instead of matching
        // a final snapshot by name or user ID.
        var slotted = players.ToList();
        // The slot table is only trusted when it puts the recorder on their own body. The
        // local-player tables identify that body exactly; the camera match is only a fallback
        // (it can land on someone standing next to the recorder or sharing their car).
        if (recorder is { Slot: >= 0 } recPlayer
            && (_entities.LocalPlayerEntity ?? _entities.RecorderEntity) is { } recEntity
            && recPlayer.Entity != recEntity)
        {
            slotted = players.Select(p => p with { Slot = -1 }).ToList();
        }

        slotted = AppendSlotPlaceholders(slotted, _entities.LocalPlayerEntity ?? _entities.RecorderEntity);

        // The local-player tables identify the recorder's body better than the camera match.
        var recorderBody = _entities.LocalPlayerEntity ?? _entities.RecorderEntity;
        _recorderBodyId = null;
        if (recorderId is { } rec && recorderBody is { } recorderEntity)
        {
            slotted = slotted
                .Select(player => player.Id == rec
                    ? player with { RawEntity = recorderEntity, Slot = -1 }
                    : player.Entity == recorderEntity && player.Slot >= 0 && player.Name is not { Length: > 0 }
                        ? player with { Slot = -1, RawEntity = -1 }
                        : player)
                .ToList();
            _entities.BindPlayer(recorderEntity, rec);
            _recorderBodyId = (recorderEntity, rec);
        }

        var state = new BindState(_recorderBodyId);
        var activeBySlot = state.ActiveBySlot;
        var activeByUserId = new Dictionary<int, int>();
        var managedSlots = state.Managed;
        var joiningUsers = _events.OfType<SourceGameEvent>()
            .Where(e => e.T > 0 && IsPlayerConnect(e.Name))
            .Select(e => GmodGameEvents.UserId(e.Keys))
            .OfType<int>().ToHashSet();
        foreach (var player in slotted)
        {
            if (player.Entity is >= 1 and <= 128)
            {
                var slot = player.Entity - 1;
                if (managedSlots.Add(slot))
                {
                    RecordSlot(slot, int.MinValue, null);
                }
                if (player.UserId is not { } initialUser || !joiningUsers.Contains(initialUser))
                {
                    activeBySlot[slot] = player.Id;
                    RecordSlot(slot, int.MinValue, player.Id);
                }
            }

            if (player.UserId is { } userId && !joiningUsers.Contains(userId))
            {
                activeByUserId[userId] = player.Id;
            }

        }

        int? PlayerIdAt(int? entity) => state.PlayerIdAt(entity);

        int? ActorIdAt(int entity, int? knownOwner) => state.ActorIdAt(entity, knownOwner);

        int? ResolveUser(int? userId) =>
            userId is { } id && activeByUserId.TryGetValue(id, out var activePlayer) ? activePlayer : null;

        // First, in order, the events that change who is where (connections, disconnections,
        // spawns, owners) and the few that read more than that (chat, game events), noting each
        // change of the state the other events read and a copy of it at the start of each
        // segment. Then the other events, segments at a time on every core, each segment from
        // its copy with the changes made inside it replayed as it goes.
        var segmentCount = _events.Count < 65536 ? 1 : Environment.ProcessorCount * 2;
        var segmentLength = (_events.Count + segmentCount - 1) / Math.Max(1, segmentCount);
        var segmentStates = new (BindState State, int LogStart)[segmentCount];
        var nextSegment = 0;
        for (var i = 0; i < _events.Count; i++)
        {
            state.At = i;
            if (segmentLength > 0 && i % segmentLength == 0 && nextSegment < segmentCount)
            {
                segmentStates[nextSegment++] = (state.Copy(), state.Log.Count);
            }

            if (!ChangesBinding(_events[i]))
            {
                continue;
            }

            if (_events[i] is SourceGameEvent connect && IsPlayerConnect(connect.Name))
            {
                var userId = GmodGameEvents.UserId(connect.Keys);
                var slot = GmodGameEvents.Int(connect.Keys, "index");
                var steamId = StringKey(connect.Keys, "networkid");
                var connectionName = StringKey(connect.Keys, "name");
                var playerId = FindOrAddConnectedPlayer(slotted, activeByUserId, steamId, connectionName, userId, slot);
                if (slot is { } connectedSlot && playerId is { } connectedPlayerId)
                {
                    var connectedIndex = slotted.FindIndex(p => p.Id == connectedPlayerId);
                    slotted[connectedIndex] = slotted[connectedIndex] with
                    {
                        ConnectedTick = slotted[connectedIndex].ConnectedTick ?? connect.T,
                    };
                    state.AddManaged(connectedSlot);
                    if (activeBySlot.TryGetValue(connectedSlot, out var displacedPlayerId)
                        && displacedPlayerId != connectedPlayerId)
                    {
                        EndSession(displacedPlayerId, connect.T);
                        foreach (var staleUserId in activeByUserId
                                     .Where(pair => pair.Value == displacedPlayerId)
                                     .Select(pair => pair.Key).ToList())
                        {
                            activeByUserId.Remove(staleUserId);
                        }
                    }

                    foreach (var oldSlot in activeBySlot
                                 .Where(pair => pair.Value == connectedPlayerId && pair.Key != connectedSlot)
                                 .Select(pair => pair.Key).ToList())
                    {
                        state.RemoveActive(oldSlot);
                        RecordSlot(oldSlot, connect.T, null);
                    }

                    state.SetActive(connectedSlot, connectedPlayerId);
                    RecordSlot(connectedSlot, connect.T, connectedPlayerId);
                }

                if (userId is { } connectedUserId && playerId is { } connectedId)
                {
                    foreach (var oldUserId in activeByUserId
                                 .Where(pair => pair.Value == connectedId && pair.Key != connectedUserId)
                                 .Select(pair => pair.Key).ToList())
                    {
                        activeByUserId.Remove(oldUserId);
                    }

                    activeByUserId[connectedUserId] = connectedId;
                }
            }

            switch (_events[i])
            {
                case SpawnEvent spawn:
                    state.SetOwner(spawn.Entity, spawn.Owner);
                    _events[i] = spawn with
                    {
                        P = spawn.IsPlayer
                            ? PlayerIdAt(spawn.Entity)
                            : ActorIdAt(spawn.Entity, spawn.Owner),
                        PlayerBindingKnown = true,
                    };
                    break;
                case OwnerEvent owner:
                    state.SetOwner(owner.Entity, owner.Owner);
                    _events[i] = owner with
                    {
                        P = ActorIdAt(owner.Entity, owner.Owner),
                        Name = owner.Name ?? NameOf(owner.Entity),
                        PlayerBindingKnown = true,
                    };
                    break;
                case ChatEvent chat:
                    _events[i] = chat with
                    {
                        P = chat.UserId is { } chatUserId
                            ? ResolveUser(chatUserId)
                            : PlayerIdAt(chat.SenderEntity) ?? chat.P,
                        SenderEntity = chat.SenderEntity
                            ?? (chat.UserId is { } senderUserId && ResolveUser(senderUserId) is { } chatPlayer
                                ? slotted.First(pl => pl.Id == chatPlayer).Entity
                                : null),
                        PlayerBindingKnown = true,
                    };
                    break;
                case SourceGameEvent game:
                {
                    var userId = GmodGameEvents.UserId(game.Keys);
                    var entity = GmodGameEvents.EntityFromKeys(game.Name, game.Keys) ?? game.E;
                    _events[i] = game with
                    {
                        P = userId is { } gameUserId
                            ? ResolveUser(gameUserId)
                            : PlayerIdAt(entity) ?? game.P,
                        E = entity,
                        PlayerBindingKnown = true,
                    };
                    if (string.Equals(game.Name, GmodGameEvents.PlayerDisconnect, StringComparison.Ordinal)
                        && userId is { } disconnectedUserId
                        && activeByUserId.Remove(disconnectedUserId, out var disconnectedPlayerId))
                    {
                        EndSession(disconnectedPlayerId, game.T);
                        var disconnectedPlayer = slotted.FirstOrDefault(player => player.Id == disconnectedPlayerId);
                        var disconnectedSlot = GmodGameEvents.Int(game.Keys, "index")
                            ?? (disconnectedPlayer is { Entity: > 0 } ? disconnectedPlayer.Entity - 1 : null);
                        if (disconnectedSlot is { } slot
                            && activeBySlot.TryGetValue(slot, out var occupant)
                            && occupant == disconnectedPlayerId)
                        {
                            state.RemoveActive(slot);
                            RecordSlot(slot, game.T, null);
                        }
                    }

                    break;
                }
            }
        }

        var bindMark = Profiler.Now();
        Parallel.For(0, nextSegment, segment =>
        {
            var (local, logAt) = segmentStates[segment];
            var log = state.Log;
            var end = Math.Min(_events.Count, (segment + 1) * segmentLength);
            for (var i = segment * segmentLength; i < end; i++)
            {
                while (logAt < log.Count && log[logAt].At < i)
                {
                    local.Replay(log[logAt++]);
                }

                var e = _events[i];
                // Most events are bound in place; only a copy is stored back.
                if (!ChangesBinding(e) && BindOther(e, local, recorderId) is var bound
                    && !ReferenceEquals(bound, e))
                {
                    _events[i] = bound;
                }
            }
        });
        Profiler.Add("bind:parallel", bindMark);

        Players = slotted;
        return slotted;

        void RecordSlot(int slot, int tick, int? playerId)
        {
            if (!_slotHistory.TryGetValue(slot, out var history))
            {
                history = [];
                _slotHistory[slot] = history;
            }

            history.Add((tick, playerId));
        }

        void EndSession(int playerId, int tick)
        {
            var index = slotted.FindIndex(p => p.Id == playerId);
            slotted[index] = slotted[index] with { DisconnectedTick = tick };
        }
    }

    /// <summary>Events bound in order, as they change (or read more of) the binding state.</summary>
    private static bool ChangesBinding(GameEvent e) =>
        e is SourceGameEvent or SpawnEvent or OwnerEvent or ChatEvent;

    /// <summary>Binds an event that only reads who holds each slot and who owns each entity.</summary>
    private GameEvent BindOther(GameEvent e, BindState state, int? recorderId) => e switch
    {
        CameraMoveEvent camera => camera.Bind(recorderId),
        MoveEvent move => move.Bind(state.ActorIdAt(move.Entity, null)),
        LookEvent look => look.Bind(state.ActorIdAt(look.Entity, null)),
        AnimEvent anim => anim.Bind(state.ActorIdAt(anim.Entity, null)),
        StateEvent entityState => entityState.Bind(state.ActorIdAt(entityState.Entity, null)),
        RemoveEvent remove => remove.Bind(state.ActorIdAt(remove.Entity, null)),
        WeaponEvent weapon => weapon with
        {
            P = state.PlayerIdAt(weapon.Entity),
            Name = weapon.Name ?? NameOf(weapon.Weapon),
            PlayerBindingKnown = true,
        },
        PlayerVehicleEvent vehicle => vehicle.Bind(state.PlayerIdAt(vehicle.Entity)),
        DoorEvent door => door.Bind(state.ActorIdAt(door.Entity, null)),
        VoiceEvent voice => voice.Bind(state.ActiveBySlot.TryGetValue(voice.Slot, out var voicePlayer) ? voicePlayer : null),
        _ => e.Bind(e.P),
    };

    /// <summary>
    /// What binding an entity event reads: which slots are managed, who holds each, and who
    /// owns each entity. Changes made through it are logged with the event index they happen at.
    /// </summary>
    private sealed class BindState((int Entity, int PlayerId)? recorderBody)
    {
        public Dictionary<int, int?> Owners { get; private init; } = [];

        public Dictionary<int, int> ActiveBySlot { get; private init; } = [];

        public HashSet<int> Managed { get; private init; } = [];

        public List<(int At, byte Op, int Key, int? Value)> Log { get; } = [];

        public int At { get; set; }

        public BindState Copy() => new(recorderBody)
        {
            Owners = new Dictionary<int, int?>(Owners),
            ActiveBySlot = new Dictionary<int, int>(ActiveBySlot),
            Managed = [.. Managed],
        };

        public void SetOwner(int entity, int? owner)
        {
            Owners[entity] = owner;
            Log.Add((At, 0, entity, owner));
        }

        public void AddManaged(int slot)
        {
            Managed.Add(slot);
            Log.Add((At, 1, slot, null));
        }

        public void SetActive(int slot, int player)
        {
            ActiveBySlot[slot] = player;
            Log.Add((At, 2, slot, player));
        }

        public void RemoveActive(int slot)
        {
            ActiveBySlot.Remove(slot);
            Log.Add((At, 3, slot, null));
        }

        public void Replay((int At, byte Op, int Key, int? Value) change)
        {
            switch (change.Op)
            {
                case 0: Owners[change.Key] = change.Value; break;
                case 1: Managed.Add(change.Key); break;
                case 2: ActiveBySlot[change.Key] = change.Value!.Value; break;
                default: ActiveBySlot.Remove(change.Key); break;
            }
        }

        public int? PlayerIdAt(int? entity)
        {
            if (entity is not { } index)
            {
                return null;
            }

            if (recorderBody is { } body && body.Entity == index)
            {
                return body.PlayerId;
            }

            var slot = index - 1;
            if (Managed.Contains(slot))
            {
                return ActiveBySlot.TryGetValue(slot, out var activePlayer) ? activePlayer : null;
            }

            return null;
        }

        public int? ActorIdAt(int entity, int? knownOwner)
        {
            if (PlayerIdAt(entity) is { } direct)
            {
                return direct;
            }

            if (PlayerIdAt(knownOwner) is { } fromKnown)
            {
                return fromKnown;
            }

            if (Owners.TryGetValue(entity, out var mapped) && PlayerIdAt(mapped) is { } fromMap)
            {
                return fromMap;
            }

            return null;
        }
    }

    public DemoPlayer? PlayerAtSlot(int slot, int tick)
    {
        if (!_slotHistory.TryGetValue(slot, out var history))
        {
            return Players.FirstOrDefault(player => player.Slot == slot);
        }

        int? playerId = null;
        foreach (var change in history)
        {
            if (change.Tick > tick)
            {
                break;
            }

            playerId = change.PlayerId;
        }

        return playerId is { } id ? Players.FirstOrDefault(player => player.Id == id) : null;
    }

    /// <summary>
    /// Sorts the events by tick, connections first and disconnections last within a tick, and
    /// otherwise in their order: OrderBy(T).ThenBy(rank), stably. The stream leaves them nearly
    /// in order, so the events at or after every key before them stay where they are, the
    /// others are sorted on their own, and the two are merged by key and original position.
    /// </summary>
    private void SortEventsForBinding()
    {
        var count = _events.Count;
        var keys = new long[count];
        var inOrder = new List<int>(count);
        var rest = new List<int>();
        var highest = long.MinValue;
        for (var i = 0; i < count; i++)
        {
            var e = _events[i];
            var rank = e is SourceGameEvent game && IsPlayerConnect(game.Name) ? -1
                : e is SourceGameEvent { Name: GmodGameEvents.PlayerDisconnect } ? 1 : 0;
            var key = ((long)e.T << 2) | (uint)(rank + 1);
            keys[i] = key;
            if (key >= highest)
            {
                inOrder.Add(i);
                highest = key;
            }
            else
            {
                rest.Add(i);
            }
        }

        Profiler.Count("bind:events_out_of_order", rest.Count);
        if (rest.Count == 0)
        {
            return;
        }

        rest.Sort((a, b) => keys[a] != keys[b] ? keys[a].CompareTo(keys[b]) : a.CompareTo(b));
        var merged = new List<GameEvent>(count);
        int x = 0, y = 0;
        while (x < inOrder.Count && y < rest.Count)
        {
            var a = inOrder[x];
            var b = rest[y];
            if (keys[a] < keys[b] || (keys[a] == keys[b] && a < b))
            {
                merged.Add(_events[a]);
                x++;
            }
            else
            {
                merged.Add(_events[b]);
                y++;
            }
        }

        for (; x < inOrder.Count; x++)
        {
            merged.Add(_events[inOrder[x]]);
        }

        for (; y < rest.Count; y++)
        {
            merged.Add(_events[rest[y]]);
        }

        _events.Clear();
        _events.AddRange(merged);
    }

    private static bool IsPlayerConnect(string? name) =>
        string.Equals(name, GmodGameEvents.PlayerConnect, StringComparison.Ordinal)
        || string.Equals(name, GmodGameEvents.PlayerConnectClient, StringComparison.Ordinal);

    private static string? StringKey(IReadOnlyDictionary<string, object?> keys, string key) =>
        keys.TryGetValue(key, out var value) ? value as string : null;

    private static int? FindOrAddConnectedPlayer(
        List<DemoPlayer> players,
        Dictionary<int, int> activeByUserId,
        string? steamId,
        string? name,
        int? userId,
        int? slot)
    {
        DemoPlayer? player = null;
        if (userId is { } user && activeByUserId.TryGetValue(user, out var activeId))
        {
            player = players.FirstOrDefault(candidate => candidate.Id == activeId);
            if (player is not null
                && steamId is { Length: > 0 }
                && player.SteamId is { Length: > 0 }
                && !string.Equals(player.SteamId, steamId, StringComparison.Ordinal))
            {
                player = null;
            }
        }

        if (player is null && userId is { } id)
        {
            var sameSession = players.FirstOrDefault(candidate => candidate.UserId == id
                && candidate.DisconnectedTick is null);
            if (sameSession is not null
                && (steamId is not { Length: > 0 }
                    || sameSession.SteamId is not { Length: > 0 }
                    || string.Equals(sameSession.SteamId, steamId, StringComparison.Ordinal)))
            {
                player = sameSession;
            }
        }

        if (player is null)
        {
            player = new DemoPlayer(
                players.Count == 0 ? 0 : players.Max(candidate => candidate.Id) + 1,
                slot ?? -1,
                userId,
                name,
                steamId,
                steamId is { Length: > 0 } steamFor64 ? PlayerDirectory.ToSteamId64(steamFor64) : null,
                FakePlayer: false,
                IsHltv: false);
            players.Add(player);
        }
        else
        {
            var updated = player with
            {
                Slot = slot ?? player.Slot,
                UserId = userId ?? player.UserId,
                Name = name ?? player.Name,
                SteamId = steamId ?? player.SteamId,
                SteamId64 = steamId is { Length: > 0 } connectedSteamId
                    ? PlayerDirectory.ToSteamId64(connectedSteamId) ?? player.SteamId64
                    : player.SteamId64,
            };
            var index = players.FindIndex(candidate => candidate.Id == player.Id);
            players[index] = updated;
            player = updated;
        }

        return player.Id;
    }

    private int? ActorId(int entity, int? knownOwner, IReadOnlyList<DemoPlayer> players, Dictionary<int, int?> owners)
    {
        if (PlayerId(entity, players) is { } direct)
        {
            return direct;
        }

        if (PlayerId(knownOwner, players) is { } fromKnown)
        {
            return fromKnown;
        }

        if (owners.TryGetValue(entity, out var mapped) && PlayerId(mapped, players) is { } fromMap)
        {
            return fromMap;
        }

        var snap = _entities.Snapshot(entity);
        return PlayerId(snap?.OwnerEntity ?? snap?.Driver, players);
    }

    private List<DemoPlayer> AppendSlotPlaceholders(List<DemoPlayer> players, int? recorderBody)
    {
        var occupied = players.Where(p => p.Slot >= 0).Select(p => p.Slot).ToHashSet();
        // The recorder's own body is already a player; it never gets a nameless twin.
        if (recorderBody is { } body)
        {
            occupied.Add(body - 1);
        }
        var nextId = players.Count == 0 ? 0 : players.Max(p => p.Id) + 1;
        foreach (var entity in _events.OfType<SpawnEvent>()
                     .Where(s => s.IsPlayer && s.Entity is >= 1 and <= 128)
                     .Select(s => s.Entity)
                     .Distinct()
                     .OrderBy(e => e))
        {
            var slot = entity - 1;
            if (occupied.Contains(slot))
            {
                continue;
            }

            occupied.Add(slot);
            var snap = _entities.Snapshot(entity);
            players.Add(new DemoPlayer(
                Id: nextId++,
                Slot: slot,
                UserId: snap?.UserId,
                Name: null,
                SteamId: null,
                SteamId64: null,
                FakePlayer: false,
                IsHltv: false));
        }

        return players;
    }

    private int? PlayerId(int entity, IReadOnlyList<DemoPlayer> players)
    {
        if (_recorderBodyId is { } body && body.Entity == entity)
        {
            return body.PlayerId;
        }

        var snap = _entities.Snapshot(entity);
        if (snap?.UserId is { } userId)
        {
            var byUser = players.FirstOrDefault(p => p.UserId == userId);
            if (byUser is not null)
            {
                _entities.BindPlayer(entity, byUser.Id);
                return byUser.Id;
            }
        }

        if (_entities.PlayerIdFor(entity) is { } bound)
        {
            return bound;
        }

        var player = players.FirstOrDefault(p => p.Slot >= 0 && p.Entity == entity);
        if (player is not null)
        {
            _entities.BindPlayer(entity, player.Id);
            return player.Id;
        }

        return null;
    }

    private string? NameOf(int? entity) =>
        entity is { } index ? _entities.NameOfEntity(index) : null;

    private int? PlayerId(int? entity, IReadOnlyList<DemoPlayer> players) =>
        entity is { } index ? PlayerId(index, players) : null;

    private void AddEntityPacket(PacketCommand packet, List<GameEvent> target, EntityWorld.DecodedPacket? decoded)
    {
        var applied = ApplyEntityPacket(packet, decoded);
        ConvertEntityChanges(applied, target);
    }

    /// <summary>A packet's entity changes, with what turning them into events reads of the entity world.</summary>
    private sealed record AppliedEntityPacket(
        List<EntityChange> Changes,
        List<(EntitySnapshot? Snapshot, string? Name)> Resolved);

    /// <summary>
    /// Applies a packet's entity updates and reads, once it is applied, what the events need
    /// of the world: each spawn's snapshot (and a player's held weapon name) and the name of a
    /// weapon whose change came without one, in the order of the changes.
    /// </summary>
    private AppliedEntityPacket ApplyEntityPacket(PacketCommand packet, EntityWorld.DecodedPacket? decoded)
    {
        Vec3? camera = packet.Type == DemoCommandType.Packet
            ? packet.Info.EffectiveViewOrigin
            : null;
        var mark = Profiler.Now();
        var changes = decoded is null
            ? _entities.ApplyPacket(packet.Tick, packet.Payload, camera)
            : _entities.ApplyDecoded(packet.Tick, decoded, camera);
        var resolved = new List<(EntitySnapshot? Snapshot, string? Name)>();
        foreach (var change in changes)
        {
            if (change is EntitySpawnChange spawn)
            {
                var snapshot = _entities.Snapshot(spawn.Entity);
                resolved.Add((snapshot, spawn.IsPlayer ? NameOf(snapshot?.ActiveWeapon) : null));
            }
            else if (change is EntityWeaponChange { Name: null } weapon)
            {
                resolved.Add((null, NameOf(weapon.Weapon)));
            }
        }

        Profiler.Add("ent:apply_packet", mark);
        return new AppliedEntityPacket(changes, resolved);
    }

    /// <summary>Turns a packet's entity changes into events.</summary>
    private void ConvertEntityChanges(AppliedEntityPacket applied, List<GameEvent> target)
    {
        var mark = Profiler.Now();
        var next = 0;
        foreach (var change in applied.Changes)
        {
            switch (change)
            {
                case EntitySpawnChange spawn:
                    _entityClass[spawn.Entity] = spawn.ClassName;
                    var (snap, heldName) = applied.Resolved[next++];
                    target.Add(new SpawnEvent(
                        spawn.Tick,
                        spawn.Entity,
                        spawn.ClassName,
                        spawn.IsPlayer,
                        Name: spawn.Name,
                        Owner: spawn.OwnerEntity ?? snap?.OwnerEntity,
                        IsWeapon: spawn.IsWeapon,
                        IsDoor: spawn.IsDoor,
                        IsVehicle: spawn.IsVehicle,
                        ModelIndex: snap?.ModelIndex,
                        CreationId: snap?.CreationId,
                        MapCreatedId: snap?.MapCreatedId,
                        CreationTime: snap?.CreationTime,
                        ModelScale: snap?.ModelScale,
                        RealClassIndex: snap?.RealClassIndex,
                        Parent: snap?.Parent,
                        GmodString0: snap?.GmodString0,
                        GmodString1: snap?.GmodString1,
                        GmodString2: snap?.GmodString2,
                        GmodString3: snap?.GmodString3,
                        Origin: snap?.Origin,
                        Health: snap?.Health,
                        HeldWeapon: heldName,
                        Angles: snap?.Angles,
                        Skin: snap?.Skin,
                        Body: snap?.Body));
                    break;
                case EntityRemoveChange remove:
                    _entityClass.Remove(remove.Entity);
                    _lastHeldWeapon.Remove(remove.Entity);
                    target.Add(new RemoveEvent(remove.Tick, remove.Entity, remove.Deleted));
                    break;
                case EntityOriginChange origin:
                    target.Add(new MoveEvent(origin.Tick, origin.Entity, origin.Origin));
                    break;
                case EntityEyeChange eye:
                    target.Add(new LookEvent(eye.Tick, eye.Entity, eye.EyeAngles));
                    break;
                case EntityAnglesChange angles:
                    if (!string.Equals(
                            _entityClass.GetValueOrDefault(angles.Entity),
                            "player",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        target.Add(new LookEvent(angles.Tick, angles.Entity, angles.Angles));
                    }

                    break;
                case EntityAnimChange anim:
                    target.Add(new AnimEvent(anim.Tick, anim.Entity, anim.Sequence, anim.Cycle, anim.PlaybackRate));
                    break;
                case EntityStateChange state:
                    target.Add(new StateEvent(
                        state.Tick,
                        state.Entity,
                        state.Health,
                        state.LifeState,
                        state.Flags,
                        state.Team,
                        state.ModelIndex,
                        state.Skin,
                        state.Body));
                    break;
                case EntityWeaponChange weapon:
                {
                    var name = weapon.Name ?? applied.Resolved[next++].Name;
                    if (_lastHeldWeapon.TryGetValue(weapon.Entity, out var held) && held == weapon.Weapon)
                    {
                        break;
                    }

                    _lastHeldWeapon[weapon.Entity] = weapon.Weapon;
                    target.Add(new WeaponEvent(weapon.Tick, weapon.Entity, weapon.Weapon, name));
                    break;
                }
                case EntityOwnerChange owner:
                    target.Add(new OwnerEvent(owner.Tick, owner.Entity, owner.Owner, owner.Name));
                    break;
                case EntityVehicleChange vehicle:
                    target.Add(new PlayerVehicleEvent(
                        vehicle.Tick, vehicle.Entity, vehicle.Vehicle, vehicle.Parent));
                    break;
                case EntityDoorChange door:
                    target.Add(new DoorEvent(door.Tick, door.Entity, door.Origin, door.DoorState, null, door.Hidden));
                    break;
                case EntityVisibilityChange visibility:
                    target.Add(new VisibilityEvent(visibility.Tick,visibility.Entity,visibility.Hidden));
                    break;
                case EntityGlassChange glass:
                    target.Add(new GlassEvent(glass.Tick, glass));
                    break;
                case EntityRopeChange rope:
                    target.Add(new RopeEvent(rope.Tick, rope));
                    break;
                case EntityBeamChange beam:
                    target.Add(new BeamEvent(beam.Tick, beam));
                    break;
            }
        }
        Profiler.Add("ent:changes", mark);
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

    private int? PlayerIdBySlot(int slot, IReadOnlyList<DemoPlayer> players)
    {
        var player = players.FirstOrDefault(p => p.Slot == slot);
        return player?.Id ?? PlayerId(slot + 1, players);
    }

    private SourceGameEvent BindGameEvent(SourceGameEvent game, IReadOnlyList<DemoPlayer> players)
    {
        var userId = GmodGameEvents.UserId(game.Keys);
        var entity = GmodGameEvents.EntityFromKeys(game.Name, game.Keys) ?? game.E;
        var p = userId is { } id
            ? players.FirstOrDefault(pl => pl.UserId == id)?.Id ?? game.P
            : game.P;
        if (p is null && entity is { } ent)
        {
            p = PlayerId(ent, players);
        }

        return game with { P = p, E = entity };
    }

    private void AddNetMessages(PacketCommand packet)
    {
        var walk = _walker.Walk(packet.Payload);
        // Sign-on packets carry the state the recording starts with, whatever tick they are stamped.
        _precache.AddPacket(packet.Payload, walk.Messages,
            packet.Type == DemoCommandType.Signon ? 0 : packet.Tick);
        foreach (var span in walk.Messages.Where(span =>
            span.Type is NetMessageType.NetTick or NetMessageType.SvcServerInfo))
        {
            var clock = new BitReader(packet.Payload);
            clock.Seek(span.StartBit + NetMessageLayout.TypeBits);
            if (span.Type == NetMessageType.NetTick)
            {
                var serverTick = clock.ReadUBitLong(32);
                if (!clock.IsOverflowed) _perpheads.SetServerTick(packet.Tick, serverTick);
            }
            else
            {
                var interval = NetMessageWalker.ReadServerTickInterval(ref clock);
                if (!clock.IsOverflowed) _perpheads.SetServerTickInterval(interval);
            }
        }
        foreach (var span in walk.Messages)
        {
            var reader = new BitReader(packet.Payload);
            reader.Seek(span.StartBit);
            reader.ReadUBitLong(NetMessageLayout.TypeBits);

            switch (span.Type)
            {
                case NetMessageType.NetStringCmd:
                {
                    var text = reader.ReadString();
                    if (text.Length > 0 && !reader.IsOverflowed)
                    {
                        _netLog.AddConsole(packet.Tick, text);
                    }

                    break;
                }

                case NetMessageType.SvcPrint:
                {
                    var text = reader.ReadString();
                    if (text.Length > 0 && !reader.IsOverflowed)
                    {
                        _netLog.Add(new NetLogRow { T = packet.Tick, Type = "print", Text = text });
                    }

                    break;
                }

                case NetMessageType.NetSetConVar:
                {
                    var count = reader.ReadByte();
                    for (var i = 0; i < count && !reader.IsOverflowed; i++)
                    {
                        var name = reader.ReadString();
                        var value = reader.ReadString();
                        _gluapack.ReadConVar(name, value);
                    }

                    break;
                }

                case NetMessageType.SvcVoiceInit:
                {
                    var codec = reader.ReadString(32);
                    var quality = reader.ReadByte();
                    var rate = quality == 255 ? (int)reader.ReadUBitLong(16) : 0;
                    if (!reader.IsOverflowed)
                    {
                        _voice.AddInit(codec, quality, rate);
                    }

                    break;
                }

                case NetMessageType.SvcVoiceData:
                {
                    var before = _voice.Packets.Count;
                    VoiceTrack.ReadVoiceData(ref reader, packet.Tick, _voice);
                    if (_voice.Packets.Count > before)
                    {
                        var spoken = _voice.Packets[^1];
                        _events.Add(new VoiceEvent(spoken.Tick, spoken.Slot, spoken.Proximity, spoken.Payload.Length));
                        _netLog.Add(new NetLogRow
                        {
                            T = packet.Tick,
                            Type = "voice",
                            Slot = spoken.Slot,
                            Bytes = spoken.Payload.Length,
                        });
                    }

                    break;
                }

                case NetMessageType.SvcSounds:
                {
                    var reliable = reader.ReadOneBit() != 0;
                    int soundBits;
                    var soundCount = 1;
                    if (reliable)
                    {
                        soundBits = (int)reader.ReadUBitLong(8);
                    }
                    else
                    {
                        soundCount = (int)reader.ReadUBitLong(8);
                        soundBits = (int)reader.ReadUBitLong(16);
                    }

                    _sounds.AddRange(SoundMessage.Read(ref reader, packet.Tick, soundCount, soundBits));
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "sound",
                        Bits = soundBits,
                        Keys = new Dictionary<string, object?> { ["reliable"] = reliable },
                    });
                    break;
                }

                case NetMessageType.SvcSetView:
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "setview",
                        Entity = (int)reader.ReadUBitLong(NetMessageLayout.MaxEdictBits),
                    });
                    break;

                case NetMessageType.SvcFixAngle:
                {
                    var relative = reader.ReadOneBit() != 0;
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "fixangle",
                        Keys = new Dictionary<string, object?> { ["relative"] = relative },
                    });
                    break;
                }

                case NetMessageType.SvcUserMessage:
                {
                    var id = (int)reader.ReadByte();
                    var lengthBits = (int)reader.ReadUBitLong(NetMessageLayout.NetMessageLengthBits);
                    var body = reader.ReadBitsAsBytes(Math.Min(lengthBits, reader.BitsLeft));
                    var (hex, ascii) = NetMessageLog.BodyFields(body);
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "usermessage",
                        Id = id,
                        Bits = lengthBits,
                        Hex = hex,
                        Ascii = ascii,
                    });
                    break;
                }

                case NetMessageType.SvcEntityMessage:
                {
                    var entity = (int)reader.ReadUBitLong(NetMessageLayout.MaxEdictBits);
                    reader.ReadUBitLong(NetMessageLayout.MaxServerClassBits);
                    var lengthBits = (int)reader.ReadUBitLong(NetMessageLayout.NetMessageLengthBits);
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "entitymessage",
                        Entity = entity,
                        Bits = lengthBits,
                    });
                    break;
                }

                case NetMessageType.SvcGameEvent:
                {
                    var lengthBits = (int)reader.ReadUBitLong(NetMessageLayout.NetMessageLengthBits);
                    if (_gameEvents is { } list)
                    {
                        var decoded = list.ReadEvent(ref reader, lengthBits);
                        if (decoded is not null)
                        {
                            _events.Add(new SourceGameEvent(packet.Tick, decoded.Id, decoded.Name, decoded.Keys));
                            _netLog.Add(new NetLogRow
                            {
                                T = packet.Tick,
                                Type = "game",
                                Id = decoded.Id,
                                Name = decoded.Name,
                                Keys = decoded.Keys,
                            });
                            if (decoded.Name == GmodGameEvents.PlayerSay
                                && GmodGameEvents.SayText(decoded.Keys) is { Length: > 0 } say)
                            {
                                _events.Add(new ChatEvent(
                                    packet.Tick,
                                    say,
                                    UserId: GmodGameEvents.UserId(decoded.Keys),
                                    TeamOnly: GmodGameEvents.TeamOnly(decoded.Keys)));
                            }
                        }
                    }
                    else
                    {
                        var id = (int)reader.ReadUBitLong(NetMessageLayout.MaxEventBits);
                        if (!reader.IsOverflowed)
                        {
                            _events.Add(new SourceGameEvent(packet.Tick, id, null, new Dictionary<string, object?>()));
                            _netLog.Add(new NetLogRow { T = packet.Tick, Type = "game", Id = id, Bits = lengthBits });
                        }
                    }

                    break;
                }

                case NetMessageType.SvcPacketEntities:
                {
                    reader.ReadUBitLong(NetMessageLayout.MaxEdictBits);
                    var isDelta = reader.ReadOneBit() != 0;
                    if (isDelta)
                    {
                        reader.ReadUBitLong(32);
                    }

                    reader.ReadUBitLong(1);
                    reader.ReadUBitLong(NetMessageLayout.MaxEdictBits);
                    var lengthBits = (int)reader.ReadUBitLong(NetMessageLayout.DeltaSizeBits);
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "entities",
                        Bits = lengthBits,
                        Delta = isDelta,
                    });
                    break;
                }

                case NetMessageType.SvcTempEntities:
                {
                    var start = reader.BitsRead;
                    var count = (int)reader.ReadUBitLong(8);
                    var lengthBits = (int)reader.ReadVarInt32();
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "tempentities",
                        Id = count,
                        Bits = lengthBits,
                    });
                    if (_entities.Tables is { } tables)
                    {
                        reader.Seek(start);
                        TempEntities.Read(ref reader, packet.Tick, tables);
                    }
                    break;
                }

                case NetMessageType.SvcGModServerToClient:
                {
                    var lengthBits = (int)reader.ReadUBitLong(NetMessageLayout.GModMessageLengthBits);
                    var subType = reader.ReadByte();
                    int? nameId = null;
                    int bodyBits;
                    byte[] body;
                    if (subType == 0 && !reader.IsOverflowed)
                    {
                        // wiki net.ReadHeader: unsigned short = util.AddNetworkString id
                        nameId = (int)reader.ReadWord();
                        bodyBits = lengthBits - 8 - 16;
                    }
                    else
                    {
                        bodyBits = lengthBits - 8;
                    }

                    if (bodyBits < 0 || bodyBits > reader.BitsLeft || reader.IsOverflowed)
                    {
                        reader.SetOverflow();
                        break;
                    }

                    body = reader.ReadBitsAsBytes(bodyBits);
                    var (hex, ascii) = NetMessageLog.BodyFields(body);
                    _perpheads.Process(
                        packet.Tick,
                        nameId is { } perpheadsId ? _precache.NetworkName(perpheadsId) : null,
                        body,
                        bodyBits);
                    var clothingKeys = DecodeBonemerge(
                        nameId is { } decodedNameId
                            ? _precache.NetworkName(decodedNameId)
                            : null,
                        body);
                    _netLog.Add(new NetLogRow
                    {
                        T = packet.Tick,
                        Type = "lua",
                        SubType = subType,
                        Id = nameId,
                        Name = nameId is { } id ? _precache.NetworkName(id) : null,
                        Bits = lengthBits,
                        Hex = hex,
                        Ascii = ascii,
                        Keys = clothingKeys,
                    });

                    break;
                }
            }
        }
    }

    private static IReadOnlyDictionary<string, object?>? DecodeBonemerge(
        string? name,
        byte[] body)
    {
        if (name is null
            || !name.StartsWith("perpheads_bonemerge", StringComparison.Ordinal)
            || body.Length < 4)
        {
            return null;
        }

        var keys = new Dictionary<string, object?>
        {
            ["entity"] = (int)BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(0, 2)),
            ["entry"] = (int)BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2, 2)),
        };

        if (name.EndsWith("_skin", StringComparison.Ordinal)
                 && body.Length >= 5)
        {
            keys["skin"] = body[4].ToString();
        }
        else if (name.EndsWith("_visible", StringComparison.Ordinal)
                 && body.Length >= 5)
        {
            keys["visible"] = body[4] == 0 ? "0" : "1";
        }

        return keys;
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
