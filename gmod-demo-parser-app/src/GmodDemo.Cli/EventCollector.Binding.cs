using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace GmodDemo.Parser;

public sealed partial class EventCollector
{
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
}
