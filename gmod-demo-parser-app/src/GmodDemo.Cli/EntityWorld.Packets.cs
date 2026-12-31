namespace GmodDemo.Parser;

public sealed partial class EntityWorld
{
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
}
