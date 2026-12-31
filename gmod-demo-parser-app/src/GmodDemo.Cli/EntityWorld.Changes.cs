namespace GmodDemo.Parser;

public sealed partial class EntityWorld
{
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
        var stateChanged = (spawned && entity.Class.IsPlayer) || (kinds & KindMask.State) != 0
            || (entity.Class.IsPlayer && (kinds & KindMask.ViewOffset) != 0);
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
                foreach (var resetKind in new[] { "passive", "reload", "aim", "state" })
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
                else if (weaponTag == WeaponPropTag.State && weaponValue is PropValue.Int weaponState)
                {
                    // Lua NetworkVar int 0 of weapon_idle_base and the weapons built on it: the
                    // index of the state the weapon is in (idle, holstering, deploying and so
                    // on, numbered in the order the weapon's Lua registers them). Other bases
                    // use the slot for other things; the viewer decides which weapons to read.
                    WeaponLog.Add(new WeaponLogEntry(tick, "state", entity.Index,
                        weaponState.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), 0, entity.Serial));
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
                entity.Body,
                entity.Class.IsPlayer ? entity.ViewOffset?.Z : null));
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
}
