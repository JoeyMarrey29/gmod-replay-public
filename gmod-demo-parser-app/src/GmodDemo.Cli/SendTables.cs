namespace GmodDemo.Parser;

/// <summary>
/// Send-property types as written by Source SDK 2013 <c>SendTable_WriteInfos</c>.
/// Type 7 is <c>DPT_Int64</c> with <c>SUPPORTS_INT64</c>, otherwise GMod's custom table.
/// </summary>
public enum SendPropType
{
    Int = 0,
    Float = 1,
    Vector = 2,
    VectorXY = 3,
    String = 4,
    Array = 5,
    DataTable = 6,
    Int64 = 7,
    GmodTable = 8,
}

/// <summary>Networked <c>SPROP_*</c> bits from SDK 2013 <c>dt_common.h</c>.</summary>
[Flags]
public enum SendPropFlags
{
    Unsigned = 1 << 0,
    Coord = 1 << 1,
    NoScale = 1 << 2,
    RoundDown = 1 << 3,
    RoundUp = 1 << 4,
    Normal = 1 << 5,
    Exclude = 1 << 6,
    Xyze = 1 << 7,
    InsideArray = 1 << 8,
    ProxyAlwaysYes = 1 << 9,
    ChangesOften = 1 << 10,
    IsAVectorElem = 1 << 11,
    Collapsible = 1 << 12,
    CoordMp = 1 << 13,
    CoordMpLowPrecision = 1 << 14,
    CoordMpIntegral = 1 << 15,
}

public sealed record SendPropDef(
    SendPropType Type,
    string Name,
    SendPropFlags Flags,
    string? ExcludeTable,
    string? DataTableName,
    int NumElements,
    float LowValue,
    float HighValue,
    int Bits);

public sealed class SendTableDef
{
    public required string Name { get; init; }

    public required bool NeedsDecoder { get; init; }

    public List<SendPropDef> Props { get; } = [];
}

public sealed record ServerClassDef(int ClassId, string Name, string DataTableName);

public sealed record FlattenedProp(int Index, string Table, string Name, SendPropDef Prop, SendPropDef? ArrayElement)
{
    /// <summary>Which of the properties the entity world follows this is, if any.</summary>
    public PropKind Kind { get; } = PropKinds.Of(Table, Name);

    /// <summary>The panel an <c>m_RawPanelBitVec</c> element is for, or -1.</summary>
    public int GlassPanel { get; } = Table == "m_RawPanelBitVec" && int.TryParse(Name, out var panel) ? panel : -1;

    /// <summary>What a weapon's update of this property is logged as, if anything.</summary>
    public WeaponPropTag WeaponTag { get; } = PropKinds.WeaponTagOf(Table, Name);

    /// <summary>Which view model field this property is, if any.</summary>
    public ViewModelPropTag ViewModelTag { get; } = PropKinds.ViewModelTagOf(Name);

    /// <summary>The bone of an <c>m_ragPos</c> or <c>m_ragAngles</c> element; null for anything else.</summary>
    public int? RagdollBone { get; } = PropKinds.RagdollBoneOf(Name);

    /// <summary>Whether a ragdoll bone property is a position (otherwise an angle).</summary>
    public bool RagdollPosition { get; } = Name.StartsWith("m_ragPos", StringComparison.Ordinal);

    /// <summary>The pose parameter an <c>m_flPoseParameter</c> element sets, or -1.</summary>
    public int PoseIndex { get; } = Table == "m_flPoseParameter" && int.TryParse(Name, out var pose) ? pose : -1;

    /// <summary>The player slot an <c>m_iTeam</c> element of the scoreboard entity is for.</summary>
    public int? TeamSlot { get; } = Table == "m_iTeam" && int.TryParse(Name, out var slot) ? slot : null;
}

/// <summary>Weapon properties that are logged, matched by table and name in this order.</summary>
public enum WeaponPropTag : byte
{
    None, HoldType, MuzzleFlashParity, Owner, Attachments, GrenadeState, Aim, Passive, Reload, State,
}

public enum ViewModelPropTag : byte
{
    None, ModelIndex, Sequence, ViewModelIndex, NewSequenceParity, AnimationParity, Weapon, Owner, Effects, PlaybackRate,
}

/// <summary>
/// The properties the entity world reads by name. Resolved once per flattened prop, so that
/// every entity update switches on a byte instead of hashing the name.
/// </summary>
public enum PropKind : byte
{
    Other,
    Origin, OriginX, OriginY, OriginZ,
    Rotation, RotationX, RotationY, RotationZ,
    EyeAngles, EyeAnglesX, EyeAnglesY, EyeAnglesZ,
    ViewOffset, ViewOffsetX, ViewOffsetY, ViewOffsetZ,
    Sequence, Cycle, PlaybackRate, Health, LifeState, Flags, TeamNum, ModelIndex, Skin, Body, UserId,
    ScriptName, OwnerEntity, Owner, ActiveWeapon, Vehicle, Player, DoorState, Effects, MoveParent,
    CreationId, MapCreatedId, CreationTime, ModelScale, RealClassName,
    GmodString0, GmodString1, GmodString2, GmodString3, TickBase,
    // func_breakable_surf (DT_BreakableSurface): its panel grid and which panels still stand.
    GlassBroken, GlassPanel, GlassWide, GlassHigh, GlassPanelWidth, GlassPanelHeight, GlassNormal, GlassCorner,
    // A rope (DT_RopeKeyframe) and a physgun beam (DT_PhysBeam): every property of each is one
    // kind, told apart by name, as the kind mask has few bits left.
    Rope, Beam,
    // DT_GMOD_Player.m_WeaponColor: the colour of the player's physgun beam.
    WeaponColor,
}

public static class PropKinds
{
    public static WeaponPropTag WeaponTagOf(string table, string name)
    {
        if (table == "DT_WeaponSWEP" && name == "m_strHoldType") return WeaponPropTag.HoldType;
        if (name == "m_nMuzzleFlashParity") return WeaponPropTag.MuzzleFlashParity;
        if (name == "m_hOwner" && table == "DT_BaseCombatWeapon") return WeaponPropTag.Owner;
        if (name == "m_GMOD_String0") return WeaponPropTag.Attachments;
        if (table == "m_GMOD_int" && name == "001") return WeaponPropTag.GrenadeState;
        return (table, name) switch
        {
            ("m_GMOD_float", "004") => WeaponPropTag.Aim,
            ("m_GMOD_bool", "000") => WeaponPropTag.Passive,
            ("m_GMOD_bool", "001") => WeaponPropTag.Reload,
            ("m_GMOD_int", "000") => WeaponPropTag.State,
            _ => WeaponPropTag.None,
        };
    }

    public static ViewModelPropTag ViewModelTagOf(string name) => name switch
    {
        "m_nModelIndex" => ViewModelPropTag.ModelIndex,
        "m_nSequence" => ViewModelPropTag.Sequence,
        "m_nViewModelIndex" => ViewModelPropTag.ViewModelIndex,
        "m_nNewSequenceParity" => ViewModelPropTag.NewSequenceParity,
        "m_nAnimationParity" => ViewModelPropTag.AnimationParity,
        "m_hWeapon" => ViewModelPropTag.Weapon,
        "m_hOwner" => ViewModelPropTag.Owner,
        "m_fEffects" => ViewModelPropTag.Effects,
        "m_flPlaybackRate" => ViewModelPropTag.PlaybackRate,
        _ => ViewModelPropTag.None,
    };

    public static int? RagdollBoneOf(string name)
    {
        if (!name.StartsWith("m_ragPos", StringComparison.Ordinal)
            && !name.StartsWith("m_ragAngles", StringComparison.Ordinal))
        {
            return null;
        }

        var open = name.IndexOf('[');
        var close = name.IndexOf(']');
        return open < 0 || close <= open
            || !int.TryParse(name.AsSpan(open + 1, close - open - 1).Trim(), out var bone)
            ? null : bone;
    }

    public static PropKind Of(string table, string name) => table switch
    {
        "m_RawPanelBitVec" => PropKind.GlassPanel,
        "DT_BreakableSurface" => name switch
        {
            "m_bIsBroken" => PropKind.GlassBroken,
            "m_nNumWide" => PropKind.GlassWide,
            "m_nNumHigh" => PropKind.GlassHigh,
            "m_flPanelWidth" => PropKind.GlassPanelWidth,
            "m_flPanelHeight" => PropKind.GlassPanelHeight,
            "m_vNormal" => PropKind.GlassNormal,
            "m_vCorner" => PropKind.GlassCorner,
            _ => PropKind.Other,
        },
        "DT_RopeKeyframe" => name is "m_vecOrigin" or "moveparent" or "m_iParentAttachment" ? Of(name) : PropKind.Rope,
        "DT_PhysBeam" => PropKind.Beam,
        "DT_GMOD_Player" when name == "m_WeaponColor" => PropKind.WeaponColor,
        _ => Of(name),
    };

    public static PropKind Of(string name) => name switch
    {
        "m_vecOrigin" => PropKind.Origin,
        "m_vecOrigin[0]" => PropKind.OriginX,
        "m_vecOrigin[1]" => PropKind.OriginY,
        "m_vecOrigin[2]" => PropKind.OriginZ,
        "m_angRotation" => PropKind.Rotation,
        "m_angRotation[0]" => PropKind.RotationX,
        "m_angRotation[1]" => PropKind.RotationY,
        "m_angRotation[2]" => PropKind.RotationZ,
        "m_angEyeAngles" => PropKind.EyeAngles,
        "m_angEyeAngles[0]" => PropKind.EyeAnglesX,
        "m_angEyeAngles[1]" => PropKind.EyeAnglesY,
        "m_angEyeAngles[2]" => PropKind.EyeAnglesZ,
        "m_vecViewOffset" => PropKind.ViewOffset,
        "m_vecViewOffset[0]" => PropKind.ViewOffsetX,
        "m_vecViewOffset[1]" => PropKind.ViewOffsetY,
        "m_vecViewOffset[2]" => PropKind.ViewOffsetZ,
        "m_nSequence" => PropKind.Sequence,
        "m_flCycle" => PropKind.Cycle,
        "m_flPlaybackRate" => PropKind.PlaybackRate,
        "m_iHealth" => PropKind.Health,
        "m_lifeState" => PropKind.LifeState,
        "m_fFlags" => PropKind.Flags,
        "m_iTeamNum" => PropKind.TeamNum,
        "m_nModelIndex" => PropKind.ModelIndex,
        "m_nSkin" => PropKind.Skin,
        "m_nBody" => PropKind.Body,
        "m_iUserID" or "m_iUserId" => PropKind.UserId,
        "m_strScriptName" => PropKind.ScriptName,
        "m_hOwnerEntity" => PropKind.OwnerEntity,
        "m_hOwner" => PropKind.Owner,
        "m_hActiveWeapon" => PropKind.ActiveWeapon,
        "m_hVehicle" => PropKind.Vehicle,
        "m_hPlayer" => PropKind.Player,
        "m_eDoorState" => PropKind.DoorState,
        "m_fEffects" => PropKind.Effects,
        "moveparent" => PropKind.MoveParent,
        "m_iCreationID" => PropKind.CreationId,
        "m_iMapCreatedID" => PropKind.MapCreatedId,
        "m_CreationTime" => PropKind.CreationTime,
        "m_flModelScale" => PropKind.ModelScale,
        "m_RealClassName" => PropKind.RealClassName,
        "m_GMOD_String0" => PropKind.GmodString0,
        "m_GMOD_String1" => PropKind.GmodString1,
        "m_GMOD_String2" => PropKind.GmodString2,
        "m_GMOD_String3" => PropKind.GmodString3,
        "m_nTickBase" => PropKind.TickBase,
        _ => PropKind.Other,
    };
}

public sealed class ServerClass
{
    public required int ClassId { get; init; }

    public required string Name { get; init; }

    public required string DataTableName { get; init; }

    public List<FlattenedProp> Flattened { get; } = [];

    public bool IsPlayer { get; init; }

    // The class-name tests the entity world makes on every update, answered once per class.
    public bool IsWeapon => _isWeapon ??= EntityIdentity.IsWeaponClass(Name);

    public bool IsDoor => _isDoor ??= EntityIdentity.IsDoorClass(Name);

    public bool IsVehicle => _isVehicle ??= EntityIdentity.IsVehicleClass(Name);

    public bool TracksOwner => _tracksOwner ??= EntityIdentity.TracksOwner(Name);

    public bool IsCWeapon => _isCWeapon ??= Name.StartsWith("CWeapon", StringComparison.Ordinal);

    public bool IsViewModel => _isViewModel ??= Name == "CPredictedViewModel";

    public bool IsRagdoll => _isRagdoll ??= Name == "CRagdollProp";

    public bool IsPlayerResource => _isPlayerResource ??= Name == "CPlayerResource";

    public bool IsDynamicProp => _isDynamicProp ??= Name == "CDynamicProp";

    private bool? _isWeapon, _isDoor, _isVehicle, _tracksOwner, _isCWeapon, _isViewModel, _isRagdoll,
        _isPlayerResource, _isDynamicProp;

    /// <summary>The engine entity name of a stock class, if it is one.</summary>
    public string? StockName
    {
        get
        {
            if (!_stockNameResolved)
            {
                _stockName = EntityIdentity.StockEntityName(Name);
                _stockNameResolved = true;
            }

            return _stockName;
        }
    }

    private string? _stockName;
    private bool _stockNameResolved;

    /// <summary>
    /// True when every field the entity world follows is written by one property of this class
    /// (or only by independent vector components). Then applying a baseline and then a delta
    /// leaves the same state as applying their index-ordered merge.
    /// </summary>
    public bool ApplyOrderFree => _applyOrderFree ??= ComputeApplyOrderFree();

    private bool? _applyOrderFree;

    /// <summary>
    /// The kinds (one bit each) of the field groups more than one of the class's properties
    /// write: a whole vector and its components are one group. An update that writes none of
    /// them leaves the same state applied over its baseline's state as merged with it in order.
    /// </summary>
    public ulong ContendedKinds => _contendedKinds ??= ComputeContendedKinds();

    private ulong? _contendedKinds;

    private static int KindGroup(PropKind kind) => kind switch
    {
        PropKind.Origin or PropKind.OriginX or PropKind.OriginY or PropKind.OriginZ => (int)PropKind.Origin,
        PropKind.Rotation or PropKind.RotationX or PropKind.RotationY or PropKind.RotationZ => (int)PropKind.Rotation,
        PropKind.EyeAngles or PropKind.EyeAnglesX or PropKind.EyeAnglesY or PropKind.EyeAnglesZ => (int)PropKind.EyeAngles,
        PropKind.ViewOffset or PropKind.ViewOffsetX or PropKind.ViewOffsetY or PropKind.ViewOffsetZ => (int)PropKind.ViewOffset,
        _ => (int)kind,
    };

    private ulong ComputeContendedKinds()
    {
        var writers = new int[64];
        foreach (var prop in Flattened)
        {
            if (prop.Kind is not (PropKind.Other or PropKind.GlassPanel or PropKind.Rope or PropKind.Beam))
            {
                writers[KindGroup(prop.Kind)]++;
            }
        }

        var mask = 0UL;
        foreach (var kind in Enum.GetValues<PropKind>())
        {
            if (kind != PropKind.Other && writers[KindGroup(kind)] > 1)
            {
                mask |= 1UL << (int)kind;
            }
        }

        return mask;
    }

    private bool ComputeApplyOrderFree()
    {
        var seen = new HashSet<PropKind>();
        foreach (var prop in Flattened)
        {
            if (prop.Kind is not (PropKind.Other or PropKind.GlassPanel or PropKind.Rope or PropKind.Beam) && !seen.Add(prop.Kind))
            {
                return false;
            }
        }

        static bool Both(HashSet<PropKind> kinds, PropKind whole, PropKind x, PropKind y, PropKind z) =>
            kinds.Contains(whole) && (kinds.Contains(x) || kinds.Contains(y) || kinds.Contains(z));

        return !Both(seen, PropKind.Origin, PropKind.OriginX, PropKind.OriginY, PropKind.OriginZ)
            && !Both(seen, PropKind.Rotation, PropKind.RotationX, PropKind.RotationY, PropKind.RotationZ)
            && !Both(seen, PropKind.EyeAngles, PropKind.EyeAnglesX, PropKind.EyeAnglesY, PropKind.EyeAnglesZ)
            && !Both(seen, PropKind.ViewOffset, PropKind.ViewOffsetX, PropKind.ViewOffsetY, PropKind.ViewOffsetZ);
    }
}

/// <summary>
/// Parses the <c>dem_datatables</c> payload: send tables, then the server-class list.
/// Layout is Source SDK 2013 <c>DataTable_WriteSendTablesBuffer</c> /
/// <c>SendTable_WriteInfos</c> / <c>DataTable_WriteClassInfosBuffer</c>.
/// </summary>
public sealed class DataTableSet
{
    public const int NumPropsBits = 10;
    public const int TypeBits = 5;
    public const int FlagBits = 16;
    public const int NumElementsBits = 10;
    public const int NumBitsBits = 7;

    /// <summary>
    /// Default send-prop priority in later Source. Absent from the bitstream; only
    /// <see cref="SendPropFlags.ChangesOften"/> (priority 64) is recoverable from flags.
    /// </summary>
    public const int DefaultPriority = 128;

    public const int ChangesOftenPriority = 64;

    public List<SendTableDef> Tables { get; } = [];

    public List<ServerClassDef> ClassDefs { get; } = [];

    public List<ServerClass> Classes { get; } = [];

    public Dictionary<int, ServerClass> ClassesById { get; } = [];

    public int BitsLeft { get; private set; }

    public bool Overflowed { get; private set; }

    public bool HasBaseEntity => Tables.Any(t => t.Name == "DT_BaseEntity");

    public bool HasOrigin => Tables.Any(t => t.Props.Any(p => p.Name is "m_vecOrigin" or "m_vecOrigin[0]"));

    public static DataTableSet Parse(byte[] payload)
    {
        var reader = new BitReader(payload);
        var set = new DataTableSet();

        while (reader.ReadOneBit() != 0 && !reader.IsOverflowed)
        {
            var needsDecoder = reader.ReadOneBit() != 0;
            var name = reader.ReadString();
            var numProps = (int)reader.ReadUBitLong(NumPropsBits);
            var table = new SendTableDef { Name = name, NeedsDecoder = needsDecoder };
            for (var i = 0; i < numProps && !reader.IsOverflowed; i++)
            {
                table.Props.Add(ReadProp(ref reader));
            }

            set.Tables.Add(table);
        }

        if (!reader.IsOverflowed && reader.BitsLeft >= 16)
        {
            var classCount = reader.ReadWord();
            for (var i = 0; i < classCount && !reader.IsOverflowed; i++)
            {
                var classId = reader.ReadWord();
                var className = reader.ReadString();
                var tableName = reader.ReadString();
                set.ClassDefs.Add(new ServerClassDef(classId, className, tableName));
            }
        }

        Flatten(set);
        set.BitsLeft = reader.BitsLeft;
        set.Overflowed = reader.IsOverflowed;
        return set;
    }

    private static SendPropDef ReadProp(ref BitReader reader)
    {
        var type = (SendPropType)reader.ReadUBitLong(TypeBits);
        var name = reader.ReadString();
        if (type == SendPropType.Int64 && name == "m_GMOD_DataTable")
        {
            type = SendPropType.GmodTable;
        }
        var flags = (SendPropFlags)reader.ReadUBitLong(FlagBits);

        string? excludeTable = null;
        string? dataTableName = null;
        var numElements = 0;
        var low = 0f;
        var high = 0f;
        var bits = 0;

        if (type == SendPropType.DataTable)
        {
            dataTableName = reader.ReadString();
        }
        else if ((flags & SendPropFlags.Exclude) != 0)
        {
            excludeTable = reader.ReadString();
        }
        else if (type == SendPropType.Array)
        {
            numElements = (int)reader.ReadUBitLong(NumElementsBits);
        }
        else
        {
            low = reader.ReadBitFloat();
            high = reader.ReadBitFloat();
            bits = (int)reader.ReadUBitLong(NumBitsBits);
        }

        return new SendPropDef(type, name, flags, excludeTable, dataTableName, numElements, low, high, bits);
    }

    private static void Flatten(DataTableSet set)
    {
        var byName = new Dictionary<string, SendTableDef>(StringComparer.Ordinal);
        foreach (var table in set.Tables)
        {
            byName.TryAdd(table.Name, table);
        }

        foreach (var def in set.ClassDefs)
        {
            if (!byName.TryGetValue(def.DataTableName, out var table))
            {
                continue;
            }

            var excludes = new HashSet<string>(StringComparer.Ordinal);
            CollectExcludes(table, byName, excludes);

            var gathered = new List<FlattenedProp>();
            Gather(table, byName, excludes, gathered);

            var sorted = SortByPriority(gathered);
            var serverClass = new ServerClass
            {
                ClassId = def.ClassId,
                Name = def.Name,
                DataTableName = def.DataTableName,
                IsPlayer = IsPlayerClass(def.Name, def.DataTableName),
            };
            for (var i = 0; i < sorted.Count; i++)
            {
                serverClass.Flattened.Add(sorted[i] with { Index = i });
            }

            set.Classes.Add(serverClass);
            set.ClassesById[def.ClassId] = serverClass;
        }
    }

    private static bool IsPlayerClass(string className, string dataTableName) =>
        dataTableName is "DT_BasePlayer" or "DT_GMOD_Player" or "DT_HL2_Player" or "DT_HL2MP_Player"
        || className is "CBasePlayer" or "CGMOD_Player" or "CHL2_Player" or "CHL2MP_Player";

    private static void CollectExcludes(
        SendTableDef table,
        Dictionary<string, SendTableDef> byName,
        HashSet<string> excludes)
    {
        foreach (var prop in table.Props)
        {
            if ((prop.Flags & SendPropFlags.Exclude) != 0)
            {
                excludes.Add($"{prop.ExcludeTable}.{prop.Name}");
            }
            else if (prop.Type == SendPropType.DataTable && prop.DataTableName is { } child
                     && byName.TryGetValue(child, out var childTable))
            {
                CollectExcludes(childTable, byName, excludes);
            }
        }
    }

    /// <summary>
    /// Source SDK 2013 <c>GatherProps</c> / <c>GatherProps_IterateProps</c>. Non-collapsible
    /// child tables are flushed onto the output immediately; collapsible children are inlined
    /// into the current table's local list, which is appended afterwards.
    /// </summary>
    private static void Gather(
        SendTableDef table,
        Dictionary<string, SendTableDef> byName,
        HashSet<string> excludes,
        List<FlattenedProp> output)
    {
        var local = new List<FlattenedProp>();
        Iterate(table, byName, excludes, output, local);
        output.AddRange(local);
    }

    private static void Iterate(
        SendTableDef table,
        Dictionary<string, SendTableDef> byName,
        HashSet<string> excludes,
        List<FlattenedProp> output,
        List<FlattenedProp> local)
    {
        for (var i = 0; i < table.Props.Count; i++)
        {
            var prop = table.Props[i];
            if ((prop.Flags & (SendPropFlags.Exclude | SendPropFlags.InsideArray)) != 0)
            {
                continue;
            }

            if (excludes.Contains($"{table.Name}.{prop.Name}"))
            {
                continue;
            }

            if (prop.Type == SendPropType.DataTable && prop.DataTableName is { } child
                && byName.TryGetValue(child, out var childTable))
            {
                if ((prop.Flags & SendPropFlags.Collapsible) != 0)
                {
                    Iterate(childTable, byName, excludes, output, local);
                }
                else
                {
                    Gather(childTable, byName, excludes, output);
                }

                continue;
            }

            SendPropDef? arrayElement = null;
            if (prop.Type == SendPropType.Array && i > 0)
            {
                arrayElement = table.Props[i - 1];
            }

            local.Add(new FlattenedProp(local.Count, table.Name, prop.Name, prop, arrayElement));
        }
    }

    private static List<FlattenedProp> SortByPriority(List<FlattenedProp> props)
    {
        var priorities = new SortedSet<int> { ChangesOftenPriority };
        foreach (var prop in props)
        {
            priorities.Add(Priority(prop.Prop));
        }

        var list = props.ToList();
        var start = 0;
        foreach (var priority in priorities)
        {
            while (true)
            {
                var current = start;
                while (current < list.Count)
                {
                    var flags = list[current].Prop.Flags;
                    var propPriority = Priority(list[current].Prop);
                    if (propPriority == priority
                        || (priority == ChangesOftenPriority && (flags & SendPropFlags.ChangesOften) != 0))
                    {
                        if (start != current)
                        {
                            (list[start], list[current]) = (list[current], list[start]);
                        }

                        start++;
                        break;
                    }

                    current++;
                }

                if (current == list.Count)
                {
                    break;
                }
            }
        }

        return list;
    }

    private static int Priority(SendPropDef prop) =>
        (prop.Flags & SendPropFlags.ChangesOften) != 0 ? ChangesOftenPriority : DefaultPriority;
}
