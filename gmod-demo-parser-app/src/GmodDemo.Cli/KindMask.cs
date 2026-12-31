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

    // The height of the eyes above the feet: only ever sent for the recording player.
    public static readonly ulong ViewOffset =
        Bit(PropKind.ViewOffset) | Bit(PropKind.ViewOffsetX) | Bit(PropKind.ViewOffsetY) | Bit(PropKind.ViewOffsetZ);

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
