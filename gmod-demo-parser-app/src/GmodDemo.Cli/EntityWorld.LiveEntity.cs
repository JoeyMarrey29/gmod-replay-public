namespace GmodDemo.Parser;

public sealed partial class EntityWorld
{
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
