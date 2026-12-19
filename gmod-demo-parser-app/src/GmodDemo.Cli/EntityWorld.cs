namespace GmodDemo.Parser;

/// <summary>Bits of <see cref="PropKind"/> sets, one bit per kind.</summary>
internal static class KindMask
{
    public static ulong Bit(PropKind kind) => 1UL << (int)kind;

    public static readonly ulong Origin =
        Bit(PropKind.Origin) | Bit(PropKind.OriginX) | Bit(PropKind.OriginY) | Bit(PropKind.OriginZ);

    public static readonly ulong Rotation =
        Bit(PropKind.Rotation) | Bit(PropKind.RotationX) | Bit(PropKind.RotationY) | Bit(PropKind.RotationZ);

    public static readonly ulong Eye =
        Bit(PropKind.EyeAngles) | Bit(PropKind.EyeAnglesX) | Bit(PropKind.EyeAnglesY) | Bit(PropKind.EyeAnglesZ);

    public static readonly ulong Anim =
        Bit(PropKind.Sequence) | Bit(PropKind.Cycle) | Bit(PropKind.PlaybackRate);

    public static readonly ulong State =
        Bit(PropKind.Health) | Bit(PropKind.LifeState) | Bit(PropKind.Flags) | Bit(PropKind.TeamNum)
        | Bit(PropKind.ModelIndex) | Bit(PropKind.Skin) | Bit(PropKind.Body);

    public static readonly ulong Name = Bit(PropKind.ScriptName);

    public static readonly ulong Owner =
        Bit(PropKind.OwnerEntity) | Bit(PropKind.Owner) | Bit(PropKind.Player);

    public static readonly ulong Weapon = Bit(PropKind.ActiveWeapon);

    public static readonly ulong Door = Bit(PropKind.DoorState) | Bit(PropKind.Effects);

    public static readonly ulong Glass = Bit(PropKind.GlassBroken) | Bit(PropKind.GlassPanel)
        | Bit(PropKind.GlassWide) | Bit(PropKind.GlassHigh) | Bit(PropKind.GlassPanelWidth)
        | Bit(PropKind.GlassPanelHeight) | Bit(PropKind.GlassNormal) | Bit(PropKind.GlassCorner);

    public static readonly ulong RopeBeam = Bit(PropKind.Rope) | Bit(PropKind.Beam) | Bit(PropKind.WeaponColor);
}

/// <summary>A map from entity index to a value, held in an array (indices are small).</summary>
internal sealed class EntitySlots<T>(int size)
    where T : class
{
    private readonly T?[] _slots = new T?[size];

    public T this[int index]
    {
        get => _slots[index] ?? throw new KeyNotFoundException($"no entity {index}");
        set => _slots[index] = value;
    }

    public bool TryGetValue(int index, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out T? value)
    {
        value = (uint)index < (uint)_slots.Length ? _slots[index] : null;
        return value is not null;
    }

    public bool ContainsKey(int index) => (uint)index < (uint)_slots.Length && _slots[index] is not null;

    public void Remove(int index)
    {
        if ((uint)index < (uint)_slots.Length)
        {
            _slots[index] = null;
        }
    }

    public void Clear() => Array.Clear(_slots);
}

/// <summary>A set of entity indices, held in an array.</summary>
internal sealed class EntityFlags(int size)
{
    private readonly bool[] _flags = new bool[size];

    public void Add(int index) => _flags[index] = true;

    public bool Remove(int index)
    {
        if ((uint)index >= (uint)_flags.Length || !_flags[index])
        {
            return false;
        }

        _flags[index] = false;
        return true;
    }
}

public readonly record struct PacketEntitiesHeader(
    int MaxEntries,
    bool IsDelta,
    int DeltaFrom,
    bool Baseline,
    int UpdatedEntries,
    int LengthBits,
    bool UpdateBaseline,
    int DataStartBit);

/// <summary>
/// How the per-entity field-index stream is packed. Source 2013 uses a continuation bit plus
/// <c>ReadUBitVar</c>. CS:GO later added a leading "new way" bit and a different end marker.
/// Which encoding Garry's Mod uses is decided empirically against a real demo, not assumed.
/// </summary>
public enum PropIndexMode
{
    Unknown = 0,
    Source2013 = 1,
    CsgoNewWay = 2,
    CsgoOldWay = 3,
}

public sealed record EntitySnapshot(
    int Index,
    int ClassId,
    int Serial,
    string ClassName,
    bool IsPlayer,
    Vec3? Origin,
    Vec3? Angles,
    Vec3? EyeAngles,
    Vec3? ViewOffset,
    int? Sequence,
    float? Cycle,
    float? PlaybackRate,
    int? Health,
    int? LifeState,
    int? Flags,
    int? Team,
    int? ModelIndex,
    int? Skin,
    int? Body,
    int? UserId,
    string? Name,
    int? OwnerEntity,
    int? ActiveWeapon,
    int? Vehicle,
    int? Driver,
    int? DoorState,
    int? Parent,
    int? CreationId,
    int? MapCreatedId,
    float? CreationTime,
    float? ModelScale,
    int? RealClassIndex,
    string? GmodString0,
    string? GmodString1,
    string? GmodString2,
    string? GmodString3);

public abstract record EntityChange(int Tick, int Entity);

public sealed record EntitySpawnChange(
    int Tick,
    int Entity,
    string ClassName,
    bool IsPlayer,
    int ClassId,
    int Serial,
    string? Name,
    int? OwnerEntity,
    bool IsWeapon,
    bool IsDoor,
    bool IsVehicle)
    : EntityChange(Tick, Entity);

public sealed record EntityRemoveChange(int Tick, int Entity, bool Deleted)
    : EntityChange(Tick, Entity);

public sealed record EntityVisibilityChange(int Tick, int Entity, bool Hidden)
    : EntityChange(Tick, Entity);

/// <summary>
/// A func_breakable_surf's state: whether it has broken, and which of its panels (bit
/// w + h * Wide of Panels) still stand. The grid starts at Corner, Wide panels of PanelWidth
/// across and High of PanelHeight up.
/// </summary>
public sealed record EntityGlassChange(
    int Tick, int Entity, bool Broken, ulong[] Panels, int Wide, int High,
    float PanelWidth, float PanelHeight, Vec3? Normal, Vec3? Corner)
    : EntityChange(Tick, Entity);

/// <summary>
/// The networked state of a rope (keyframe_rope / move_rope, or one a tool made): it hangs from
/// its start point to its end point, each an entity (handle) with an offset, attachment or
/// bone on it. Handles are raw (index and serial); the world is entity 0.
/// </summary>
public sealed record RopeState
{
    public long StartHandle { get; set; } = EntityIdentity.InvalidHandle;
    public long EndHandle { get; set; } = EntityIdentity.InvalidHandle;
    public int StartAttachment { get; set; }
    public int EndAttachment { get; set; }
    public int StartBone { get; set; }
    public int EndBone { get; set; }
    public Vec3 StartOffset { get; set; }
    public Vec3 EndOffset { get; set; }
    public int Color { get; set; } = -1;
    public int Slack { get; set; }
    public int Length { get; set; }
    public int LockedPoints { get; set; }
    public int Flags { get; set; }
    public int Segments { get; set; }
    public bool Constrain { get; set; }
    public int MaterialIndex { get; set; }
    public int Subdiv { get; set; }
    public float TextureScale { get; set; } = 1f;
    public float Width { get; set; } = 2f;
    public float ScrollSpeed { get; set; }
}

/// <summary>A physgun beam (physgun_beam): who holds it, what it holds and where.</summary>
public sealed record BeamState
{
    public long TargetHandle { get; set; } = EntityIdentity.InvalidHandle;
    public Vec3 HoldPos { get; set; }
    public bool On { get; set; }
    public int PhysBone { get; set; }
}

/// <summary>
/// A rope's state changed (or it entered). Origin is where the rope entity is in the world;
/// StartPos and EndPos are its ends as far as the entities they hang from were known then.
/// </summary>
public sealed record EntityRopeChange(int Tick, int Entity, RopeState Rope, Vec3? Origin, Vec3? StartPos, Vec3? EndPos)
    : EntityChange(Tick, Entity);

/// <summary>
/// A physgun beam's state changed. Owner is the player holding the physgun; TargetPos where the
/// held point (HoldPos on the target) was then, when the target was known; Color the owner's
/// weapon colour.
/// </summary>
public sealed record EntityBeamChange(int Tick, int Entity, int Owner, BeamState Beam, Vec3? TargetPos, Vec3? Color)
    : EntityChange(Tick, Entity);

public sealed record TeamEntry(int Tick, int Entity, int Team);

public sealed record WeaponLogEntry(int Tick, string Kind, int Entity, string? Value, int Other, int Serial = -1);

/// <summary>One networked ragdoll pose: world position and angles of every physics object.</summary>
public sealed record RagdollEntry(int Tick, int Entity, int Serial, int Model, Vec3[] Pos, Vec3[] Ang);

/// <summary>Full state of a first-person view model after one of its properties changed.</summary>
public sealed record ViewModelEntry(
    int Tick, int Entity, int VmIndex, int Owner, int Model, int Sequence, float Rate,
    int NewSequenceParity, int AnimationParity, int Weapon, int Effects);

/// <summary>Networked pose parameters of a vehicle (steering, wheel spin and height), normalized 0..1.</summary>
public sealed record PoseEntry(int Tick, int Entity, int Serial, int[] Index, float[] Value);

public sealed record EntityOriginChange(int Tick, int Entity, Vec3 Origin)
    : EntityChange(Tick, Entity);

public sealed record EntityAnglesChange(int Tick, int Entity, Vec3 Angles)
    : EntityChange(Tick, Entity);

public sealed record EntityEyeChange(int Tick, int Entity, Vec3 EyeAngles)
    : EntityChange(Tick, Entity);

public sealed record EntityAnimChange(int Tick, int Entity, int? Sequence, float? Cycle, float? PlaybackRate)
    : EntityChange(Tick, Entity);

public sealed record EntityStateChange(
    int Tick,
    int Entity,
    int? Health,
    int? LifeState,
    int? Flags,
    int? Team,
    int? ModelIndex,
    int? Skin,
    int? Body)
    : EntityChange(Tick, Entity);

public sealed record EntityOwnerChange(int Tick, int Entity, int? Owner, string? Name)
    : EntityChange(Tick, Entity);

public sealed record EntityVehicleChange(int Tick, int Entity, int? Vehicle, int? Parent)
    : EntityChange(Tick, Entity);

public sealed record EntityWeaponChange(int Tick, int Entity, int? Weapon, string? Name)
    : EntityChange(Tick, Entity);

public sealed record EntityDoorChange(int Tick, int Entity, Vec3? Origin, int? DoorState, bool Hidden = false)
    : EntityChange(Tick, Entity);

public sealed class EntityDecodeStats
{
    public PropIndexMode Mode { get; set; }

    public int Packets { get; set; }

    public int PacketsClean { get; set; }

    public int PacketsFailed { get; set; }

    public int EntitiesEntered { get; set; }

    public int EntitiesLeft { get; set; }

    public int OriginUpdates { get; set; }

    public int CameraMatches { get; set; }

    public bool OriginsTrusted { get; set; }
}

/// <summary>
/// Reconstructs entity state from <c>svc_PacketEntities</c> using the send tables in
/// <c>dem_datatables</c>. Enter-PVS applies the selected entity baseline, falling back
/// to the class's instance baseline, before applying explicit property deltas.
/// </summary>
public sealed class EntityWorld
{
    public const int SerialBits = 10;

    // Research aid (see EmitInteresting); an environment read per entity update was 10% of a parse.
    private static readonly string? DumpClass = Environment.GetEnvironmentVariable("GMODDEM_DUMP_CLASS");

    private readonly NetMessageWalker _walker = new();
    private readonly EntitySlots<LiveEntity> _entities = new(1 << NetMessageLayout.MaxEdictBits);
    private readonly EntityFlags _dormant = new(1 << NetMessageLayout.MaxEdictBits);
    private readonly Dictionary<int, int> _entityToPlayerId = [];
    private DataTableSet? _tables;
    private int _classBits;
    private PropIndexMode _mode = PropIndexMode.Unknown;
    private int _zeroBitInt64Width = 64;
    private Vec3? _lastCamera;
    private readonly Dictionary<int, int> _lastTeam = [];
    private readonly Dictionary<int, long> _lastParity = [];
    public IReadOnlyDictionary<int, byte[]> InstanceBaselines { get; set; } = new Dictionary<int, byte[]>();
    private readonly Dictionary<int, (byte[] Data, List<(FlattenedProp Prop, PropValue Value)> Props)>
        _classBaselines = [];

    // The state each baseline leaves on a fresh entity, built once per baseline list.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        List<(FlattenedProp Prop, PropValue Value)>, LiveEntity> _baselineTemplates = new();

    // Delta updates are read into one reused list: nothing keeps them past the update.
    // Which class each entity index holds, as the reading side sees it: deltas are read with
    // it, before (or while) the entity itself is updated.
    private readonly ServerClass?[] _indexClass = new ServerClass?[1 << NetMessageLayout.MaxEdictBits];
    private readonly DecodedPacket _syncDecoded = new();
    private readonly System.Collections.Concurrent.ConcurrentBag<DecodedPacket> _decodedPool = [];

    private LiveEntity BaselineTemplate(
        List<(FlattenedProp Prop, PropValue Value)> baseline, int classId, ServerClass serverClass)
    {
        if (!_baselineTemplates.TryGetValue(baseline, out var template) || template.Class != serverClass)
        {
            template = new LiveEntity(-1, classId, 0, serverClass);
            if (serverClass.IsPlayer)
            {
                template.SetFlags(0);
                template.SetLifeState(0);
            }

            template.TemplateKinds = template.Apply(baseline);
            template.ContendedBaseline = ContendedOf(new PropUpdates(null, baseline), serverClass.ContendedKinds);
            _baselineTemplates.AddOrUpdate(baseline, template);
        }

        return template;
    }

    /// <summary>Team number changes per player entity, from the scoreboard entity.</summary>
    public List<TeamEntry> TeamHistory { get; } = [];

    /// <summary>
    /// Weapon facts straight from the entity stream: "hold" (the SWEP's current hold type),
    /// "shot" (muzzle-flash parity changed) and "active" (a player's active weapon changed).
    /// </summary>
    public List<WeaponLogEntry> WeaponLog { get; } = [];

    public List<RagdollEntry> RagdollLog { get; } = [];

    /// <summary>Every state change of the recording player's view models (CPredictedViewModel).</summary>
    public List<ViewModelEntry> ViewModelLog { get; } = [];

    /// <summary>Vehicle pose parameter changes, the data the game animates cars from.</summary>
    public List<PoseEntry> PoseLog { get; } = [];

    private readonly Dictionary<int, float?[]> _lastPose = [];

    private sealed class ViewModelState
    {
        public int VmIndex, Owner = -1, Model, Sequence, NewSequenceParity, AnimationParity, Weapon = -1, Effects;
        public float Rate = 1f;
        public ViewModelEntry? Last;
    }

    private readonly Dictionary<int, ViewModelState> _viewModels = [];

    private sealed class RagdollState
    {
        public int Serial = -1;
        public Vec3[] Pos = new Vec3[32];
        public Vec3[] Ang = new Vec3[32];
        public int Count;
    }

    private readonly Dictionary<int, RagdollState> _ragdolls = [];

    // Entering entities are delta-encoded against these per-entity baseline snapshots,
    // not their last live state. Two slots, switched by the packet header, indexed by entity.
    // A baseline update copies one slot over the other, up to the highest index ever stored.
    private readonly EntityBaseline?[][] _baselineEntities =
        [new EntityBaseline?[1 << NetMessageLayout.MaxEdictBits], new EntityBaseline?[1 << NetMessageLayout.MaxEdictBits]];
    private int _baselineHighest = -1;

    /// <summary>
    /// An entering entity's properties kept as its baseline: the baseline it was sent against
    /// and its delta, merged into one list only if another entity is ever sent against it.
    /// </summary>
    internal sealed class EntityBaseline(
        int classId,
        EntityBaseline? source,
        List<(FlattenedProp Prop, PropValue Value)>? classBaseline,
        List<(FlattenedProp Prop, PropValue Value)> delta)
    {
        private List<(FlattenedProp Prop, PropValue Value)>? _merged;

        public int ClassId { get; } = classId;

        /// <summary>Its properties of the class's contended kinds (set when it is read).</summary>
        public List<(FlattenedProp Prop, PropValue Value)> Contended { get; init; } = [];

        /// <summary>
        /// The state its properties leave on a fresh entity: the entering entity's own state once
        /// applied (set by the applying side, before any entity entering against it is applied).
        /// </summary>
        public LiveEntity? Template { get; set; }

        /// <summary>
        /// Its properties: the delta its entity entered with merged over the baseline that was
        /// sent against (another entity baseline, a class baseline or none). Merged only when
        /// read, down a chain of entity baselines not read yet, without recursing. Either side
        /// may read it; a list once made is never changed, so two making it make the same.
        /// </summary>
        public List<(FlattenedProp Prop, PropValue Value)> Props
        {
            get
            {
                if (_merged is { } merged)
                {
                    return merged;
                }

                var chain = new List<EntityBaseline>();
                for (var b = this; ; b = b._source!)
                {
                    chain.Add(b);
                    if (b._source is null || b._source._merged is not null)
                    {
                        break;
                    }
                }

                for (var i = chain.Count - 1; i >= 0; i--)
                {
                    var b = chain[i];
                    var under = b._source is { } s ? s._merged : b._classBaseline;
                    b._merged = new PropUpdates(under, b._delta).ToList();
                }

                return _merged!;
            }
        }

        private readonly EntityBaseline? _source = source;
        private readonly List<(FlattenedProp Prop, PropValue Value)>? _classBaseline = classBaseline;
        private readonly List<(FlattenedProp Prop, PropValue Value)> _delta = delta;
    }

    private readonly Dictionary<int, (int? Index, int Serial)> _lastActiveWeapon = [];

    /// <summary>Weapon class name per entity handle (index, serial), as last seen.</summary>
    public Dictionary<(int Index, int Serial), string> HandleNames { get; } = [];

    public DataTableSet? Tables => _tables;

    public PropIndexMode Mode => _mode;

    public EntityDecodeStats Stats { get; } = new();

    public int? RecorderEntity { get; private set; }

    private readonly Dictionary<int, int> _tickBaseUpdates = [];

    /// <summary>
    /// The entity that receives the local-player tables (m_nTickBase) is the recording
    /// player's own body, however the camera or the user-info table were matched.
    /// </summary>
    public int? LocalPlayerEntity
    {
        get
        {
            if (_tickBaseUpdates.Count == 0)
            {
                return null;
            }

            var best = _tickBaseUpdates.MaxBy(pair => pair.Value);
            return best.Value >= 100 ? best.Key : null;
        }
    }

    public void LoadTables(byte[] payload) => AttachTables(DataTableSet.Parse(payload));

    public void AttachTables(DataTableSet tables)
    {
        _classBaselines.Clear();
        _tables = tables;
        var count = Math.Max(tables.ClassDefs.Count, tables.Classes.Count);
        count = Math.Max(count, 1);
        _classBits = BitMath.Log2(count) + 1;
    }

    public void ForceMode(PropIndexMode mode)
    {
        _classBaselines.Clear();
        _mode = mode;
        Stats.Mode = mode;
    }

    public void BindPlayer(int entityIndex, int playerId) => _entityToPlayerId[entityIndex] = playerId;

    public int? PlayerIdFor(int entityIndex) =>
        _entityToPlayerId.TryGetValue(entityIndex, out var id) ? id : null;

    public EntitySnapshot? Snapshot(int entityIndex) =>
        _entities.TryGetValue(entityIndex, out var live) ? live.ToSnapshot() : null;

    public List<EntityChange> ApplyPacket(int tick, byte[] payload, Vec3? cameraOrigin)
    {
        DecodeInto(payload, _syncDecoded);
        return ApplyDecoded(tick, _syncDecoded, cameraOrigin);
    }

    /// <summary>
    /// One packet's entity updates, read and resolved against their baselines but not yet
    /// applied to the live entities. Reading needs only the tables, the baselines and which
    /// class each index holds, never the entities' state, so one packet can be read on one
    /// thread while an earlier one is applied on another. Applying the records in order has the
    /// same effect as reading and applying each update in turn.
    /// </summary>
    public sealed class DecodedPacket
    {
        internal readonly List<EntityRecord> Records = [];

        // The delta properties of the packet's updates, each update a run of them.
        internal readonly List<(FlattenedProp Prop, PropValue Value)> Props = [];

        internal void Reset()
        {
            Records.Clear();
            Props.Clear();
        }
    }

    internal enum EntityOp : byte
    {
        Leave,
        Enter,
        Delta,
        Delete,
    }

    /// <summary>
    /// One update of a packet. An entering entity carries its class, serial, the baseline it was
    /// sent against and its properties merged over it; a delta carries its run of properties.
    /// </summary>
    internal readonly record struct EntityRecord(
        EntityOp Op,
        int Index,
        bool Deleted = false,
        int ClassId = 0,
        int Serial = 0,
        ServerClass? Class = null,
        List<(FlattenedProp Prop, PropValue Value)>? BaselineProps = null,
        PropUpdates Props = default,
        EntityBaseline? Source = null,
        EntityBaseline? Created = null);

    /// <summary>Reads a packet's entity updates without applying them (see <see cref="DecodedPacket"/>).</summary>
    public DecodedPacket DecodePacket(byte[] payload)
    {
        var decoded = _decodedPool.TryTake(out var pooled) ? pooled : new DecodedPacket();
        DecodeInto(payload, decoded);
        return decoded;
    }

    /// <summary>Hands a packet back once applied, for its lists to be reused.</summary>
    public void Recycle(DecodedPacket decoded)
    {
        decoded.Reset();
        _decodedPool.Add(decoded);
    }

    private void DecodeInto(byte[] payload, DecodedPacket decoded)
    {
        decoded.Reset();
        if (_tables is null || _tables.Overflowed || _tables.Classes.Count == 0)
        {
            return;
        }

        var mark = Profiler.Now();
        var walk = _walker.Walk(payload);
        Profiler.Add("ent:walk", mark);
        foreach (var span in walk.Messages)
        {
            if (span.Type != NetMessageType.SvcPacketEntities)
            {
                continue;
            }

            DecodeMessage(payload, span.StartBit, decoded);
        }
    }

    /// <summary>Applies a read packet's updates to the live entities, in order.</summary>
    public List<EntityChange> ApplyDecoded(int tick, DecodedPacket decoded, Vec3? cameraOrigin)
    {
        _lastCamera = cameraOrigin;
        var changes = new List<EntityChange>();
        foreach (var record in decoded.Records)
        {
            ApplyRecord(tick, record, cameraOrigin, changes);
        }

        return changes;
    }

    public PropIndexMode Calibrate(IReadOnlyList<(int Tick, byte[] Payload, Vec3? Camera)> packets)
    {
        if (_tables is null || packets.Count == 0)
        {
            return PropIndexMode.Unknown;
        }

        var sample = packets.Count > 40 ? packets.Take(40).ToList() : packets;
        PropIndexMode best = PropIndexMode.Source2013;
        var bestInt64Width = 64;
        var bestScore = int.MinValue;
        var bestPackets = 0;

        foreach (var mode in new[] { PropIndexMode.Source2013, PropIndexMode.CsgoOldWay, PropIndexMode.CsgoNewWay })
        {
            foreach (var int64Width in new[] { 64, 60, 33 })
            {
                var candidate = new EntityWorld();
                candidate.AttachTables(_tables);
                candidate.ForceMode(mode);
                candidate._zeroBitInt64Width = int64Width;
                foreach (var (tick, payload, camera) in sample)
                {
                    candidate.ApplyPacket(tick, payload, camera);
                }

                var stats = candidate.Stats;
                var score = (stats.OriginsTrusted ? 1_000_000 : 0)
                    + (stats.PacketsClean * 20)
                    + stats.EntitiesEntered
                    + (stats.CameraMatches * 100)
                    - (stats.PacketsFailed * 5);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = mode;
                    bestInt64Width = int64Width;
                    bestPackets = stats.Packets;
                }
            }
        }

        if (bestPackets == 0)
        {
            return PropIndexMode.Unknown;
        }

        _zeroBitInt64Width = bestInt64Width;
        ForceMode(best);
        return best;
    }

    public PropIndexMode ChooseMode(byte[] payload) =>
        Calibrate([(0, payload, null)]);

    public string ProbeApplyUntilFail(byte[] payload, PropIndexMode mode)
    {
        if (_tables is null)
        {
            return "no tables";
        }

        ForceMode(mode);
        var walk = _walker.Walk(payload);
        foreach (var span in walk.Messages)
        {
            if (span.Type != NetMessageType.SvcPacketEntities)
            {
                continue;
            }

            var reader = new BitReader(payload);
            if (!TryReadHeader(ref reader, span.StartBit, out var header))
            {
                return "bad header";
            }

            var entered = 0;
            var lastClass = "";
            var lastFields = "";
            var recent = new List<string>();
            var index = -1;
            var endBit = header.DataStartBit + header.LengthBits;
            for (var i = 0; i < header.UpdatedEntries; i++)
            {
                if (reader.BitsRead >= endBit || reader.IsOverflowed)
                {
                    return $"eof at i={i} entered={entered} leftover={endBit - reader.BitsRead} lastFields={lastFields}";
                }

                index += 1 + (int)reader.ReadUBitVar();
                var leavePvs = reader.ReadOneBit() != 0;
                if (leavePvs)
                {
                    reader.ReadOneBit();
                    continue;
                }

                var enterPvs = reader.ReadOneBit() != 0;
                ServerClass? serverClass;
                if (enterPvs)
                {
                    var classId = (int)reader.ReadUBitLong(_classBits);
                    reader.ReadUBitLong(SerialBits);
                    if (!_tables.ClassesById.TryGetValue(classId, out serverClass)
                        && classId >= 0 && classId < _tables.Classes.Count)
                    {
                        serverClass = _tables.Classes[classId];
                    }

                    if (serverClass is null)
                    {
                        return $"unknown class {classId} after entered={entered} e={index}";
                    }
                }
                else if (!_entities.TryGetValue(index, out var existing))
                {
                    return $"delta missing e={index} after entered={entered} last={lastClass} fields={lastFields} recent={string.Join(",", recent)}";
                }
                else
                {
                    serverClass = existing.Class;
                }

                var start = reader.BitsRead;
                if (!TryReadProps(ref reader, serverClass, endBit, out var updates))
                {
                    return $"props fail i={i} e={index} class={serverClass.Name} flat={serverClass.Flattened.Count} entered={entered} last={lastClass} lastFields={lastFields} bits={reader.BitsRead - start} overflow={reader.IsOverflowed}";
                }

                lastFields = $"{updates.Count}b{reader.BitsRead - start}:{SummarizeUpdates(updates)}";
                if (enterPvs)
                {
                    _entities[index] = new LiveEntity(index, serverClass.ClassId, 0, serverClass);
                    _indexClass[index] = serverClass;
                    entered++;
                    lastClass = $"{serverClass.Name}#{index}";
                    recent.Add(lastClass);
                    if (recent.Count > 8)
                    {
                        recent.RemoveAt(0);
                    }
                }
            }

            return $"all {header.UpdatedEntries} ok entered={entered} leftover={endBit - reader.BitsRead}";
        }

        return "no packet entities";
    }

    /// <summary>
    /// After the first unknown-delta, try reading class+serial as if the flags had been enter-PVS.
    /// If that class is known, the snapshot may encode some entities without the enter bit.
    /// </summary>
    public string PeekAfterFail(byte[] payload, PropIndexMode mode)
    {
        if (_tables is null)
        {
            return "no tables";
        }

        _entities.Clear();
        Array.Clear(_indexClass);
        ForceMode(mode);
        var walk = _walker.Walk(payload);
        foreach (var span in walk.Messages)
        {
            if (span.Type != NetMessageType.SvcPacketEntities)
            {
                continue;
            }

            var reader = new BitReader(payload);
            if (!TryReadHeader(ref reader, span.StartBit, out var header))
            {
                return "bad header";
            }

            var index = -1;
            var endBit = header.DataStartBit + header.LengthBits;
            var entered = 0;
            for (var i = 0; i < header.UpdatedEntries; i++)
            {
                index += 1 + (int)reader.ReadUBitVar();
                var leavePvs = reader.ReadOneBit() != 0;
                if (leavePvs)
                {
                    reader.ReadOneBit();
                    continue;
                }

                var enterPvs = reader.ReadOneBit() != 0;
                if (!enterPvs && !_entities.ContainsKey(index))
                {
                    var classId = (int)reader.PeekUBitLong(_classBits);
                    var saved = reader.BitsRead;
                    var readClass = (int)reader.ReadUBitLong(_classBits);
                    var serial = (int)reader.ReadUBitLong(SerialBits);
                    _tables.ClassesById.TryGetValue(readClass, out var guess);
                    reader.Seek(saved);
                    var bits = new char[24];
                    for (var b = 0; b < bits.Length && !reader.IsOverflowed; b++)
                    {
                        bits[b] = reader.ReadOneBit() == 0 ? '0' : '1';
                    }

                    return $"i={i} e={index} entered={entered} classBits={_classBits} peekClass={classId}/{guess?.Name} serial={serial} bits={new string(bits)}";
                }

                ServerClass? serverClass;
                if (enterPvs)
                {
                    var classId = (int)reader.ReadUBitLong(_classBits);
                    reader.ReadUBitLong(SerialBits);
                    if (!_tables.ClassesById.TryGetValue(classId, out serverClass))
                    {
                        return $"unknown class {classId}";
                    }
                }
                else
                {
                    serverClass = _entities[index].Class;
                }

                if (!TryReadProps(ref reader, serverClass, endBit, out _))
                {
                    return $"props fail e={index} {serverClass.Name}";
                }

                if (enterPvs)
                {
                    _entities[index] = new LiveEntity(index, serverClass.ClassId, 0, serverClass);
                    _indexClass[index] = serverClass;
                    entered++;
                }
            }

            return "no fail";
        }

        return "none";
    }

    public string PeekAfterClass(byte[] payload, int serialBits, int peekBits)
    {
        if (_tables is null)
        {
            return "";
        }

        var walk = _walker.Walk(payload);
        foreach (var span in walk.Messages)
        {
            if (span.Type != NetMessageType.SvcPacketEntities)
            {
                continue;
            }

            var reader = new BitReader(payload);
            if (!TryReadHeader(ref reader, span.StartBit, out var header))
            {
                continue;
            }

            var index = -1;
            for (var i = 0; i < header.UpdatedEntries && !reader.IsOverflowed; i++)
            {
                index += 1 + (int)reader.ReadUBitVar();
                if (reader.ReadOneBit() != 0)
                {
                    reader.ReadOneBit();
                    continue;
                }

                if (reader.ReadOneBit() == 0)
                {
                    continue;
                }

                var classId = (int)reader.ReadUBitLong(_classBits);
                var serial = (int)reader.ReadUBitLong(serialBits);
                var bits = new char[peekBits];
                for (var b = 0; b < peekBits; b++)
                {
                    bits[b] = reader.ReadOneBit() == 0 ? '0' : '1';
                }

                _tables.ClassesById.TryGetValue(classId, out var serverClass);
                return $"class={classId}/{serverClass?.Name} serial={serial} serialBits={serialBits} bits={new string(bits)}";
            }
        }

        return "none";
    }

    public readonly record struct FirstEnterProbe(
        bool IsDelta,
        int UpdatedEntries,
        int LengthBits,
        int EntityIndex,
        int ClassId,
        int Serial,
        bool KnownClass,
        string? ClassName,
        int ClassBits);

    /// <summary>
    /// Reads only the first enter-PVS header in a payload, stopping before property bits.
    /// Used to check class-id width and serial-number width without committing to a prop encoding.
    /// </summary>
    public readonly record struct PropStreamProbe(
        int ClassId,
        string? ClassName,
        int FlattenedCount,
        int FieldsRead,
        int LastIndex,
        string? FailedAt,
        bool Overflowed,
        int BitsConsumed,
        int LengthBits,
        string? Fields);

    public PropStreamProbe? ProbeFirstPropStream(byte[] payload, PropIndexMode mode)
    {
        if (_tables is null)
        {
            return null;
        }

        ForceMode(mode);
        var walk = _walker.Walk(payload);
        foreach (var span in walk.Messages)
        {
            if (span.Type != NetMessageType.SvcPacketEntities)
            {
                continue;
            }

            var reader = new BitReader(payload);
            if (!TryReadHeader(ref reader, span.StartBit, out var header))
            {
                continue;
            }

            var index = -1;
            for (var i = 0; i < header.UpdatedEntries && !reader.IsOverflowed; i++)
            {
                index += 1 + (int)reader.ReadUBitVar();
                var leavePvs = reader.ReadOneBit() != 0;
                if (leavePvs)
                {
                    reader.ReadOneBit();
                    continue;
                }

                if (reader.ReadOneBit() == 0)
                {
                    continue;
                }

                var classId = (int)reader.ReadUBitLong(_classBits);
                reader.ReadUBitLong(SerialBits);
                if (!_tables.ClassesById.TryGetValue(classId, out var serverClass)
                    && classId >= 0 && classId < _tables.Classes.Count)
                {
                    serverClass = _tables.Classes[classId];
                }

                if (serverClass is null)
                {
                    return new PropStreamProbe(classId, null, 0, 0, -1, "unknown class", reader.IsOverflowed, 0, header.LengthBits, null);
                }

                var start = reader.BitsRead;
                var last = -1;
                var fields = 0;
                var trail = new List<string>();
                var newWay = false;
                if (mode == PropIndexMode.CsgoNewWay)
                {
                    newWay = reader.ReadOneBit() != 0;
                }

                string Dump() => string.Join("; ", trail);

                while (true)
                {
                    if (reader.IsOverflowed)
                    {
                        return new PropStreamProbe(
                            classId, serverClass.Name, serverClass.Flattened.Count, fields, last,
                            "overflow before index", true, reader.BitsRead - start, header.LengthBits, Dump());
                    }

                    var next = ReadFieldIndex(ref reader, last, newWay);
                    if (next == -1)
                    {
                        return new PropStreamProbe(
                            classId, serverClass.Name, serverClass.Flattened.Count, fields, last,
                            reader.IsOverflowed ? "overflow at end marker" : "ok",
                            reader.IsOverflowed, reader.BitsRead - start, header.LengthBits, Dump());
                    }

                    if ((uint)next >= (uint)serverClass.Flattened.Count)
                    {
                        trail.Add($"#{next}?");
                        return new PropStreamProbe(
                            classId, serverClass.Name, serverClass.Flattened.Count, fields, next,
                            $"index {next} >= {serverClass.Flattened.Count}",
                            reader.IsOverflowed, reader.BitsRead - start, header.LengthBits, Dump());
                    }

                    last = next;
                    var prop = serverClass.Flattened[next];
                    var value = PropDecoder.Decode(ref reader, prop, _zeroBitInt64Width);
                    trail.Add($"{next}:{prop.Name}/{prop.Prop.Type}/{prop.Prop.Bits}");
                    if (value is null || reader.IsOverflowed)
                    {
                        return new PropStreamProbe(
                            classId, serverClass.Name, serverClass.Flattened.Count, fields, next,
                            $"decode {prop.Prop.Type} {prop.Table}.{prop.Name} bits={prop.Prop.Bits} flags={prop.Prop.Flags}",
                            reader.IsOverflowed, reader.BitsRead - start, header.LengthBits, Dump());
                    }

                    fields++;
                    if (fields > 4096)
                    {
                        return new PropStreamProbe(
                            classId, serverClass.Name, serverClass.Flattened.Count, fields, next,
                            "too many fields", true, reader.BitsRead - start, header.LengthBits, Dump());
                    }
                }
            }
        }

        return null;
    }

    public FirstEnterProbe? ProbeFirstEnter(byte[] payload)
    {
        if (_tables is null)
        {
            return null;
        }

        var walk = _walker.Walk(payload);
        foreach (var span in walk.Messages)
        {
            if (span.Type != NetMessageType.SvcPacketEntities)
            {
                continue;
            }

            var reader = new BitReader(payload);
            if (!TryReadHeader(ref reader, span.StartBit, out var header))
            {
                continue;
            }

            var index = -1;
            for (var i = 0; i < header.UpdatedEntries && !reader.IsOverflowed; i++)
            {
                index += 1 + (int)reader.ReadUBitVar();
                var leavePvs = reader.ReadOneBit() != 0;
                if (leavePvs)
                {
                    reader.ReadOneBit();
                    continue;
                }

                var enterPvs = reader.ReadOneBit() != 0;
                if (!enterPvs)
                {
                    continue;
                }

                var classId = (int)reader.ReadUBitLong(_classBits);
                var serial = (int)reader.ReadUBitLong(SerialBits);
                _tables.ClassesById.TryGetValue(classId, out var serverClass);
                if (serverClass is null && classId >= 0 && classId < _tables.Classes.Count)
                {
                    serverClass = _tables.Classes[classId];
                }

                return new FirstEnterProbe(
                    header.IsDelta,
                    header.UpdatedEntries,
                    header.LengthBits,
                    index,
                    classId,
                    serial,
                    serverClass is not null,
                    serverClass?.Name,
                    _classBits);
            }
        }

        return null;
    }

    private void DecodeMessage(byte[] payload, int startBit, DecodedPacket decoded)
    {
        if (_mode == PropIndexMode.Unknown)
        {
            ChooseMode(payload);
            if (_mode == PropIndexMode.Unknown)
            {
                return;
            }
        }

        var reader = new BitReader(payload);
        if (!TryReadHeader(ref reader, startBit, out var header))
        {
            Stats.PacketsFailed++;
            Stats.Packets++;
            return;
        }

        Stats.Packets++;
        var ok = DecodeEntities(ref reader, header, decoded);
        var consumed = reader.BitsRead - header.DataStartBit;
        if (!ok || reader.IsOverflowed || consumed > header.LengthBits)
        {
            Stats.PacketsFailed++;
            return;
        }

        if (header.LengthBits - consumed < 8)
        {
            Stats.PacketsClean++;
        }
    }

    private static bool TryReadHeader(ref BitReader reader, int startBit, out PacketEntitiesHeader header)
    {
        header = default;
        reader.Seek(startBit);
        reader.ReadUBitLong(NetMessageLayout.TypeBits);
        var maxEntries = (int)reader.ReadUBitLong(NetMessageLayout.MaxEdictBits);
        var isDelta = reader.ReadOneBit() != 0;
        var deltaFrom = 0;
        if (isDelta)
        {
            deltaFrom = reader.ReadLong();
        }

        var baseline = reader.ReadOneBit() != 0;
        var updated = (int)reader.ReadUBitLong(NetMessageLayout.MaxEdictBits);
        var lengthBits = (int)reader.ReadUBitLong(NetMessageLayout.DeltaSizeBits);
        var updateBaseline = reader.ReadOneBit() != 0;
        if (reader.IsOverflowed || lengthBits < 0 || lengthBits > reader.BitsLeft)
        {
            return false;
        }

        header = new PacketEntitiesHeader(
            maxEntries, isDelta, deltaFrom, baseline, updated, lengthBits, updateBaseline, reader.BitsRead);
        return true;
    }

    /// <summary>
    /// Reads a packet's updates into records, resolving entering entities against their
    /// baselines. Returns false where the packet stops making sense; the records read before
    /// that point are kept (and applied), as the engine keeps what it applied.
    /// </summary>
    private bool DecodeEntities(ref BitReader reader, PacketEntitiesHeader header, DecodedPacket decoded)
    {
        var records = decoded.Records;
        var endBit = header.DataStartBit + header.LengthBits;
        var index = -1;
        // Entering entities are sent as a delta against the class baseline in use. A baseline
        // update promotes this packet's entering entities to the other slot (CopyEntityBaseline
        // first), so "weapon not sent" means "same as that baseline", which can be a real weapon.
        var baselineSlot = header.Baseline ? 1 : 0;
        if (header.UpdateBaseline)
        {
            Array.Copy(_baselineEntities[baselineSlot], _baselineEntities[1 - baselineSlot], _baselineHighest + 1);
        }
        for (var i = 0; i < header.UpdatedEntries; i++)
        {
            if (reader.BitsRead >= endBit || reader.IsOverflowed)
            {
                return false;
            }

            index += 1 + (int)reader.ReadUBitVar();
            if ((uint)index >= 1u << NetMessageLayout.MaxEdictBits)
            {
                return false;
            }

            var leavePvs = reader.ReadOneBit() != 0;
            if (leavePvs)
            {
                var deleted = reader.ReadOneBit() != 0;
                if (deleted)
                {
                    _indexClass[index] = null;
                }

                records.Add(new EntityRecord(EntityOp.Leave, index, Deleted: deleted));
                continue;
            }

            var enterPvs = reader.ReadOneBit() != 0;
            if (enterPvs)
            {
                var classId = (int)reader.ReadUBitLong(_classBits);
                var serial = (int)reader.ReadUBitLong(SerialBits);
                if (!_tables!.ClassesById.TryGetValue(classId, out var serverClass)
                    && classId >= 0 && classId < _tables.Classes.Count)
                {
                    serverClass = _tables.Classes[classId];
                }

                if (serverClass is null)
                {
                    return false;
                }

                var mark = Profiler.DetailNow();
                if (!TryReadProps(ref reader, serverClass, endBit, out var updates))
                {
                    return false;
                }
                Profiler.AddDetail("ent:read_props", mark);

                mark = Profiler.DetailNow();
                List<(FlattenedProp Prop, PropValue Value)>? baselineProps = null;
                EntityBaseline? source = null;
                if (_baselineEntities[baselineSlot][index] is { } baselineEntity
                    && baselineEntity.ClassId == classId)
                {
                    // Its properties are merged only if the applying side reads them.
                    source = baselineEntity;
                }
                else if (InstanceBaselines.TryGetValue(classId, out var baselineData))
                {
                    if (!_classBaselines.TryGetValue(classId, out var cached)
                        || !ReferenceEquals(cached.Data, baselineData))
                    {
                        var baselineReader = new BitReader(baselineData);
                        if (!TryReadProps(ref baselineReader, serverClass, baselineData.Length * 8, out var baselineDecoded))
                            throw new InvalidDataException($"Could not decode instance baseline for {serverClass.Name} ({classId}).");
                        cached = (baselineData, baselineDecoded);
                        _classBaselines[classId] = cached;
                    }
                    baselineProps = cached.Props;
                }
                Profiler.CountDetail("ent:enters");
                Profiler.CountDetail("ent:enter_delta_props", updates.Count);
                Profiler.CountDetail(baselineProps is null && source is null ? "ent:enter_no_baseline"
                    : serverClass.ApplyOrderFree ? "ent:enter_template" : "ent:enter_merge");
                var entered = new PropUpdates(baselineProps, updates);
                EntityBaseline? created = null;
                if (header.UpdateBaseline)
                {
                    created = new EntityBaseline(classId, source, baselineProps, updates)
                    {
                        Contended = ContendedOf(
                            new PropUpdates(
                                source?.Contended ?? (baselineProps is null ? null : ClassContended(baselineProps, serverClass)),
                                updates),
                            serverClass.ContendedKinds),
                    };
                    _baselineEntities[1 - baselineSlot][index] = created;
                    _baselineHighest = Math.Max(_baselineHighest, index);
                }
                Profiler.AddDetail("ent:baseline", mark);

                _indexClass[index] = serverClass;
                records.Add(new EntityRecord(
                    EntityOp.Enter, index, ClassId: classId, Serial: serial, Class: serverClass,
                    BaselineProps: baselineProps, Props: entered, Source: source, Created: created));
                continue;
            }

            if (_indexClass[index] is not { } existingClass)
            {
                return false;
            }

            var deltaMark = Profiler.DetailNow();
            var props = decoded.Props;
            var start = props.Count;
            if (!TryReadPropsInto(ref reader, existingClass, endBit, props))
            {
                return false;
            }
            Profiler.AddDetail("ent:read_props", deltaMark);
            Profiler.CountDetail("ent:deltas");
            Profiler.CountDetail("ent:delta_props", props.Count - start);
            records.Add(new EntityRecord(EntityOp.Delta, index, Props: new PropUpdates(null, props, start, props.Count - start)));
        }

        // Dormant entities can be deleted without appearing in UpdatedEntries.
        // Delta packets carry a separate continuation-bit / entity-index list.
        if (header.IsDelta && reader.BitsRead < endBit)
        {
            var removed = new List<int>();
            while (true)
            {
                if (reader.BitsRead >= endBit) return false;
                if (reader.ReadOneBit() == 0) break;
                if (endBit - reader.BitsRead < NetMessageLayout.MaxEdictBits) return false;
                removed.Add((int)reader.ReadUBitLong(NetMessageLayout.MaxEdictBits));
            }

            foreach (var entityIndex in removed)
            {
                _indexClass[entityIndex] = null;
                records.Add(new EntityRecord(EntityOp.Delete, entityIndex));
            }
        }

        return !reader.IsOverflowed && reader.BitsRead <= endBit;
    }

    private void ApplyRecord(int tick, EntityRecord record, Vec3? camera, List<EntityChange>? changes)
    {
        var index = record.Index;
        switch (record.Op)
        {
            case EntityOp.Leave:
            {
                var deleted = record.Deleted;
                // A deleted weapon (dropped, consumed, unequipped) is gone from every
                // inventory; one that merely left view is still owned.
                if (deleted && _entities.TryGetValue(index, out var removed)
                    && removed.Class.Name.StartsWith("CWeapon", StringComparison.Ordinal))
                {
                    WeaponLog.Add(new WeaponLogEntry(tick, "gone", index, null, 0, removed.Serial));
                }

                Fires.Remove(tick, index);
                if (deleted)
                {
                    RemoveEntity(index);
                }
                else
                {
                    // Leaving PVS makes the client entity dormant, not deleted. A later
                    // delta can reference a frame where it was still visible.
                    _dormant.Add(index);
                }
                changes?.Add(new EntityRemoveChange(tick, index, deleted));
                Stats.EntitiesLeft++;
                break;
            }

            case EntityOp.Enter:
            {
                var classId = record.ClassId;
                var serial = record.Serial;
                var serverClass = record.Class!;
                var baselineProps = record.BaselineProps;
                var entered = record.Props;
                var mark = Profiler.DetailNow();
                int? previousHeld = _entities.TryGetValue(index, out var previous)
                    ? previous.LastEmittedWeapon
                    : null;
                if (previous is not null && previous.Serial != serial && previous.IsWeapon)
                {
                    WeaponLog.Add(new WeaponLogEntry(tick, "gone", index, null, 0, previous.Serial));
                }
                var live = new LiveEntity(index, classId, serial, serverClass);
                ulong kinds;
                if (baselineProps is not null || record.Source is not null)
                {
                    // The baseline's state (kept with an entity baseline, or applied once per
                    // class baseline) is copied and the delta applied over it. A field two of the
                    // class's properties write (a player's two origins, an animated entity's
                    // layer cycles) ends with the later of them in index order, so when the delta
                    // writes one, those fields are applied in order on a fresh entity from the
                    // baseline's properties that write them merged with the delta, and copied.
                    LiveEntity template;
                    List<(FlattenedProp Prop, PropValue Value)> contendedBaseline;
                    if (record.Source?.Template is { } kept && kept.Class == serverClass)
                    {
                        template = kept;
                        contendedBaseline = record.Source.Contended;
                    }
                    else
                    {
                        template = BaselineTemplate(baselineProps ?? record.Source!.Props, classId, serverClass);
                        contendedBaseline = template.ContendedBaseline;
                    }

                    live.CopyNetworkedFrom(template);
                    var deltaKinds = live.Apply(entered.Delta);
                    kinds = template.TemplateKinds | deltaKinds;
                    if ((deltaKinds & serverClass.ContendedKinds) != 0)
                    {
                        var shared = new LiveEntity(index, classId, serial, serverClass);
                        if (serverClass.IsPlayer)
                        {
                            shared.SetFlags(0);
                            shared.SetLifeState(0);
                        }

                        shared.Apply(new PropUpdates(contendedBaseline, entered.Delta));
                        live.CopyFields(shared, serverClass.ContendedKinds);
                    }
                }
                else
                {
                    // A field written by two of the class's properties (a player's two
                    // origins, an animated entity's layer cycles) ends with the later one,
                    // so the merged view is applied in index order.
                    if (serverClass.IsPlayer)
                    {
                        live.SetFlags(0);
                        live.SetLifeState(0);
                    }
                    kinds = live.Apply(entered);
                }
                Profiler.AddDetail("ent:apply", mark);

                if (record.Created is { } created)
                {
                    var state = new LiveEntity(-1, classId, 0, serverClass);
                    state.CopyNetworkedFrom(live);
                    state.TemplateKinds = kinds;
                    created.Template = state;
                }

                live.LastEmittedWeapon = previousHeld;
                if (previous is not null && previous.Serial != serial) Fires.Remove(tick,index);
                _entities[index] = live;
                _dormant.Remove(index);
                changes?.Add(new EntitySpawnChange(
                    tick,
                    index,
                    serverClass.Name,
                    serverClass.IsPlayer,
                    classId,
                    serial,
                    live.DisplayName,
                    live.EffectiveOwner,
                    live.IsWeapon,
                    live.IsDoor,
                    live.IsVehicle));
                live.MarkSpawnLinks();
                mark = Profiler.DetailNow();
                // Of the merged view, only some classes read more than the delta.
                if (record.Source is { } sourceBaseline
                    && (serverClass.IsCWeapon || serverClass.IsViewModel || serverClass.IsRagdoll
                        || serverClass.IsVehicle || serverClass.IsPlayerResource || DumpClass is { Length: > 0 }))
                {
                    entered = new PropUpdates(sourceBaseline.Props, entered.Delta);
                }

                EmitInteresting(tick, live, entered, camera, changes, spawned: true, kinds);
                Profiler.AddDetail("ent:emit", mark);
                Stats.EntitiesEntered++;
                break;
            }

            case EntityOp.Delta:
            {
                var existing = _entities[index];
                var delta = record.Props;
                var deltaMark = Profiler.DetailNow();
                var deltaKinds = existing.Apply(delta);
                Profiler.AddDetail("ent:apply", deltaMark);
                var reappeared = _dormant.Remove(index);
                if (reappeared)
                {
                    changes?.Add(new EntitySpawnChange(
                        tick, index, existing.Class.Name, existing.Class.IsPlayer,
                        existing.ClassId, existing.Serial, existing.DisplayName, existing.EffectiveOwner,
                        existing.IsWeapon, existing.IsDoor, existing.IsVehicle));
                }
                deltaMark = Profiler.DetailNow();
                EmitInteresting(tick, existing, delta, camera, changes, spawned: reappeared, deltaKinds);
                Profiler.AddDetail("ent:emit", deltaMark);
                break;
            }

            case EntityOp.Delete:
            {
                if (_entities.TryGetValue(index, out var entity) && entity.IsWeapon)
                {
                    WeaponLog.Add(new WeaponLogEntry(tick, "gone", index, null, 0, entity.Serial));
                }
                Fires.Remove(tick, index);
                RemoveEntity(index);
                changes?.Add(new EntityRemoveChange(tick, index, true));
                Stats.EntitiesLeft++;
                break;
            }
        }
    }

    // Reading side: the contended properties of each class baseline list.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        List<(FlattenedProp Prop, PropValue Value)>, List<(FlattenedProp Prop, PropValue Value)>> _classContended = new();

    private List<(FlattenedProp Prop, PropValue Value)> ClassContended(
        List<(FlattenedProp Prop, PropValue Value)> baseline, ServerClass serverClass)
    {
        if (!_classContended.TryGetValue(baseline, out var contended))
        {
            contended = ContendedOf(new PropUpdates(null, baseline), serverClass.ContendedKinds);
            _classContended.AddOrUpdate(baseline, contended);
        }

        return contended;
    }

    private static List<(FlattenedProp Prop, PropValue Value)> ContendedOf(PropUpdates props, ulong contended)
    {
        var list = new List<(FlattenedProp Prop, PropValue Value)>();
        if (contended == 0)
        {
            return list;
        }

        foreach (var entry in props)
        {
            if ((contended & (1UL << (int)entry.Prop.Kind)) != 0)
            {
                list.Add(entry);
            }
        }

        return list;
    }

    // The kinds of the delta's properties (the part of an entering update not from its baseline).
    private static ulong KindsOf(PropUpdates entered)
    {
        var kinds = 0UL;
        var delta = entered.Delta;
        for (var i = 0; i < delta.Count; i++)
        {
            kinds |= 1UL << (int)delta[i].Prop.Kind;
        }

        return kinds;
    }

    private void RemoveEntity(int index)
    {
        _entities.Remove(index);
        _entityToPlayerId.Remove(index);
        _dormant.Remove(index);
    }

    private bool TryReadProps(
        ref BitReader reader,
        ServerClass serverClass,
        int endBit,
        out List<(FlattenedProp Prop, PropValue Value)> updates)
    {
        updates = [];
        return TryReadPropsInto(ref reader, serverClass, endBit, updates);
    }

    private bool TryReadPropsInto(
        ref BitReader reader,
        ServerClass serverClass,
        int endBit,
        List<(FlattenedProp Prop, PropValue Value)> updates)
    {
        var last = -1;
        var flattened = serverClass.Flattened;
        var newWay = false;
        if (_mode == PropIndexMode.CsgoNewWay || _mode == PropIndexMode.CsgoOldWay)
        {
            newWay = _mode == PropIndexMode.CsgoNewWay && reader.ReadOneBit() != 0;
        }

        while (true)
        {
            if (reader.BitsRead >= endBit || reader.IsOverflowed)
            {
                return false;
            }

            var next = ReadFieldIndex(ref reader, last, newWay);
            if (next == -1)
            {
                return !reader.IsOverflowed;
            }

            if ((uint)next >= (uint)flattened.Count)
            {
                return false;
            }

            last = next;
            var prop = flattened[next];
            var value = PropDecoder.Decode(ref reader, prop, _zeroBitInt64Width);
            if (value is null || reader.IsOverflowed)
            {
                return false;
            }

            updates.Add((prop, value));
        }
    }

    /// <summary>
    /// Source 2013 <c>CDeltaBitsReader</c> is a continuation bit plus <c>ReadUBitVar</c>.
    /// CS:GO's later encoding (used as a fallback) reads a per-entity "new way" flag, then
    /// <c>ReadFieldIndex</c> with a 0xFFF end marker.
    /// </summary>
    private int ReadFieldIndex(ref BitReader reader, int last, bool newWay)
    {
        if (_mode == PropIndexMode.Source2013)
        {
            if (reader.ReadOneBit() == 0)
            {
                return -1;
            }

            return last + 1 + (int)reader.ReadUBitVar();
        }

        if (_mode is not (PropIndexMode.CsgoNewWay or PropIndexMode.CsgoOldWay))
        {
            return -1;
        }

        if (newWay && reader.ReadOneBit() != 0)
        {
            return last + 1;
        }

        uint extra;
        if (newWay && reader.ReadOneBit() != 0)
        {
            extra = reader.ReadUBitLong(3);
        }
        else
        {
            extra = reader.ReadUBitLong(7);
            switch (extra & (32 | 64))
            {
                case 32:
                    extra = (extra & ~96u) | (reader.ReadUBitLong(2) << 5);
                    break;
                case 64:
                    extra = (extra & ~96u) | (reader.ReadUBitLong(4) << 5);
                    break;
                case 96:
                    extra = (extra & ~96u) | (reader.ReadUBitLong(7) << 5);
                    break;
            }
        }

        if (extra == 0xFFF)
        {
            return -1;
        }

        return last + 1 + (int)extra;
    }

    private static string SummarizeUpdates(List<(FlattenedProp Prop, PropValue Value)> updates)
    {
        static string Show(PropValue value) => value switch
        {
            PropValue.Int i => i.Value.ToString(),
            PropValue.Float f => f.Value.ToString("0.###"),
            PropValue.Vector v => $"{v.Value.X:0.##},{v.Value.Y:0.##},{v.Value.Z:0.##}",
            PropValue.String s => s.Value.Length > 24 ? s.Value[..24] + "…" : s.Value,
            PropValue.Array a => $"[{a.Values.Count}]",
            _ => "?",
        };

        return string.Join(",", updates.Select(u => $"{u.Prop.Index}:{u.Prop.Name}={Show(u.Value)}"));
    }

    private string? NameOf(int? entityIndex)
    {
        if (entityIndex is not { } index || !_entities.TryGetValue(index, out var live))
        {
            return null;
        }

        return live.DisplayName;
    }

    public string? NameOfEntity(int entityIndex) => NameOf(entityIndex);

    public FireTimeline Fires { get; } = new();

    /// <summary>
    /// The network string table <see cref="FireTimeline.ResolveClass"/> reads, as an identity:
    /// a new table is a new object, so an entity's fire check is redone only when it changes.
    /// </summary>
    public object? ClassNamesVersion { get; set; }

    private bool IsFire(LiveEntity entity)
    {
        var version = ClassNamesVersion;
        if (version is null)
        {
            return (Fires.ResolveClass(entity.RealClassIndex) ?? entity.DisplayName) == "ent_fire";
        }

        if (!entity.FireKnown
            || !ReferenceEquals(entity.FireVersion, version)
            || entity.FireClass != entity.RealClassIndex
            || !ReferenceEquals(entity.FireScript, entity.ScriptName))
        {
            entity.FireVersion = version;
            entity.FireClass = entity.RealClassIndex;
            entity.FireScript = entity.ScriptName;
            entity.FireIs = (Fires.ResolveClass(entity.RealClassIndex) ?? entity.DisplayName) == "ent_fire";
            entity.FireKnown = true;
        }

        return entity.FireIs;
    }

    private void EmitInteresting(
        int tick,
        LiveEntity entity,
        PropUpdates updates,
        Vec3? camera,
        List<EntityChange>? changes,
        bool spawned,
        ulong kinds)
    {
        if (changes is null)
        {
            return;
        }

        if (IsFire(entity))
            Fires.Observe(tick, entity.ToSnapshot());

        var originChanged = (kinds & KindMask.Origin) != 0;
        var anglesChanged = (kinds & KindMask.Rotation) != 0;
        var eyeChanged = (kinds & KindMask.Eye) != 0;
        var animChanged = (spawned && entity.Class.IsDynamicProp && entity.Sequence is not null)
            || (kinds & KindMask.Anim) != 0;
        var stateChanged = (spawned && entity.Class.IsPlayer) || (kinds & KindMask.State) != 0;
        var nameChanged = (kinds & KindMask.Name) != 0;
        var ownerChanged = (kinds & KindMask.Owner) != 0;
        var vehicleChanged = entity.Class.IsPlayer
            && (entity.LastEmittedVehicle != entity.Vehicle
                || entity.LastEmittedParent != entity.Parent);
        var weaponChanged = (kinds & KindMask.Weapon) != 0;
        var doorChanged = (kinds & KindMask.Door) != 0;

        if (DumpClass is { Length: > 0 } dumpClass
            && (string.Equals(entity.Class.Name, dumpClass, StringComparison.Ordinal)
                || string.Equals(entity.DisplayName, dumpClass, StringComparison.Ordinal)))
        {
            // Research aid: prints every property update of one entity class to stderr.
            foreach (var (dumpProp, dumpValue) in updates)
            {
                Console.Error.WriteLine($"PROP {tick} {entity.Index} {dumpProp.Table}.{dumpProp.Name} = {dumpValue}");
            }
        }

        // ent_planter_base: the plants are client-side models the planter's Lua places from
        // its network variables (int 1-5 growth, int 6-10 kind of plant, float 1-5 health).
        if (entity.DisplayName is { } planterName && planterName.StartsWith("ent_planter", StringComparison.Ordinal))
        {
            var invariant = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var (planterProp, planterValue) in updates)
            {
                var text = planterProp.Table switch
                {
                    "m_GMOD_int" when planterValue is PropValue.Int whole
                        => "i" + planterProp.Name + " " + whole.Value.ToString(invariant),
                    "m_GMOD_float" when planterValue is PropValue.Float real
                        => "f" + planterProp.Name + " " + real.Value.ToString("R", invariant),
                    _ => null,
                };
                if (text is not null)
                {
                    WeaponLog.Add(new WeaponLogEntry(tick, "dt", entity.Index, text, 0, entity.Serial));
                }
            }
        }

        if (entity.Class.IsPlayer && (kinds & KindMask.Bit(PropKind.TickBase)) != 0)
        {
            _tickBaseUpdates[entity.Index] = _tickBaseUpdates.GetValueOrDefault(entity.Index) + 1;
        }

        if (entity.Class.IsCWeapon)
        {
            // Class names can arrive after the entity itself; remember the latest per handle.
            if (!string.IsNullOrEmpty(entity.DisplayName))
            {
                HandleNames[(entity.Index, entity.Serial)] = entity.DisplayName!;
            }

            if (spawned)
            {
                // An entity entering view only sends what differs from the class baseline, so
                // the firearm states (passive, reloading, sights up) that equal it are absent:
                // they are down. Without this the pose from before it left view would stick.
                foreach (var resetKind in new[] { "passive", "reload", "aim" })
                {
                    WeaponLog.Add(new WeaponLogEntry(tick, resetKind, entity.Index, "0", 0, entity.Serial));
                }
            }

            foreach (var (weaponProp, weaponValue) in updates)
            {
                var weaponTag = weaponProp.WeaponTag;
                if (weaponTag == WeaponPropTag.None)
                {
                    continue;
                }

                if (weaponTag == WeaponPropTag.HoldType && weaponValue is PropValue.String hold)
                {
                    WeaponLog.Add(new WeaponLogEntry(tick, "hold", entity.Index, hold.Value, 0, entity.Serial));
                }
                else if (weaponTag == WeaponPropTag.MuzzleFlashParity && weaponValue is PropValue.Int parity)
                {
                    // The parity flips on every shot, so a change after the first value is a shot.
                    if (!spawned && _lastParity.TryGetValue(entity.Index, out var known)
                        && known != parity.Value)
                    {
                        WeaponLog.Add(new WeaponLogEntry(tick, "shot", entity.Index, null, 0, entity.Serial));
                    }

                    _lastParity[entity.Index] = parity.Value;
                }
                else if (weaponTag == WeaponPropTag.Owner && weaponValue is PropValue.Int ownerHandle)
                {
                    // Who carries the weapon: owner entity index, or -1 when on nobody.
                    var ownerIndex = ownerHandle.Value == 8388607 || ownerHandle.Value < 0
                        ? -1 : (int)(ownerHandle.Value & ((1 << 13) - 1));
                    WeaponLog.Add(new WeaponLogEntry(
                        tick, "owner", entity.Index,
                        ownerIndex.ToString(System.Globalization.CultureInfo.InvariantCulture), 0, entity.Serial));
                }
                else if (weaponTag == WeaponPropTag.Attachments && weaponValue is PropValue.String attachments)
                {
                    // The firearm base's AttachmentListString: comma separated attachment ids.
                    WeaponLog.Add(new WeaponLogEntry(tick, "attach", entity.Index, attachments.Value, 0, entity.Serial));
                }
                else if (weaponTag == WeaponPropTag.GrenadeState && weaponValue is PropValue.Int grenadeState)
                {
                    // Grenade-base slot 1 follows weapon_idle_base's StateIndex. Only
                    // grenade view models may interpret it as pin/spoon/throw state.
                    WeaponLog.Add(new WeaponLogEntry(tick, "grenade", entity.Index,
                        grenadeState.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), 0, entity.Serial));
                }
                else if (weaponTag is WeaponPropTag.Aim or WeaponPropTag.Passive or WeaponPropTag.Reload)
                {
                    // Lua NetworkVar slots of the Perpheads firearm base: float 4 IronSights
                    // (CurTime the sights went up, 0 when down), bool 0 Passive, bool 1
                    // Reloading. Other weapon bases use these slots for other things, so the
                    // viewer only reads them for firearms.
                    var kind = weaponTag switch
                    {
                        WeaponPropTag.Aim => "aim",
                        WeaponPropTag.Passive => "passive",
                        _ => "reload",
                    };
                    var text = weaponValue switch
                    {
                        PropValue.Float f => f.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        PropValue.Int i => i.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        _ => null,
                    };
                    if (kind is not null && text is not null)
                    {
                        WeaponLog.Add(new WeaponLogEntry(tick, kind, entity.Index, text, 0, entity.Serial));
                    }
                }
            }
        }

        if (entity.Class.IsViewModel)
        {
            if (!_viewModels.TryGetValue(entity.Index, out var vm))
            {
                vm = new ViewModelState();
                _viewModels[entity.Index] = vm;
            }

            var vmChanged = false;
            foreach (var (vmProp, vmValue) in updates)
            {
                if (vmProp.ViewModelTag == ViewModelPropTag.None)
                {
                    continue;
                }

                var number = vmValue switch
                {
                    PropValue.Int i => (long?)i.Value,
                    _ => null,
                };
                switch (vmProp.ViewModelTag)
                {
                    case ViewModelPropTag.ModelIndex when number is { } model: vm.Model = (int)model; vmChanged = true; break;
                    case ViewModelPropTag.Sequence when number is { } sequence: vm.Sequence = (int)sequence; vmChanged = true; break;
                    case ViewModelPropTag.ViewModelIndex when number is { } slot: vm.VmIndex = (int)slot; vmChanged = true; break;
                    case ViewModelPropTag.NewSequenceParity when number is { } parity: vm.NewSequenceParity = (int)parity; vmChanged = true; break;
                    case ViewModelPropTag.AnimationParity when number is { } parity: vm.AnimationParity = (int)parity; vmChanged = true; break;
                    case ViewModelPropTag.Weapon when number is { } weapon: vm.Weapon = (int)weapon; vmChanged = true; break;
                    case ViewModelPropTag.Owner when number is { } owner: vm.Owner = (int)owner; vmChanged = true; break;
                    case ViewModelPropTag.Effects when number is { } effects: vm.Effects = (int)effects; vmChanged = true; break;
                    case ViewModelPropTag.PlaybackRate when vmValue is PropValue.Float rate: vm.Rate = rate.Value; vmChanged = true; break;
                }
            }

            if (vmChanged)
            {
                var vmEntry = new ViewModelEntry(
                    tick, entity.Index, vm.VmIndex, vm.Owner, vm.Model, vm.Sequence, vm.Rate,
                    vm.NewSequenceParity, vm.AnimationParity, vm.Weapon, vm.Effects);
                // Properties are often re-sent unchanged; only real changes are logged.
                if (vm.Last is null || vm.Last with { Tick = tick } != vmEntry)
                {
                    ViewModelLog.Add(vmEntry);
                    vm.Last = vmEntry;
                }
            }
        }

        if (entity.Class.IsRagdoll)
        {
            // Ragdolls are simulated on the server and networked bone by bone, so the exact
            // pose of every knocked-out player or corpse is in the demo.
            if (!_ragdolls.TryGetValue(entity.Index, out var rag) || rag.Serial != entity.Serial)
            {
                rag = new RagdollState { Serial = entity.Serial };
                _ragdolls[entity.Index] = rag;
            }

            var ragChanged = false;
            foreach (var (ragProp, ragValue) in updates)
            {
                if (ragProp.RagdollBone is not { } boneIndex || ragValue is not PropValue.Vector vector
                    || boneIndex < 0 || boneIndex >= rag.Pos.Length)
                {
                    continue;
                }

                if (ragProp.RagdollPosition)
                {
                    rag.Pos[boneIndex] = vector.Value;
                }
                else
                {
                    rag.Ang[boneIndex] = vector.Value;
                }

                rag.Count = Math.Max(rag.Count, boneIndex + 1);
                ragChanged = true;
            }

            if (ragChanged && rag.Count > 0)
            {
                RagdollLog.Add(new RagdollEntry(
                    tick, entity.Index, entity.Serial, entity.ModelIndex ?? 0,
                    rag.Pos[..rag.Count], rag.Ang[..rag.Count]));
            }
        }

        if (entity.IsVehicle)
        {
            // cl_vehicle_lights reads the car's switches from its Lua data table's booleans:
            // 0 foot brake, 1 hand brake, 2 hazard lights, 3 indicating, 4 which side, 5 engine on.
            var switchesSent = 0;
            foreach (var (switchProp, switchValue) in updates)
            {
                if (switchValue is PropValue.Int flag && switchProp.Table == "m_GMOD_bool"
                    && switchProp.Name is { Length: 3 } slotName && slotName[0] == '0' && slotName[1] == '0'
                    && slotName[2] is >= '0' and <= '5')
                {
                    switchesSent |= 1 << (slotName[2] - '0');
                    WeaponLog.Add(new WeaponLogEntry(tick, "dt", entity.Index,
                        "b" + slotName + (flag.Value != 0 ? " 1" : " 0"), 0, entity.Serial));
                }
            }

            if (spawned)
            {
                for (var slot = 0; slot < 6; slot++)
                {
                    if ((switchesSent & (1 << slot)) == 0)
                    {
                        WeaponLog.Add(new WeaponLogEntry(tick, "dt", entity.Index, "b00" + slot + " 0", 0, entity.Serial));
                    }
                }
            }
        }

        if (entity.DisplayName is { } lampName && lampName.StartsWith("prop_lamp", StringComparison.Ordinal))
        {
            // A placed lamp's light takes the colour chosen for it (the first vector of its Lua
            // data table), or failing that the colour the entity is drawn with.
            var invariantLamp = System.Globalization.CultureInfo.InvariantCulture;
            foreach (var (lampProp, lampValue) in updates)
            {
                if (lampValue is PropValue.Vector chosen && lampProp.Table == "m_GMOD_Vector" && lampProp.Name == "000")
                {
                    WeaponLog.Add(new WeaponLogEntry(tick, "dt", entity.Index,
                        string.Create(invariantLamp, $"v000 {chosen.Value.X:R} {chosen.Value.Y:R} {chosen.Value.Z:R}"), 0, entity.Serial));
                }
                else if (lampValue is PropValue.Int drawn && lampProp.Name == "m_clrRender")
                {
                    WeaponLog.Add(new WeaponLogEntry(tick, "dt", entity.Index,
                        "c000 " + ((uint)drawn.Value).ToString(invariantLamp), 0, entity.Serial));
                }
            }
        }

        if (entity.IsVehicle)
        {
            // Source animates a car from its pose parameters (steering, spin and suspension
            // height of each wheel). Only values that differ from the baseline are sent when
            // the car enters view, so the missing ones are the baseline's zero.
            const int PoseCount = 24;
            if (!_lastPose.TryGetValue(entity.Index, out var lastPose))
            {
                lastPose = new float?[PoseCount];
                _lastPose[entity.Index] = lastPose;
            }

            var sent = new float?[PoseCount];
            foreach (var (poseProp, poseValue) in updates)
            {
                if (poseProp.PoseIndex is var poseIndex and >= 0 and < PoseCount && poseValue is PropValue.Float poseFloat)
                {
                    sent[poseIndex] = poseFloat.Value;
                }
            }

            var poseIndices = new List<int>();
            var poseValues = new List<float>();
            for (var i = 0; i < PoseCount; i++)
            {
                var value = sent[i] ?? (spawned ? 0f : null);
                if (value is not { } v)
                {
                    continue;
                }

                if (spawned || lastPose[i] is not { } previous || Math.Abs(previous - v) >= 0.002f)
                {
                    poseIndices.Add(i);
                    poseValues.Add(v);
                    lastPose[i] = v;
                }
            }

            if (poseIndices.Count > 0)
            {
                PoseLog.Add(new PoseEntry(tick, entity.Index, entity.Serial, [.. poseIndices], [.. poseValues]));
            }
        }

        if (entity.Class.IsPlayerResource)
        {
            // The scoreboard entity carries every player's team, indexed by player entity.
            foreach (var (resourceProp, resourceValue) in updates)
            {
                if (resourceProp.TeamSlot is not { } teamSlot
                    || resourceValue is not PropValue.Int teamValue)
                {
                    continue;
                }

                var teamNumber = checked((int)teamValue.Value);
                if (!_lastTeam.TryGetValue(teamSlot, out var previousTeam) || previousTeam != teamNumber)
                {
                    _lastTeam[teamSlot] = teamNumber;
                    TeamHistory.Add(new TeamEntry(tick, teamSlot, teamNumber));
                }
            }
        }

        if (originChanged && entity.Origin is { } origin)
        {
            if (entity.LastEmittedOrigin is null || !NearlyEqual(origin, entity.LastEmittedOrigin.Value))
            {
                entity.LastEmittedOrigin = origin;
                changes.Add(new EntityOriginChange(tick, entity.Index, origin));
                Stats.OriginUpdates++;
                MaybeMatchCamera(entity, origin, camera);
            }
        }

        if (anglesChanged && entity.Angles is { } angles
            && (entity.LastEmittedAngles is null || !NearlyEqual(angles, entity.LastEmittedAngles.Value)))
        {
            entity.LastEmittedAngles = angles;
            changes.Add(new EntityAnglesChange(tick, entity.Index, angles));
        }

        if (eyeChanged && entity.EyeAngles is { } eye
            && (entity.LastEmittedEye is null || !NearlyEqual(eye, entity.LastEmittedEye.Value)))
        {
            entity.LastEmittedEye = eye;
            changes.Add(new EntityEyeChange(tick, entity.Index, eye));
        }

        if (animChanged)
        {
            changes.Add(new EntityAnimChange(tick, entity.Index, entity.Sequence, entity.Cycle, entity.PlaybackRate));
        }

        if (stateChanged)
        {
            changes.Add(new EntityStateChange(
                tick,
                entity.Index,
                entity.Health,
                entity.LifeState,
                entity.Flags,
                entity.Team,
                entity.ModelIndex,
                entity.Skin,
                entity.Body));
        }

        if (entity.Class.IsPlayer && (weaponChanged || spawned)
            && (!_lastActiveWeapon.TryGetValue(entity.Index, out var lastActive)
                || lastActive.Index != entity.ActiveWeapon
                || lastActive.Serial != entity.ActiveWeaponSerial))
        {
            // Remembered per entity index, not per LiveEntity: a player leaving and re-entering
            // view gets a fresh LiveEntity, and "now holding nothing" must still be reported.
            _lastActiveWeapon[entity.Index] = (entity.ActiveWeapon, entity.ActiveWeaponSerial);
            entity.LastEmittedWeapon = entity.ActiveWeapon;
            entity.LastEmittedWeaponSerial = entity.ActiveWeaponSerial;
            WeaponLog.Add(new WeaponLogEntry(
                tick, "active", entity.Index, NameOf(entity.ActiveWeapon), entity.ActiveWeapon ?? -1,
                entity.ActiveWeaponSerial));
            changes.Add(new EntityWeaponChange(tick, entity.Index, entity.ActiveWeapon, NameOf(entity.ActiveWeapon)));
        }

        if (vehicleChanged)
        {
            changes.Add(new EntityVehicleChange(tick, entity.Index, entity.Vehicle, entity.Parent));
            entity.LastEmittedVehicle = entity.Vehicle;
            entity.LastEmittedParent = entity.Parent;
        }

        if (entity.TracksOwner && !spawned && (ownerChanged || nameChanged)
            && (entity.EffectiveOwner != entity.LastEmittedOwner || entity.DisplayName != entity.LastEmittedName))
        {
            entity.LastEmittedOwner = entity.EffectiveOwner;
            entity.LastEmittedName = entity.DisplayName;
            changes.Add(new EntityOwnerChange(tick, entity.Index, entity.EffectiveOwner, entity.DisplayName));
        }

        if ((kinds & KindMask.Glass) != 0 && entity.GlassWide is > 0 && entity.GlassHigh is > 0)
        {
            var broken = entity.GlassBroken ?? false;
            var panels = new[] { entity.GlassPanels0, entity.GlassPanels1, entity.GlassPanels2, entity.GlassPanels3 };
            if (spawned || entity.LastEmittedGlassBroken != broken || entity.LastEmittedGlassPanels is not { } last
                || !last.AsSpan().SequenceEqual(panels))
            {
                entity.LastEmittedGlassBroken = broken;
                entity.LastEmittedGlassPanels = panels;
                changes.Add(new EntityGlassChange(tick, entity.Index, broken, panels,
                    entity.GlassWide.Value, entity.GlassHigh.Value, entity.GlassPanelWidth ?? 0f,
                    entity.GlassPanelHeight ?? 0f, entity.GlassNormal, entity.GlassCorner));
            }
        }

        if (entity.Rope is { } rope
            && (spawned || (kinds & (KindMask.RopeBeam | KindMask.Origin | KindMask.Bit(PropKind.MoveParent))) != 0))
        {
            var ropeOrigin = WorldPoint(entity, new Vec3(0, 0, 0));
            if (spawned || entity.LastEmittedRope != rope || entity.LastEmittedRopeOrigin != ropeOrigin)
            {
                entity.LastEmittedRope = rope with { };
                entity.LastEmittedRopeOrigin = ropeOrigin;
                changes.Add(new EntityRopeChange(tick, entity.Index, rope with { }, ropeOrigin,
                    RopePoint(entity, rope.StartHandle, rope.StartOffset),
                    RopePoint(entity, rope.EndHandle, rope.EndOffset)));
            }
        }

        if (entity.Beam is { } beam && (spawned || (kinds & (KindMask.RopeBeam | KindMask.Owner)) != 0))
        {
            var owner = entity.OwnerEntity ?? entity.Parent ?? -1;
            if (spawned || entity.LastEmittedBeam != beam || entity.LastEmittedBeamOwner != owner)
            {
                entity.LastEmittedBeam = beam with { };
                entity.LastEmittedBeamOwner = owner;
                Vec3? targetPos = null;
                if (EntityIdentity.DecodeHandle(beam.TargetHandle) is { } target)
                {
                    targetPos = target == 0 ? beam.HoldPos
                        : _entities.TryGetValue(target, out var held) ? WorldPoint(held, beam.HoldPos) : null;
                }

                Vec3? color = owner >= 0 && _entities.TryGetValue(owner, out var holder) ? holder.WeaponColor : null;
                changes.Add(new EntityBeamChange(tick, entity.Index, owner, beam with { }, targetPos, color));
            }
        }

        if (entity.Class.IsDynamicProp && (spawned || doorChanged))
        {
            var hidden = ((entity.Effects ?? 0) & 32) != 0;
            if (spawned || entity.LastEmittedVisibility != hidden)
            {
                entity.LastEmittedVisibility = hidden;
                changes.Add(new EntityVisibilityChange(tick,entity.Index,hidden));
            }
        }

        if (entity.IsDoor
            && (entity.DoorState is not null || entity.Origin is not null)
            && (doorChanged || originChanged || spawned))
        {
            var doorOrigin = entity.Origin;
            // EF_NODRAW (32): a door blown off its frame stays networked but is not drawn.
            var hidden = ((entity.Effects ?? 0) & 32) != 0;
            if (entity.LastEmittedDoorState != entity.DoorState
                || entity.LastEmittedDoorHidden != hidden
                || entity.LastEmittedDoorOrigin is null
                || (doorOrigin is { } next && !NearlyEqual(next, entity.LastEmittedDoorOrigin.Value)))
            {
                entity.LastEmittedDoorState = entity.DoorState;
                entity.LastEmittedDoorHidden = hidden;
                entity.LastEmittedDoorOrigin = doorOrigin;
                changes.Add(new EntityDoorChange(tick, entity.Index, doorOrigin, entity.DoorState, hidden));
            }
        }
    }

    private void MaybeMatchCamera(LiveEntity entity, Vec3 origin, Vec3? camera)
    {
        if (camera is null || !entity.Class.IsPlayer)
        {
            return;
        }

        var viewZ = entity.ViewOffset?.Z ?? 64f;
        var dx = origin.X - camera.Value.X;
        var dy = origin.Y - camera.Value.Y;
        var dz = origin.Z + viewZ - camera.Value.Z;
        if ((dx * dx) + (dy * dy) + (dz * dz) < 90f * 90f)
        {
            Stats.CameraMatches++;
            Stats.OriginsTrusted = true;
            RecorderEntity = entity.Index;
        }
    }

    /// <summary>
    /// Where a point given in an entity's own space is in the world, following its parents;
    /// null when the entity or a parent has no known origin.
    /// </summary>
    private Vec3? WorldPoint(LiveEntity entity, Vec3 local)
    {
        var point = local;
        var current = entity;
        for (var depth = 0; depth < 8; depth++)
        {
            if (current.Origin is not { } origin)
            {
                return null;
            }

            point = Rotate(current.Angles ?? default, point);
            point = new Vec3(point.X + origin.X, point.Y + origin.Y, point.Z + origin.Z);
            var parent = current.Parent ?? 0;
            if (parent <= 0)
            {
                return point;
            }

            if (!_entities.TryGetValue(parent, out var next))
            {
                return null;
            }

            current = next;
        }

        return null;
    }

    /// <summary>A rope's end: the world for entity 0 (the offset is then a world point), else the entity's point.</summary>
    private Vec3? RopePoint(LiveEntity rope, long handle, Vec3 offset)
    {
        if (EntityIdentity.DecodeHandle(handle) is not { } index)
        {
            return null;
        }

        if (index == 0)
        {
            return offset;
        }

        return index == rope.Index ? WorldPoint(rope, offset)
            : _entities.TryGetValue(index, out var end) ? WorldPoint(end, offset) : null;
    }

    /// <summary>Turns a vector by Source angles (pitch, yaw, roll in degrees), as AngleMatrix does.</summary>
    internal static Vec3 Rotate(Vec3 angles, Vec3 v)
    {
        if (angles.X == 0 && angles.Y == 0 && angles.Z == 0)
        {
            return v;
        }

        const double ToRadians = Math.PI / 180.0;
        double sp = Math.Sin(angles.X * ToRadians), cp = Math.Cos(angles.X * ToRadians);
        double sy = Math.Sin(angles.Y * ToRadians), cy = Math.Cos(angles.Y * ToRadians);
        double sr = Math.Sin(angles.Z * ToRadians), cr = Math.Cos(angles.Z * ToRadians);
        // Columns: forward, left, up.
        double fx = cp * cy, fy = cp * sy, fz = -sp;
        double lx = sr * sp * cy - cr * sy, ly = sr * sp * sy + cr * cy, lz = sr * cp;
        double ux = cr * sp * cy + sr * sy, uy = cr * sp * sy - sr * cy, uz = cr * cp;
        return new Vec3(
            (float)(fx * v.X + lx * v.Y + ux * v.Z),
            (float)(fy * v.X + ly * v.Y + uy * v.Z),
            (float)(fz * v.X + lz * v.Y + uz * v.Z));
    }

    private static bool NearlyEqual(Vec3 a, Vec3 b) =>
        Math.Abs(a.X - b.X) < 0.01f
        && Math.Abs(a.Y - b.Y) < 0.01f
        && Math.Abs(a.Z - b.Z) < 0.01f;

    internal sealed class LiveEntity(int index, int classId, int serial, ServerClass serverClass)
    {
        public int Index { get; } = index;

        public int ClassId { get; } = classId;

        public int Serial { get; } = serial;

        public ServerClass Class { get; } = serverClass;

        public Vec3? Origin { get; private set; }

        public Vec3? Angles { get; private set; }

        public Vec3? EyeAngles { get; private set; }

        public Vec3? ViewOffset { get; private set; }

        public int? Sequence { get; private set; }

        public float? Cycle { get; private set; }

        public float? PlaybackRate { get; private set; }

        public int? Health { get; private set; }

        public int? LifeState { get; private set; }

        public void SetLifeState(int lifeState) => LifeState = lifeState;

        public int? Flags { get; private set; }

        public void SetFlags(int flags) => Flags = flags;

        public int? Team { get; private set; }

        public int? ModelIndex { get; private set; }

        public int? Skin { get; private set; }

        public int? Body { get; private set; }

        public int? UserId { get; private set; }

        public string? ScriptName { get; private set; }

        public int? OwnerEntity { get; private set; }

        public int? HandleOwner { get; private set; }

        public int? ActiveWeapon { get; private set; }

        /// <summary>The raw networked weapon handle (index and serial), invalid when none.</summary>
        public long ActiveWeaponRaw { get; private set; } = 0x7FFFFF;

        /// <summary>Adopts the class baseline's weapon handle when it was not sent.</summary>
        public void SetActiveWeaponRaw(long raw)
        {
            ActiveWeaponRaw = raw;
            ActiveWeapon = EntityIdentity.DecodeHandle(raw);
            ActiveWeaponSerial = EntityIdentity.DecodeSerial(raw);
        }

        public int ActiveWeaponSerial { get; private set; } = -1;

        public int LastEmittedWeaponSerial { get; set; } = -1;

        public int? Vehicle { get; private set; }

        public int? LastEmittedVehicle { get; set; }

        public int? Driver { get; private set; }

        public int? DoorState { get; private set; }

        public int? Parent { get; private set; }

        public int? LastEmittedParent { get; set; }

        public int? CreationId { get; private set; }

        public int? MapCreatedId { get; private set; }

        public float? CreationTime { get; private set; }

        public float? ModelScale { get; private set; }

        public int? RealClassIndex { get; private set; }

        public string? GmodString0 { get; private set; }

        public string? GmodString1 { get; private set; }

        public string? GmodString2 { get; private set; }

        public string? GmodString3 { get; private set; }

        public Vec3? LastEmittedOrigin { get; set; }

        public Vec3? LastEmittedAngles { get; set; }

        public Vec3? LastEmittedEye { get; set; }

        public int? LastEmittedOwner { get; set; }

        public string? LastEmittedName { get; set; }

        public int? LastEmittedWeapon { get; set; }

        public int? LastEmittedDoorState { get; set; }
        public bool LastEmittedDoorHidden { get; set; }
        public bool? LastEmittedVisibility { get; set; }
        public bool? LastEmittedGlassBroken { get; set; }
        public ulong[]? LastEmittedGlassPanels { get; set; }
        public bool? GlassBroken { get; private set; }
        public int? GlassWide { get; private set; }
        public int? GlassHigh { get; private set; }
        public float? GlassPanelWidth { get; private set; }
        public float? GlassPanelHeight { get; private set; }
        public Vec3? GlassNormal { get; private set; }
        public Vec3? GlassCorner { get; private set; }
        // m_RawPanelBitVec: bit i of these four is whether panel i still stands.
        public ulong GlassPanels0 { get; private set; }
        public ulong GlassPanels1 { get; private set; }
        public ulong GlassPanels2 { get; private set; }
        public ulong GlassPanels3 { get; private set; }

        private void SetGlassPanel(int panel, bool standing)
        {
            if (panel is < 0 or >= 256) return;
            var bit = 1UL << (panel & 63);
            switch (panel >> 6)
            {
                case 0: GlassPanels0 = standing ? GlassPanels0 | bit : GlassPanels0 & ~bit; break;
                case 1: GlassPanels1 = standing ? GlassPanels1 | bit : GlassPanels1 & ~bit; break;
                case 2: GlassPanels2 = standing ? GlassPanels2 | bit : GlassPanels2 & ~bit; break;
                default: GlassPanels3 = standing ? GlassPanels3 | bit : GlassPanels3 & ~bit; break;
            }
        }

        public RopeState? Rope { get; private set; }
        public BeamState? Beam { get; private set; }
        public Vec3? WeaponColor { get; private set; }
        public RopeState? LastEmittedRope { get; set; }
        public Vec3? LastEmittedRopeOrigin { get; set; }
        public BeamState? LastEmittedBeam { get; set; }
        public int LastEmittedBeamOwner { get; set; } = -2;

        private void ApplyRope(FlattenedProp prop, PropValue value)
        {
            var rope = Rope ??= new RopeState();
            switch (prop.Name)
            {
                case "m_hStartPoint": rope.StartHandle = AsLong(value); break;
                case "m_hEndPoint": rope.EndHandle = AsLong(value); break;
                case "m_iStartAttachment": rope.StartAttachment = AsInt(value) ?? 0; break;
                case "m_iEndAttachment": rope.EndAttachment = AsInt(value) ?? 0; break;
                case "m_iStartBone": rope.StartBone = AsInt(value) ?? 0; break;
                case "m_iEndBone": rope.EndBone = AsInt(value) ?? 0; break;
                case "m_vecStartOffset": rope.StartOffset = AsVec3(value) ?? rope.StartOffset; break;
                case "m_vecEndOffset": rope.EndOffset = AsVec3(value) ?? rope.EndOffset; break;
                case "m_clrRender": rope.Color = AsInt(value) ?? -1; break;
                case "m_Slack": rope.Slack = AsInt(value) ?? 0; break;
                case "m_RopeLength": rope.Length = AsInt(value) ?? 0; break;
                case "m_fLockedPoints": rope.LockedPoints = AsInt(value) ?? 0; break;
                case "m_RopeFlags": rope.Flags = AsInt(value) ?? 0; break;
                case "m_nSegments": rope.Segments = AsInt(value) ?? 0; break;
                case "m_bConstrainBetweenEndpoints": rope.Constrain = AsInt(value) is { } on && on != 0; break;
                case "m_iRopeMaterialModelIndex": rope.MaterialIndex = AsInt(value) ?? 0; break;
                case "m_Subdiv": rope.Subdiv = AsInt(value) ?? 0; break;
                case "m_TextureScale": rope.TextureScale = AsFloat(value) ?? rope.TextureScale; break;
                case "m_Width": rope.Width = AsFloat(value) ?? rope.Width; break;
                case "m_flScrollSpeed": rope.ScrollSpeed = AsFloat(value) ?? 0f; break;
            }
        }

        private void ApplyBeam(FlattenedProp prop, PropValue value)
        {
            var beam = Beam ??= new BeamState();
            switch (prop.Name)
            {
                case "m_hTargetEnt": beam.TargetHandle = AsLong(value); break;
                case "m_HoldPos": beam.HoldPos = AsVec3(value) ?? beam.HoldPos; break;
                case "m_bIsOn": beam.On = AsInt(value) is { } on && on != 0; break;
                case "m_iPhysBone": beam.PhysBone = AsInt(value) ?? 0; break;
            }
        }

        private void CopyRopeBeamFrom(LiveEntity other)
        {
            Rope = other.Rope is null ? null : other.Rope with { };
            Beam = other.Beam is null ? null : other.Beam with { };
            WeaponColor = other.WeaponColor;
        }

        private void CopyGlassFrom(LiveEntity other)
        {
            GlassBroken = other.GlassBroken;
            GlassWide = other.GlassWide;
            GlassHigh = other.GlassHigh;
            GlassPanelWidth = other.GlassPanelWidth;
            GlassPanelHeight = other.GlassPanelHeight;
            GlassNormal = other.GlassNormal;
            GlassCorner = other.GlassCorner;
            GlassPanels0 = other.GlassPanels0;
            GlassPanels1 = other.GlassPanels1;
            GlassPanels2 = other.GlassPanels2;
            GlassPanels3 = other.GlassPanels3;
        }
        public int? Effects { get; private set; }

        public Vec3? LastEmittedDoorOrigin { get; set; }

        public bool IsWeapon => Class.IsWeapon;

        public bool IsDoor => Class.IsDoor;

        public bool IsVehicle => Class.IsVehicle;

        public bool TracksOwner => Class.TracksOwner;

        public int? EffectiveOwner => HandleOwner ?? OwnerEntity ?? (IsVehicle ? Driver : null);

        public string? DisplayName =>
            !string.IsNullOrEmpty(ScriptName) ? ScriptName : Class.StockName;

        public void MarkSpawnLinks()
        {
            LastEmittedOwner = EffectiveOwner;
            LastEmittedName = DisplayName;
        }

        // Fire check cache (see IsFire).
        public bool FireKnown;
        public bool FireIs;
        public object? FireVersion;
        public int? FireClass;
        public string? FireScript;

        /// <summary>For a baseline template: the kinds of property the baseline holds.</summary>
        public ulong TemplateKinds;

        /// <summary>For a baseline template: the baseline's properties of the class's contended kinds.</summary>
        public List<(FlattenedProp Prop, PropValue Value)> ContendedBaseline = [];

        /// <summary>Copies the fields the given kinds of property write (see <see cref="Apply(PropUpdates)"/>).</summary>
        public void CopyFields(LiveEntity other, ulong kinds)
        {
            static bool Any(ulong kinds, PropKind a, PropKind b = PropKind.Other, PropKind c = PropKind.Other, PropKind d = PropKind.Other) =>
                (kinds & ((1UL << (int)a) | (1UL << (int)b) | (1UL << (int)c) | (1UL << (int)d)) & ~1UL) != 0;

            if (Any(kinds, PropKind.Origin, PropKind.OriginX, PropKind.OriginY, PropKind.OriginZ)) Origin = other.Origin;
            if (Any(kinds, PropKind.Rotation, PropKind.RotationX, PropKind.RotationY, PropKind.RotationZ)) Angles = other.Angles;
            if (Any(kinds, PropKind.EyeAngles, PropKind.EyeAnglesX, PropKind.EyeAnglesY, PropKind.EyeAnglesZ)) EyeAngles = other.EyeAngles;
            if (Any(kinds, PropKind.ViewOffset, PropKind.ViewOffsetX, PropKind.ViewOffsetY, PropKind.ViewOffsetZ)) ViewOffset = other.ViewOffset;
            if (Any(kinds, PropKind.Sequence)) Sequence = other.Sequence;
            if (Any(kinds, PropKind.Cycle)) Cycle = other.Cycle;
            if (Any(kinds, PropKind.PlaybackRate)) PlaybackRate = other.PlaybackRate;
            if (Any(kinds, PropKind.Health)) Health = other.Health;
            if (Any(kinds, PropKind.LifeState)) LifeState = other.LifeState;
            if (Any(kinds, PropKind.Flags)) Flags = other.Flags;
            if (Any(kinds, PropKind.TeamNum)) Team = other.Team;
            if (Any(kinds, PropKind.ModelIndex)) ModelIndex = other.ModelIndex;
            if (Any(kinds, PropKind.Skin)) Skin = other.Skin;
            if (Any(kinds, PropKind.Body)) Body = other.Body;
            if (Any(kinds, PropKind.UserId)) UserId = other.UserId;
            if (Any(kinds, PropKind.ScriptName)) ScriptName = other.ScriptName;
            if (Any(kinds, PropKind.OwnerEntity)) OwnerEntity = other.OwnerEntity;
            if (Any(kinds, PropKind.Owner)) HandleOwner = other.HandleOwner;
            if (Any(kinds, PropKind.ActiveWeapon))
            {
                ActiveWeaponRaw = other.ActiveWeaponRaw;
                ActiveWeapon = other.ActiveWeapon;
                ActiveWeaponSerial = other.ActiveWeaponSerial;
            }

            if (Any(kinds, PropKind.Vehicle)) Vehicle = other.Vehicle;
            if (Any(kinds, PropKind.Player)) Driver = other.Driver;
            if (Any(kinds, PropKind.DoorState)) DoorState = other.DoorState;
            if (Any(kinds, PropKind.Effects)) Effects = other.Effects;
            if (Any(kinds, PropKind.MoveParent)) Parent = other.Parent;
            if (Any(kinds, PropKind.CreationId)) CreationId = other.CreationId;
            if (Any(kinds, PropKind.MapCreatedId)) MapCreatedId = other.MapCreatedId;
            if (Any(kinds, PropKind.CreationTime)) CreationTime = other.CreationTime;
            if (Any(kinds, PropKind.ModelScale)) ModelScale = other.ModelScale;
            if (Any(kinds, PropKind.RealClassName)) RealClassIndex = other.RealClassIndex;
            if (Any(kinds, PropKind.GmodString0)) GmodString0 = other.GmodString0;
            if (Any(kinds, PropKind.GmodString1)) GmodString1 = other.GmodString1;
            if (Any(kinds, PropKind.GmodString2)) GmodString2 = other.GmodString2;
            if (Any(kinds, PropKind.GmodString3)) GmodString3 = other.GmodString3;
            if ((kinds & KindMask.Glass) != 0) CopyGlassFrom(other);
            if ((kinds & KindMask.RopeBeam) != 0) CopyRopeBeamFrom(other);
        }

        public ulong Apply(List<(FlattenedProp Prop, PropValue Value)> updates) => Apply(new PropUpdates(null, updates));

        /// <summary>Applies the updates; returns the kinds of property among them, one bit each.</summary>
        public ulong Apply(PropUpdates updates)
        {
            var kinds = 0UL;
            foreach (var (prop, value) in updates)
            {
                kinds |= 1UL << (int)prop.Kind;
                switch (prop.Kind)
                {
                    case PropKind.Origin:
                        Origin = AsVec3(value) ?? Origin;
                        break;
                    case PropKind.OriginX:
                        Origin = SetX(Origin, AsFloat(value));
                        break;
                    case PropKind.OriginY:
                        Origin = SetY(Origin, AsFloat(value));
                        break;
                    case PropKind.OriginZ:
                        Origin = SetZ(Origin, AsFloat(value));
                        break;
                    case PropKind.Rotation:
                        Angles = AsVec3(value) ?? Angles;
                        break;
                    case PropKind.RotationX:
                        Angles = SetX(Angles, AsFloat(value));
                        break;
                    case PropKind.RotationY:
                        Angles = SetY(Angles, AsFloat(value));
                        break;
                    case PropKind.RotationZ:
                        Angles = SetZ(Angles, AsFloat(value));
                        break;
                    case PropKind.EyeAngles:
                        EyeAngles = AsVec3(value) ?? EyeAngles;
                        break;
                    case PropKind.EyeAnglesX:
                        EyeAngles = SetX(EyeAngles, AsFloat(value));
                        break;
                    case PropKind.EyeAnglesY:
                        EyeAngles = SetY(EyeAngles, AsFloat(value));
                        break;
                    case PropKind.EyeAnglesZ:
                        EyeAngles = SetZ(EyeAngles, AsFloat(value));
                        break;
                    case PropKind.ViewOffset:
                        ViewOffset = AsVec3(value) ?? ViewOffset;
                        break;
                    case PropKind.ViewOffsetX:
                        ViewOffset = SetX(ViewOffset, AsFloat(value));
                        break;
                    case PropKind.ViewOffsetY:
                        ViewOffset = SetY(ViewOffset, AsFloat(value));
                        break;
                    case PropKind.ViewOffsetZ:
                        ViewOffset = SetZ(ViewOffset, AsFloat(value));
                        break;
                    case PropKind.Sequence:
                        Sequence = AsInt(value);
                        break;
                    case PropKind.Cycle:
                        Cycle = AsFloat(value);
                        break;
                    case PropKind.PlaybackRate:
                        PlaybackRate = AsFloat(value);
                        break;
                    case PropKind.Health:
                        Health = AsInt(value);
                        break;
                    case PropKind.LifeState:
                        LifeState = AsInt(value);
                        break;
                    case PropKind.Flags:
                        Flags = AsInt(value);
                        break;
                    case PropKind.TeamNum:
                        Team = AsInt(value);
                        break;
                    case PropKind.ModelIndex:
                        ModelIndex = AsInt(value);
                        break;
                    case PropKind.Skin:
                        Skin = AsInt(value);
                        break;
                    case PropKind.Body:
                        Body = AsInt(value);
                        break;
                    case PropKind.UserId:
                        UserId = AsInt(value);
                        break;
                    case PropKind.ScriptName:
                        ScriptName = AsString(value);
                        break;
                    case PropKind.OwnerEntity:
                        OwnerEntity = EntityIdentity.DecodeHandle(AsLong(value));
                        break;
                    case PropKind.Owner:
                        HandleOwner = EntityIdentity.DecodeHandle(AsLong(value));
                        break;
                    case PropKind.ActiveWeapon:
                        ActiveWeaponRaw = AsLong(value);
                        ActiveWeapon = EntityIdentity.DecodeHandle(ActiveWeaponRaw);
                        ActiveWeaponSerial = EntityIdentity.DecodeSerial(ActiveWeaponRaw);
                        break;
                    case PropKind.Vehicle:
                        Vehicle = EntityIdentity.DecodeHandle(AsLong(value));
                        break;
                    case PropKind.Player:
                        Driver = EntityIdentity.DecodeHandle(AsLong(value));
                        break;
                    case PropKind.DoorState:
                        DoorState = AsInt(value);
                        break;
                    case PropKind.Effects:
                        Effects = AsInt(value);
                        break;
                    case PropKind.MoveParent:
                        Parent = EntityIdentity.DecodeHandle(AsLong(value));
                        break;
                    case PropKind.CreationId:
                        CreationId = AsInt(value);
                        break;
                    case PropKind.MapCreatedId:
                        MapCreatedId = AsInt(value);
                        break;
                    case PropKind.CreationTime:
                        CreationTime = AsFloat(value);
                        break;
                    case PropKind.ModelScale:
                        ModelScale = AsFloat(value);
                        break;
                    case PropKind.RealClassName:
                        RealClassIndex = AsInt(value);
                        break;
                    case PropKind.GmodString0:
                        GmodString0 = AsString(value);
                        break;
                    case PropKind.GmodString1:
                        GmodString1 = AsString(value);
                        break;
                    case PropKind.GmodString2:
                        GmodString2 = AsString(value);
                        break;
                    case PropKind.GmodString3:
                        GmodString3 = AsString(value);
                        break;
                    case PropKind.GlassBroken:
                        GlassBroken = AsInt(value) is { } broken ? broken != 0 : GlassBroken;
                        break;
                    case PropKind.GlassPanel:
                        if (AsInt(value) is { } standing) SetGlassPanel(prop.GlassPanel, standing != 0);
                        break;
                    case PropKind.GlassWide:
                        GlassWide = AsInt(value);
                        break;
                    case PropKind.GlassHigh:
                        GlassHigh = AsInt(value);
                        break;
                    case PropKind.GlassPanelWidth:
                        GlassPanelWidth = AsFloat(value);
                        break;
                    case PropKind.GlassPanelHeight:
                        GlassPanelHeight = AsFloat(value);
                        break;
                    case PropKind.GlassNormal:
                        GlassNormal = AsVec3(value) ?? GlassNormal;
                        break;
                    case PropKind.GlassCorner:
                        GlassCorner = AsVec3(value) ?? GlassCorner;
                        break;
                    case PropKind.Rope:
                        ApplyRope(prop, value);
                        break;
                    case PropKind.Beam:
                        ApplyBeam(prop, value);
                        break;
                    case PropKind.WeaponColor:
                        WeaponColor = AsVec3(value) ?? WeaponColor;
                        break;
                }
            }

            return kinds;
        }

        /// <summary>Copies every field <see cref="Apply"/> writes (and the player defaults).</summary>
        public void CopyNetworkedFrom(LiveEntity other)
        {
            Origin = other.Origin;
            Angles = other.Angles;
            EyeAngles = other.EyeAngles;
            ViewOffset = other.ViewOffset;
            Sequence = other.Sequence;
            Cycle = other.Cycle;
            PlaybackRate = other.PlaybackRate;
            Health = other.Health;
            LifeState = other.LifeState;
            Flags = other.Flags;
            Team = other.Team;
            ModelIndex = other.ModelIndex;
            Skin = other.Skin;
            Body = other.Body;
            UserId = other.UserId;
            ScriptName = other.ScriptName;
            OwnerEntity = other.OwnerEntity;
            HandleOwner = other.HandleOwner;
            ActiveWeaponRaw = other.ActiveWeaponRaw;
            ActiveWeapon = other.ActiveWeapon;
            ActiveWeaponSerial = other.ActiveWeaponSerial;
            Vehicle = other.Vehicle;
            Driver = other.Driver;
            DoorState = other.DoorState;
            Effects = other.Effects;
            Parent = other.Parent;
            CreationId = other.CreationId;
            MapCreatedId = other.MapCreatedId;
            CreationTime = other.CreationTime;
            ModelScale = other.ModelScale;
            RealClassIndex = other.RealClassIndex;
            GmodString0 = other.GmodString0;
            GmodString1 = other.GmodString1;
            GmodString2 = other.GmodString2;
            GmodString3 = other.GmodString3;
            CopyGlassFrom(other);
            CopyRopeBeamFrom(other);
        }

        public EntitySnapshot ToSnapshot() => new(
            Index, ClassId, Serial, Class.Name, Class.IsPlayer,
            Origin, Angles, EyeAngles, ViewOffset,
            Sequence, Cycle, PlaybackRate,
            Health, LifeState, Flags, Team, ModelIndex, Skin, Body, UserId,
            DisplayName, EffectiveOwner, ActiveWeapon, Vehicle, Driver, DoorState,
            Parent, CreationId, MapCreatedId, CreationTime, ModelScale, RealClassIndex,
            GmodString0, GmodString1, GmodString2, GmodString3);

        private static Vec3? AsVec3(PropValue value) => value is PropValue.Vector vector ? vector.Value : null;

        private static float? AsFloat(PropValue value) => value switch
        {
            PropValue.Float f => f.Value,
            PropValue.Int i => i.Value,
            _ => null,
        };

        private static int? AsInt(PropValue value) => value switch
        {
            PropValue.Int i => (int)i.Value,
            PropValue.Float f => (int)f.Value,
            _ => null,
        };

        private static long AsLong(PropValue value) => value switch
        {
            PropValue.Int i => i.Value,
            PropValue.Float f => (long)f.Value,
            _ => 0,
        };

        private static string? AsString(PropValue value) =>
            value is PropValue.String s && s.Value.Length > 0 ? s.Value : null;

        private static Vec3 SetX(Vec3? current, float? value) =>
            new(value ?? current?.X ?? 0f, current?.Y ?? 0f, current?.Z ?? 0f);

        private static Vec3 SetY(Vec3? current, float? value) =>
            new(current?.X ?? 0f, value ?? current?.Y ?? 0f, current?.Z ?? 0f);

        private static Vec3 SetZ(Vec3? current, float? value) =>
            new(current?.X ?? 0f, current?.Y ?? 0f, value ?? current?.Z ?? 0f);
    }
}
