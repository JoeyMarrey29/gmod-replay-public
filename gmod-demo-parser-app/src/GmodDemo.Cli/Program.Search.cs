using System.Text.Json;
using GmodDemo.Parser;

namespace GmodDemo.Cli;

internal static partial class Program
{
    /// <summary>
    /// Reads candidate field values at a given bit offset, so a header layout can be checked
    /// against plausible values rather than assumed.
    /// </summary>
    private static int RunBits(string[] args)
    {
        if (args.Length != 3
            || !int.TryParse(args[1], out var index)
            || !int.TryParse(args[2], out var bitOffset))
        {
            return Fail("bits requires a file path, a signon index, and a bit offset.");
        }

        var (_, signon) = LoadDemoPayloads(args[0]);
        var payload = signon[index];

        var r = new BitReader(payload);
        r.Seek(bitOffset);
        Console.Write($"bit {bitOffset} onward: ");
        for (var i = 0; i < 56; i++)
        {
            if (i % 8 == 0)
            {
                Console.Write(' ');
            }

            Console.Write(r.ReadOneBit());
        }

        Console.WriteLine();

        foreach (var width in new[] { 8, 12, 16, 20, 24 })
        {
            r.Seek(bitOffset);
            Console.WriteLine($"  first {width,2} bits as unsigned : {r.ReadUBitLong(width)}");
        }

        r.Seek(bitOffset);
        var maxEntries = (int)r.ReadUBitLong(16);
        var entryBits = Log2(maxEntries) + 1;
        var numEntries = (int)r.ReadUBitLong(entryBits);
        Console.WriteLine($"  as maxEntries={maxEntries} entryBits={entryBits} numEntries={numEntries}");
        foreach (var lengthWidth in new[] { 17, 18, 19, 20, 21, 22 })
        {
            r.Seek(bitOffset + 16 + entryBits);
            Console.WriteLine($"    then {lengthWidth}-bit length = {r.ReadUBitLong(lengthWidth)}");
        }

        r.Seek(bitOffset + 16 + entryBits);
        Console.WriteLine($"    then varint length = {r.ReadVarInt32()}");

        r.Seek(bitOffset);
        var text = r.ReadBytes(Math.Min(400, r.BitsLeft / 8))
            .Select(b => b is >= 32 and < 127 ? (char)b : '.')
            .ToArray();
        Console.WriteLine();
        Console.WriteLine($"  as text: {new string(text)}");

        return 0;
    }

    /// <summary>
    /// Locates literal text inside a signon payload at every bit alignment. String tables are
    /// created in a fixed order, so finding the next table's name gives the exact extent of the
    /// previous one without having to guess its header layout.
    /// </summary>
    private static int RunFind(string[] args)
    {
        if (args.Length != 3 || !int.TryParse(args[1], out var index))
        {
            return Fail("find requires a file path, a signon index, and text to search for.");
        }

        var (_, signon) = LoadDemoPayloads(args[0]);
        if (index < 0 || index >= signon.Count)
        {
            return Fail($"Signon index out of range; the demo has {signon.Count}.");
        }

        var payload = signon[index];
        var needle = System.Text.Encoding.ASCII.GetBytes(args[2]);
        var hits = new List<int>();

        for (var shift = 0; shift < 8; shift++)
        {
            var reader = new BitReader(payload);
            reader.Seek(shift);
            var shifted = reader.ReadBytes((payload.Length * 8 - shift) / 8);

            var from = 0;
            while (true)
            {
                var at = shifted.AsSpan(from).IndexOf(needle);
                if (at < 0)
                {
                    break;
                }

                hits.Add(shift + ((from + at) * 8));
                from += at + 1;
            }
        }

        hits.Sort();
        Console.WriteLine($"signon[{index}]: {hits.Count} occurrence(s) of \"{args[2]}\"");
        foreach (var bit in hits)
        {
            // A genuine table name is preceded by the 6-bit svc_CreateStringTable tag; a match
            // inside table data will not be.
            var tag = -1;
            if (bit >= NetMessageLayout.TypeBits)
            {
                var probe = new BitReader(payload);
                probe.Seek(bit - NetMessageLayout.TypeBits);
                tag = (int)probe.ReadUBitLong(NetMessageLayout.TypeBits);
            }

            var verdict = tag == (int)NetMessageType.SvcCreateStringTable ? "TABLE" : $"tag={tag}";
            Console.WriteLine($"  bit {bit,-10} (byte {bit / 8}.{bit % 8})  {verdict}");
        }

        return 0;
    }

    /// <summary>
    /// Walks one signon packet, expanding string-table headers so a desync can be located.
    /// </summary>
    private static int RunDumpSignon(string[] args)
    {
        if (args.Length != 2 || !int.TryParse(args[1], out var index))
        {
            return Fail("dump-signon requires a file path and a signon index.");
        }

        var (_, signon) = LoadDemoPayloads(args[0]);
        if (index < 0 || index >= signon.Count)
        {
            return Fail($"Signon index out of range; the demo has {signon.Count}.");
        }

        var payload = signon[index];
        var r = new BitReader(payload);
        Console.WriteLine($"signon[{index}]: {payload.Length} bytes = {r.TotalBits} bits");

        var walker = new NetMessageWalker();
        var shown = 0;

        while (r.BitsLeft >= 8 && shown < 40)
        {
            var startBit = r.BitsRead;
            var type = (NetMessageType)r.ReadUBitLong(NetMessageLayout.TypeBits);

            if (type == NetMessageType.SvcCreateStringTable)
            {
                var isFilenames = r.PeekUBitLong(8) == ':';
                if (isFilenames)
                {
                    r.ReadByte();
                }

                var name = r.ReadString();

                if (shown < 3)
                {
                    var mark = r.BitsRead;
                    Console.WriteLine($"    raw after name '{name}' (bit {mark}):");

                    // Show the same region at each of the eight possible bit alignments: the
                    // entry data is bit-packed, so the offset where readable text appears
                    // reveals how many header bits precede it.
                    for (var shift = 0; shift < 8; shift++)
                    {
                        r.Seek(mark + shift);
                        var bytes = r.ReadBytes(24);
                        var ascii = new string(bytes
                            .Select(b => b is >= 32 and < 127 ? (char)b : '.')
                            .ToArray());
                        Console.WriteLine($"      +{shift}: {Convert.ToHexString(bytes)}  {ascii}");
                    }

                    r.Seek(mark);
                }

                var maxEntries = (int)r.ReadUBitLong(16);
                var entryBits = Log2(maxEntries) + 1;
                var numEntries = (int)r.ReadUBitLong(entryBits);
                var lengthBits = (int)r.ReadVarInt32();
                var fixedSize = r.ReadOneBit() != 0;
                var userDataSize = 0;
                var userDataSizeBits = 0;
                if (fixedSize)
                {
                    userDataSize = (int)r.ReadUBitLong(12);
                    userDataSizeBits = (int)r.ReadUBitLong(4);
                }

                var compressed = r.ReadOneBit() != 0;

                Console.WriteLine(
                    $"  bit {startBit,-9} CreateStringTable '{name}' filenames={isFilenames} "
                    + $"max={maxEntries} entries={numEntries} entryBits={entryBits} "
                    + $"lenBits={lengthBits} fixed={fixedSize}({userDataSize},{userDataSizeBits}) "
                    + $"compressed={compressed} left={r.BitsLeft}");

                if (!r.SeekRelative(lengthBits))
                {
                    Console.WriteLine("    -> length overruns the payload");
                    break;
                }
            }
            else
            {
                Console.WriteLine($"  bit {startBit,-9} {type}");
                if (!walker.TrySkip(ref r, type) || r.IsOverflowed)
                {
                    Console.WriteLine($"    -> failed to skip ({r.BitsLeft} bits left)");
                    break;
                }
            }

            shown++;
        }

        Console.WriteLine($"  ... stopped with {r.BitsLeft} bits left");
        return 0;
    }

    private static int Log2(int value)
    {
        var result = 0;
        while (value > 1)
        {
            value >>= 1;
            result++;
        }

        return result;
    }

    /// <summary>
    /// Locates ASCII text in console commands and in packet/usercmd/datatable payloads.
    /// Chat and Lua net strings are often bit-packed, so payloads are scanned at all eight
    /// bit alignments rather than only on byte boundaries.
    /// </summary>
    private static int RunSearch(string[] args)
    {
        if (args.Length != 2)
        {
            return Fail("search requires a file path and the text to look for.");
        }

        var needle = System.Text.Encoding.UTF8.GetBytes(args[1]);
        if (needle.Length == 0)
        {
            return Fail("Search text must not be empty.");
        }

        using var reader = DemoReader.Open(args[0]);
        var walker = new NetMessageWalker();
        var hits = 0;

        Console.WriteLine($"Searching for \"{args[1]}\" ({needle.Length} bytes, all bit alignments)");
        Console.WriteLine();

        foreach (var command in reader.ReadCommands())
        {
            CliReport.Current?.Report(reader.Position);
            switch (command)
            {
                case ConsoleCommand console when console.Command.Contains(args[1], StringComparison.Ordinal):
                    hits++;
                    Console.WriteLine($"console  tick={console.Tick,-8} offset={console.Offset}  {console.Command}");
                    break;

                case PacketCommand packet:
                    foreach (var (bit, _) in FindBitAligned(packet.Payload, needle))
                    {
                        hits++;
                        var walk = walker.Walk(packet.Payload);
                        var containing = walk.Messages.FirstOrDefault(m =>
                            bit >= m.StartBit && bit < m.StartBit + m.LengthBits);

                        var messageLabel = containing.LengthBits > 0
                            ? $"{containing.Type} @ bit {containing.StartBit}+{containing.LengthBits}"
                            : $"unmapped (walk {walk.Status})";

                        var context = ExtractContext(packet.Payload, bit, needle.Length);
                        Console.WriteLine(
                            $"{packet.Type,-8} tick={packet.Tick,-8} fileOffset={packet.Offset}  " +
                            $"payloadBit={bit}  {messageLabel}");
                        Console.WriteLine($"           ctx: {context}");
                    }

                    break;

                case UserCommand user:
                    foreach (var (bit, _) in FindBitAligned(user.Payload, needle))
                    {
                        hits++;
                        Console.WriteLine($"usercmd   tick={user.Tick,-8} offset={user.Offset}  payloadBit={bit}");
                    }

                    break;

                case DataTablesCommand dataTables:
                    foreach (var (bit, _) in FindBitAligned(dataTables.Payload, needle))
                    {
                        hits++;
                        Console.WriteLine($"datatables tick={dataTables.Tick} offset={dataTables.Offset} payloadBit={bit}");
                    }

                    break;

                case StringTablesCommand stringTables:
                    foreach (var (bit, _) in FindBitAligned(stringTables.Payload, needle))
                    {
                        hits++;
                        var context = ExtractContext(stringTables.Payload, bit, needle.Length);
                        Console.WriteLine($"stringtables tick={stringTables.Tick} offset={stringTables.Offset} payloadBit={bit}");
                        Console.WriteLine($"           ctx: {context}");
                    }

                    break;
            }
        }

        Console.WriteLine();
        Console.WriteLine(hits == 0 ? "No matches." : $"{hits} match(es).");
        return hits == 0 ? 1 : 0;
    }

    /// <summary>
    /// Dumps every Garry's Mod svc_GMod_ServerToClient message in packets of a given tick,
    /// field by field, so a known string (chat, etc.) can be placed in the payload.
    /// </summary>
    private static int RunGmodAt(string[] args)
    {
        if (args.Length != 2 || !int.TryParse(args[1], out var targetTick))
        {
            return Fail("gmod-at requires a file path and a tick number.");
        }

        using var reader = DemoReader.Open(args[0]);
        var found = false;

        foreach (var command in reader.ReadCommands())
        {
            CliReport.Current?.Report(reader.Position);
            if (command is not PacketCommand packet || packet.Tick != targetTick)
            {
                continue;
            }

            found = true;
            Console.WriteLine($"{packet.Type} tick={packet.Tick} offset={packet.Offset} payload={packet.Payload.Length} bytes");

            var walker = new NetMessageWalker();
            var walk = walker.Walk(packet.Payload);
            Console.WriteLine($"  walk: {walk.Status}, {walk.Messages.Count} messages, {walk.BitsRemaining} bits left");

            foreach (var span in walk.Messages.Where(m => m.Type == NetMessageType.SvcGModServerToClient))
            {
                var r = new BitReader(packet.Payload);
                r.Seek(span.StartBit);
                var type = (NetMessageType)r.ReadUBitLong(NetMessageLayout.TypeBits);
                var lengthBits = (int)r.ReadUBitLong(NetMessageLayout.GModMessageLengthBits);
                var subType = r.ReadByte();
                var bodyBits = lengthBits - 8;

                Console.WriteLine(
                    $"  {type} startBit={span.StartBit} declaredLength={lengthBits} bits  subType={subType}");

                if (subType == 0)
                {
                    var networkId = r.ReadWord();
                    bodyBits -= 16;
                    Console.WriteLine($"    lua net name id = {networkId}");
                }

                var bodyStart = r.BitsRead;
                Console.WriteLine($"    body starts at bit {bodyStart}, {bodyBits} bits remaining in declaration");

                var printable = new System.Text.StringBuilder();
                var remaining = Math.Min(bodyBits, r.BitsLeft);
                var saved = r.BitsRead;
                while (r.BitsRead - saved + 8 <= remaining)
                {
                    var b = r.ReadByte();
                    printable.Append(b is >= 32 and < 127 ? (char)b : '.');
                }

                Console.WriteLine($"    body as 8-bit chars from body start: {printable}");

                r.Seek(bodyStart);
                Console.Write("    first 80 body bits: ");
                for (var i = 0; i < Math.Min(80, remaining); i++)
                {
                    if (i > 0 && i % 8 == 0)
                    {
                        Console.Write(' ');
                    }

                    Console.Write(r.ReadOneBit());
                }

                Console.WriteLine();
            }
        }

        if (!found)
        {
            Console.WriteLine($"No packet at tick {targetTick}.");
            return 1;
        }

        return 0;
    }

    /// <summary>
    /// Histograms Lua net-message name IDs (svc_GMod_ServerToClient subtype 0) so a known
    /// payload can be tied to a stable ID even before the networkstring table is decoded.
    /// </summary>
    private static int RunGmodIds(string[] args)
    {
        if (args.Length != 1)
        {
            return Fail("gmod-ids requires a file path.");
        }

        using var reader = DemoReader.Open(args[0]);
        var walker = new NetMessageWalker();
        var counts = new Dictionary<int, int>();
        var subtypes = new Dictionary<int, int>();
        var sampleTicks = new Dictionary<int, List<int>>();

        foreach (var command in reader.ReadCommands())
        {
            CliReport.Current?.Report(reader.Position);
            if (command is not PacketCommand packet)
            {
                continue;
            }

            var walk = walker.Walk(packet.Payload);
            foreach (var span in walk.Messages.Where(m => m.Type == NetMessageType.SvcGModServerToClient))
            {
                var r = new BitReader(packet.Payload);
                r.Seek(span.StartBit);
                r.ReadUBitLong(NetMessageLayout.TypeBits);
                var lengthBits = (int)r.ReadUBitLong(NetMessageLayout.GModMessageLengthBits);
                var subType = r.ReadByte();
                subtypes[subType] = subtypes.GetValueOrDefault(subType) + 1;

                if (subType != 0)
                {
                    continue;
                }

                var networkId = r.ReadWord();
                counts[networkId] = counts.GetValueOrDefault(networkId) + 1;
                if (!sampleTicks.TryGetValue(networkId, out var ticks))
                {
                    ticks = [];
                    sampleTicks[networkId] = ticks;
                }

                if (ticks.Count < 3)
                {
                    ticks.Add(packet.Tick);
                }
            }
        }

        Console.WriteLine("GMod submessage types:");
        foreach (var (sub, count) in subtypes.OrderByDescending(kv => kv.Value))
        {
            Console.WriteLine($"  subtype {sub,-4} count={count}");
        }

        Console.WriteLine();
        Console.WriteLine($"{"id",6} {"count",8}  sample ticks");
        foreach (var (id, count) in counts.OrderByDescending(kv => kv.Value))
        {
            Console.WriteLine($"{id,6} {count,8}  {string.Join(", ", sampleTicks[id])}");
        }

        Console.WriteLine();
        Console.WriteLine($"{counts.Count} distinct Lua net IDs, {counts.Values.Sum()} subtype-0 messages");
        return 0;
    }

    private static IEnumerable<(int Bit, int Shift)> FindBitAligned(byte[] payload, byte[] needle)
    {
        var totalBits = payload.Length * 8;
        if (totalBits < needle.Length * 8)
        {
            yield break;
        }

        for (var shift = 0; shift < 8; shift++)
        {
            var availableBytes = (totalBits - shift) / 8;
            if (availableBytes < needle.Length)
            {
                continue;
            }

            var reader = new BitReader(payload);
            reader.Seek(shift);
            var shifted = reader.ReadBytes(availableBytes);

            var from = 0;
            while (from <= shifted.Length - needle.Length)
            {
                var at = shifted.AsSpan(from).IndexOf(needle);
                if (at < 0)
                {
                    break;
                }

                yield return (shift + ((from + at) * 8), shift);
                from += at + 1;
            }
        }
    }

    private static string ExtractContext(byte[] payload, int bit, int needleBytes)
    {
        var startBit = Math.Max(0, bit - 24 * 8);
        var endBit = Math.Min(payload.Length * 8, bit + (needleBytes + 24) * 8);
        var reader = new BitReader(payload);
        reader.Seek(startBit);
        var bytes = reader.ReadBytes((endBit - startBit) / 8);
        var chars = bytes.Select(b => b is >= 32 and < 127 ? (char)b : '.').ToArray();
        return new string(chars);
    }
}
