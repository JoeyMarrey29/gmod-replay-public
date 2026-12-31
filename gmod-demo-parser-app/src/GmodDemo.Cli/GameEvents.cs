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
    int? P = null,
    float? ViewZ = null) : GameEvent(T, "state", P, Entity);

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
