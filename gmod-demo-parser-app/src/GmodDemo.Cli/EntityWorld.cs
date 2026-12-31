namespace GmodDemo.Parser;

/// <summary>
/// Reconstructs entity state from <c>svc_PacketEntities</c> using the send tables in
/// <c>dem_datatables</c>. Enter-PVS applies the selected entity baseline, falling back
/// to the class's instance baseline, before applying explicit property deltas.
/// </summary>
public sealed partial class EntityWorld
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
}
