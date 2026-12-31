using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace GmodDemo.Parser;

public sealed partial class EventCollector
{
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
                        state.Body,
                        ViewZ: state.ViewZ));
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
}
