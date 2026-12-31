namespace GmodDemo.Parser;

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
    int? Body,
    float? ViewZ = null)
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
