namespace GmodDemo.Parser;

public sealed partial class EntityWorld
{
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
}
