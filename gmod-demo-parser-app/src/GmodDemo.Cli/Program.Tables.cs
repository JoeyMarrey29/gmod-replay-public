using System.Text.Json;
using GmodDemo.Parser;

namespace GmodDemo.Cli;

internal static partial class Program
{
    /// <summary>
    /// Recovers the svc_CreateStringTable header layout from observed message boundaries.
    /// </summary>
    /// <remarks>
    /// String tables appear back to back in the signon burst, so locating each table's name
    /// gives the exact bit length of the preceding message. That turns the header layout into a
    /// solvable constraint: the declared payload length plus the header size must equal the
    /// measured span, simultaneously for every table in the demo.
    /// </remarks>
    private static int RunSolveTables(string[] args)
    {
        if (args.Length != 2 || !int.TryParse(args[1], out var index))
        {
            return Fail("solve-tables requires a file path and a signon index.");
        }

        var (_, signon) = LoadDemoPayloads(args[0]);
        var payload = signon[index];
        // Table data contains arbitrary strings (workshop IDs, model names) that can look like a
        // tag followed by a name, so restrict to tables the engine and Garry's Mod actually create.
        HashSet<string> known =
        [
            "downloadables", "modelprecache", "genericprecache", "soundprecache", "decalprecache",
            "instancebaseline", "lightstyles", "userinfo", "server_query_info", "ParticleEffectNames",
            "EffectDispatch", "VguiScreen", "Materials", "Scenes", "ServerMapCycle", "DynamicModels",
            "GameRulesCreation", "networkstring", "networkvars", "client_lua_files",
        ];

        var anchors = FindTableAnchors(payload).Where(a => known.Contains(a.Name)).ToList();

        Console.WriteLine($"Found {anchors.Count} string tables in signon[{index}]:");
        foreach (var (name, nameEnd, msgStart) in anchors)
        {
            Console.WriteLine($"  {name,-24} msgStart={msgStart,-8} nameEnd={nameEnd}");
        }

        // Pair each table with the start of the next to get its exact extent.
        var spans = new List<(string Name, int NameEnd, int Span)>();
        for (var i = 0; i + 1 < anchors.Count; i++)
        {
            spans.Add((anchors[i].Name, anchors[i].NameEnd, anchors[i + 1].MsgStart - anchors[i].NameEnd));
        }

        Console.WriteLine();
        Console.WriteLine("Searching for a header layout consistent with every table...");

        var matches = new List<(int Prefix, int LengthBits, int Suffix, int Solved)>();
        for (var prefix = 0; prefix <= 48; prefix++)
        {
            for (var lengthBits = 8; lengthBits <= 32; lengthBits++)
            {
                for (var suffix = 0; suffix <= 24; suffix++)
                {
                    var header = prefix + lengthBits + suffix;
                    var solved = 0;

                    foreach (var (_, nameEnd, span) in spans)
                    {
                        if (span < header)
                        {
                            continue;
                        }

                        var probe = new BitReader(payload);
                        probe.Seek(nameEnd + prefix);
                        var declared = (long)probe.ReadUBitLong(lengthBits);

                        if (declared == span - header)
                        {
                            solved++;
                        }
                    }

                    // A span is wrong wherever an unknown table sits between two known ones, so
                    // accept the layout that explains the most tables rather than demanding all.
                    if (solved >= 3)
                    {
                        matches.Add((prefix, lengthBits, suffix, solved));
                    }
                }
            }
        }

        if (matches.Count == 0)
        {
            Console.WriteLine("  No fixed layout fits all tables; the header must vary per table.");
            return 1;
        }

        foreach (var (prefix, lengthBits, suffix, solved) in matches
            .OrderByDescending(m => m.Solved)
            .ThenBy(m => m.Prefix)
            .Take(15))
        {
            Console.WriteLine(
                $"  prefix={prefix,-3} lengthBits={lengthBits,-3} suffix={suffix,-3} "
                + $"header={prefix + lengthBits + suffix,-3} fits {solved}/{spans.Count}");
        }

        return 0;
    }

    /// <summary>
    /// Scans a payload for svc_CreateStringTable tags followed by a printable table name.
    /// </summary>
    private static List<(string Name, int NameEnd, int MsgStart)> FindTableAnchors(byte[] payload)
    {
        var anchors = new List<(string, int, int)>();
        var totalBits = payload.Length * 8;

        for (var bit = 0; bit + 6 + 32 < totalBits; bit++)
        {
            var probe = new BitReader(payload);
            probe.Seek(bit);
            if (probe.ReadUBitLong(NetMessageLayout.TypeBits) != (uint)NetMessageType.SvcCreateStringTable)
            {
                continue;
            }

            var name = probe.ReadString(64);
            if (name.Length is < 4 or > 40 || probe.IsOverflowed)
            {
                continue;
            }

            if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            {
                continue;
            }

            anchors.Add((name, probe.BitsRead, bit));
            bit += 6 + (name.Length * 8);
        }

        return anchors;
    }

    private static int RunTables(string[] args)
    {
        if (args.Length != 1)
        {
            return Fail("tables requires a file path.");
        }

        var directory = PlayerDirectory.FromDemo(args[0], CliReport.ReportProgress);
        Console.WriteLine($"{"id",4} {"name",-22} {"max",6} {"decl",6} {"got",6} varint compressed");
        for (var i = 0; i < directory.Tables.Count; i++)
        {
            var table = directory.Tables[i];
            Console.WriteLine(
                $"{i,4} {table.Name,-22} {table.MaxEntries,6} {table.DeclaredEntries,6} {table.Entries.Count,6} " +
                $"{table.LengthIsVarInt,-6} {table.Compressed}");
        }

        return directory.Tables.Count == 0 ? 1 : 0;
    }

    /// <summary>
    /// Tries CreateStringTable length encodings against the first signon packet that contains
    /// one, and reports what the next message type would be after skipping the payload.
    /// </summary>
    private static int RunProbeTables(string[] args)
    {
        if (args.Length != 1)
        {
            return Fail("probe-tables requires a file path.");
        }

        var (_, signon) = LoadDemoPayloads(args[0]);
        if (signon.Count < 2)
        {
            return Fail("Expected a signon packet containing string tables.");
        }

        var payload = signon[1];
        var start = FindFirstCreate(payload);
        if (start < 0)
        {
            return Fail("No svc_CreateStringTable in signon[1].");
        }

        Console.WriteLine($"First CreateStringTable at bit {start}");
        DumpCreateHeader(payload, start);
        Console.WriteLine();
        Console.WriteLine("Known table names in this packet:");
        var tables = DumpKnownTableHeaders(payload);
        Console.WriteLine();
        Console.WriteLine("Power-of-two maxEntries if extra bits sit between name and max:");
        ProbeMaxShift(payload, tables);
        Console.WriteLine();
        Console.WriteLine("userinfo slice before the next table:");
        DumpUserInfoSlice(payload, tables);
        Console.WriteLine();
        Console.WriteLine("player_info_t candidates around STEAM_ (name at -36 bytes):");
        DumpPlayerInfoCandidates(payload);
        return 0;
    }

    private static int FindFirstCreate(byte[] payload)
    {
        var r = new BitReader(payload);
        var walker = new NetMessageWalker();
        while (r.BitsLeft >= 8)
        {
            var start = r.BitsRead;
            var type = (NetMessageType)r.ReadUBitLong(NetMessageLayout.TypeBits);
            if (type == NetMessageType.SvcCreateStringTable)
            {
                return start;
            }

            if (!walker.TrySkip(ref r, type) || r.IsOverflowed)
            {
                break;
            }
        }

        return -1;
    }

    private static void DumpCreateHeader(byte[] payload, int startBit)
    {
        var r = new BitReader(payload);
        r.Seek(startBit);
        r.ReadUBitLong(NetMessageLayout.TypeBits);
        if (r.PeekUBitLong(8) == ':')
        {
            r.ReadByte();
            Console.WriteLine("  filenames colon prefix");
        }

        var name = r.ReadString();
        var maxEntries = (int)r.ReadUBitLong(16);
        var numEntries = (int)r.ReadUBitLong(BitMath.Log2(maxEntries) + 1);
        var afterCounts = r.BitsRead;
        Console.WriteLine($"  name='{name}' max={maxEntries} declared={numEntries} afterCounts={afterCounts}");

        var peek = new BitReader(payload);
        peek.Seek(afterCounts);
        var bits = new char[48];
        for (var i = 0; i < bits.Length; i++)
        {
            bits[i] = peek.ReadOneBit() != 0 ? '1' : '0';
        }

        Console.WriteLine($"  next 48 bits: {new string(bits)}");

        peek.Seek(afterCounts);
        Console.WriteLine($"  as 20-bit length : {peek.ReadUBitLong(20)}");
        peek.Seek(afterCounts);
        Console.WriteLine($"  as varint length : {peek.ReadVarInt32()}");
        peek.Seek(afterCounts);
        Console.WriteLine($"  as ubitvar length: {peek.ReadUBitVar()}");
    }

    private static readonly string[] KnownTableNames =
    [
        "downloadables", "modelprecache", "genericprecache", "soundprecache", "decalprecache",
        "instancebaseline", "lightstyles", "userinfo", "server_query_info", "ParticleEffectNames",
        "EffectDispatch", "VguiScreen", "ExtraUserData", "InfoPanel", "Scenes", "Materials",
        "DynamicModels", "ServerMapCycle", "ServerMapCycleEx", "Soundscape", "LuaNetworkedVars",
        "GameRulesCreation",
    ];

    private static List<(string Name, int TypeBit, int NameBit)> DumpKnownTableHeaders(byte[] payload)
    {
        var found = new List<(string Name, int TypeBit, int NameBit)>();
        foreach (var tableName in KnownTableNames)
        {
            var needle = System.Text.Encoding.ASCII.GetBytes(tableName);
            foreach (var (bit, _) in FindBitAligned(payload, needle).Take(3))
            {
                var typeBit = bit - NetMessageLayout.TypeBits;
                if (typeBit < 0)
                {
                    continue;
                }

                var r = new BitReader(payload);
                r.Seek(typeBit);
                var type = r.ReadUBitLong(6);
                if (type != (uint)NetMessageType.SvcCreateStringTable)
                {
                    continue;
                }

                if (r.PeekUBitLong(8) == ':')
                {
                    r.ReadByte();
                }

                var name = r.ReadString(64);
                if (name != tableName)
                {
                    continue;
                }

                var max = r.ReadUBitLong(16);
                var num = max > 0 ? r.ReadUBitLong(BitMath.Log2((int)max) + 1) : 0;
                Console.WriteLine(
                    $"  '{tableName}' ascii@{bit} type@{typeBit} max={max} declared={num}");
                found.Add((tableName, typeBit, bit));
            }
        }

        return found.OrderBy(t => t.TypeBit).ToList();
    }

    private static void ProbeMaxShift(byte[] payload, List<(string Name, int TypeBit, int NameBit)> tables)
    {
        foreach (var table in tables)
        {
            var r = new BitReader(payload);
            r.Seek(table.NameBit);
            r.ReadString();
            var afterName = r.BitsRead;
            var hits = new List<string>();
            for (var extra = 0; extra <= 24; extra++)
            {
                var probe = new BitReader(payload);
                probe.Seek(afterName + extra);
                var max = (int)probe.ReadUBitLong(16);
                if (max is 32 or 64 or 128 or 256 or 512 or 1024 or 2048 or 4096 or 8192 or 16384)
                {
                    var declared = (int)probe.ReadUBitLong(BitMath.Log2(max) + 1);
                    hits.Add($"extra={extra} max={max} declared={declared}");
                }
            }

            Console.WriteLine($"  {table.Name,-22} {(hits.Count == 0 ? "none" : string.Join("; ", hits))}");
        }
    }

    private static void DumpUserInfoSlice(byte[] payload, List<(string Name, int TypeBit, int NameBit)> tables)
    {
        var user = tables.FirstOrDefault(t => t.Name == "userinfo");
        if (user.Name is null)
        {
            Console.WriteLine("  userinfo not found");
            return;
        }

        var next = tables.FirstOrDefault(t => t.TypeBit > user.TypeBit);
        var end = next.Name is null ? payload.Length * 8 : next.TypeBit;
        Console.WriteLine($"  range {user.TypeBit} .. {end} ({end - user.TypeBit} bits) next={next.Name}");

        var r = new BitReader(payload);
        r.Seek(user.NameBit);
        r.ReadString();
        var afterName = r.BitsRead;
        var sliceBits = end - afterName;
        var slice = r.ReadBitsAsBytes(sliceBits);
        Console.WriteLine($"  after-name hex ({slice.Length} bytes): {Convert.ToHexString(slice[..Math.Min(64, slice.Length)])}");

        foreach (var extra in new[] { 0, 1, 2, 8, 16 })
        foreach (var maxGuess in new[] { 64, 128, 256, 4104 })
        {
            TryParseUserInfo(slice, extra, maxGuess, declaredHint: 96);
        }

        var lzOffset = IndexOf(slice, "LZSS"u8.ToArray());
        if (lzOffset >= 0)
        {
            var decompressed = Lzss.Decompress(slice.AsSpan(lzOffset));
            Console.WriteLine($"  LZSS at byte {lzOffset} of after-name slice: {(decompressed is null ? "fail" : decompressed.Length + " bytes")}");
            if (decompressed is not null)
            {
                var ascii = new string(decompressed.Select(b => b is >= 32 and < 127 ? (char)b : '.').ToArray());
                Console.WriteLine($"  decompressed ascii: {ascii[..Math.Min(400, ascii.Length)]}");
                DumpSteamFromBytes("decompressed", decompressed);
                TryParseEntriesFromBytes(decompressed, 128, 96);
                TryParseEntriesFromBytes(decompressed, 256, 96);
                TryParseEntriesFromBytes(decompressed, 4104, 96);
            }
        }
    }

    private static void TryParseUserInfo(byte[] afterName, int extraBits, int maxEntries, int declaredHint)
    {
        var r = new BitReader(afterName);
        r.SeekRelative(extraBits);
        var max = (int)r.ReadUBitLong(16);
        var declared = (int)r.ReadUBitLong(BitMath.Log2(maxEntries) + 1);
        _ = max;
        _ = declared;
        _ = declaredHint;
    }

    private static void TryParseEntriesFromBytes(byte[] data, int maxEntries, int declared)
    {
        foreach (var fixedSize in new[] { false, true })
        {
            var table = new StringTable
            {
                Name = "userinfo",
                MaxEntries = maxEntries,
                DeclaredEntries = declared,
                LengthIsVarInt = false,
                UserDataFixedSize = fixedSize,
                UserDataSize = fixedSize ? 256 : 0,
                UserDataSizeBits = fixedSize ? 8 * 256 : 0,
                Compressed = false,
            };
            var reader = new BitReader(data);
            var entries = StringTableParser.ReadEntries(ref reader, table, declared);
            if (entries is null)
            {
                continue;
            }

            var withData = entries.Count(e => e.UserData is { Length: > 0 } || !string.IsNullOrEmpty(e.Text));
            Console.WriteLine(
                $"  entries max={maxEntries} fixed={fixedSize} parsed={entries.Count} nonempty={withData} leftover={reader.BitsLeft}");
            foreach (var entry in entries.Take(8))
            {
                var text = entry.Text ?? "";
                var ud = entry.UserData ?? [];
                var ascii = new string(ud.Select(b => b is >= 32 and < 127 ? (char)b : '.').ToArray());
                Console.WriteLine($"    #{entry.Index} text='{text}' ud={ud.Length} '{ascii}'");
            }

            var last = entries.LastOrDefault();
            if (last is not null && entries.Count > 8)
            {
                var ud = last.UserData ?? [];
                var ascii = new string(ud.Select(b => b is >= 32 and < 127 ? (char)b : '.').ToArray());
                Console.WriteLine($"    ... #{last.Index} text='{last.Text}' ud={ud.Length} '{ascii}'");
            }
        }
    }

    private static void DumpPlayerInfoCandidates(byte[] payload)
    {
        var hits = FindBitAligned(payload, "STEAM_"u8.ToArray()).ToList();
        Console.WriteLine($"  {hits.Count} STEAM_ hits");
        var parsed = 0;
        var seen = new HashSet<string>();
        foreach (var (bit, _) in hits)
        {
            if (bit < 36 * 8)
            {
                continue;
            }

            var r = new BitReader(payload);
            r.Seek(bit - 36 * 8);
            var blob = r.ReadBytes(120);
            var player = PlayerDirectory.ParseUserInfo(new StringTableEntry(
                Index: parsed,
                Text: null,
                UserData: blob));
            if (player?.SteamId is null)
            {
                continue;
            }

            if (!seen.Add(player.SteamId))
            {
                continue;
            }

            parsed++;
            if (parsed <= 8)
            {
                Console.WriteLine(
                    $"  bit={bit} slotGuess={player.Slot} userid={player.UserId} " +
                    $"name='{player.Name}' {player.SteamId} {player.SteamId64}");
            }
        }

        Console.WriteLine($"  unique SteamIDs with player_info_t@-36: {seen.Count}");
        if (hits.Count > 0)
        {
            var nameBit = Math.Max(0, hits[0].Bit - 36 * 8);
            MeasureNameToGuid(payload, nameBit, "first STEAM_");
            DumpAsciiWindow(payload, hits[0].Bit, 240, "first STEAM_");
        }
    }

    private static void MeasureNameToGuid(byte[] payload, int nameBit, string name)
    {
        var r = new BitReader(payload);
        r.Seek(nameBit);
        var window = r.ReadBytes(200);
        var guidAt = IndexOf(window, "STEAM_"u8.ToArray());
        Console.WriteLine($"  {name} @bit {nameBit}: STEAM_ is {guidAt} bytes after name start");
        if (guidAt >= 4)
        {
            var userId = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(window.AsSpan(guidAt - 4, 4));
            Console.WriteLine($"    userID@{guidAt - 4}={userId}");
            if (nameBit >= 32)
            {
                var bits = new BitReader(payload);
                bits.Seek(nameBit - 32);
                var buf = new char[32];
                for (var i = 0; i < 32; i++)
                {
                    buf[i] = bits.ReadOneBit() != 0 ? '1' : '0';
                }

                Console.WriteLine($"    32 bits before name: {new string(buf)}");
                bits.Seek(nameBit - 14);
                Console.WriteLine($"    14-bit field immediately before name: {bits.ReadUBitLong(14)}");
            }
        }
    }

    private static void DumpAsciiWindow(byte[] payload, int centerBit, int bytesEachSide, string label)
    {
        var start = Math.Max(0, centerBit - bytesEachSide * 8);
        var r = new BitReader(payload);
        r.Seek(start);
        var data = r.ReadBytes(bytesEachSide * 2);
        var ascii = new string(data.Select(b => b is >= 32 and < 127 ? (char)b : '.').ToArray());
        Console.WriteLine($"  {label} bit {centerBit}:");
        Console.WriteLine($"    {ascii}");
    }

    private static void DumpSteamFromBytes(string label, byte[] data)
    {
        var text = System.Text.Encoding.ASCII.GetString(data);
        var matches = System.Text.RegularExpressions.Regex.Matches(text, @"STEAM_[0-5]:[0-1]:\d+");
        Console.WriteLine($"  {label} STEAM_={matches.Count}");
        foreach (System.Text.RegularExpressions.Match match in matches.Take(5))
        {
            Console.WriteLine($"    {match.Value}");
        }
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        var span = haystack.AsSpan();
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (span[i..].StartsWith(needle))
            {
                return i;
            }
        }

        return -1;
    }

    private static void TryFraming(byte[] payload, int startBit, int targetEnd)
    {
        var rows = new List<(int Dist, string Line)>();
        foreach (var lengthKind in new[] { "16", "17", "18", "19", "20", "21", "22", "24", "32", "varint", "ubitvar" })
        foreach (var flagsBeforeLength in new[] { false, true })
        foreach (var extraBits in new[] { 0, 1, 2, 3, 8 })
        {
            if (!TryReadCreateFrame(
                    payload,
                    startBit,
                    lengthKind,
                    flagsBeforeLength,
                    extraBits,
                    out _,
                    out var lengthBits,
                    out var endBit,
                    out var nextType,
                    out var nextName))
            {
                continue;
            }

            var dist = Math.Abs(endBit - targetEnd);
            var namePreview = nextName.Length > 24 ? nextName[..24] : nextName;
            rows.Add((dist,
                $"  dist={dist,-8} {lengthKind,-8} flagsBefore={flagsBeforeLength,-5} extra={extraBits} " +
                $"len={lengthBits,-8} end={endBit} next={nextType} '{namePreview}'"));
        }

        foreach (var row in rows.OrderBy(r => r.Dist).Take(12))
        {
            Console.WriteLine(row.Line);
        }
    }

    private static void DumpLzssBlobs(byte[] payload)
    {
        foreach (var (bit, _) in FindBitAligned(payload, "LZSS"u8.ToArray()))
        {
            var lz = new BitReader(payload);
            lz.Seek(bit);
            var blob = lz.ReadBytes(Math.Min(lz.BitsLeft / 8, 512 * 1024));
            var decompressed = Lzss.Decompress(blob);
            if (decompressed is null)
            {
                Console.WriteLine($"  @{bit} decomp-fail");
                continue;
            }

            var text = System.Text.Encoding.ASCII.GetString(decompressed);
            var steam = System.Text.RegularExpressions.Regex.Matches(text, @"STEAM_[0-5]:[0-1]:\d+");
            var markerHits = new List<string>();
            foreach (var marker in new[] { "\\name\\", "\\guid\\" })
            {
                if (text.Contains(marker, StringComparison.Ordinal))
                {
                    markerHits.Add(marker);
                }
            }

            Console.WriteLine(
                $"  @{bit} uncompressed={decompressed.Length,-7} STEAM_={steam.Count} markers={string.Join(",", markerHits)}");
            foreach (System.Text.RegularExpressions.Match match in steam.Take(2))
            {
                Console.WriteLine($"      {match.Value}");
            }
        }
    }

    private static bool TryReadCreateFrame(
        byte[] payload,
        int startBit,
        string lengthKind,
        bool flagsBeforeLength,
        int extraBits,
        out string name,
        out int lengthBits,
        out int endBit,
        out NetMessageType nextType,
        out string nextName)
    {
        name = "";
        lengthBits = 0;
        endBit = 0;
        nextType = NetMessageType.NetNop;
        nextName = "";

        var r = new BitReader(payload);
        r.Seek(startBit);
        if (r.ReadUBitLong(NetMessageLayout.TypeBits) != (uint)NetMessageType.SvcCreateStringTable)
        {
            return false;
        }

        if (r.PeekUBitLong(8) == ':')
        {
            r.ReadByte();
        }

        name = r.ReadString();
        var maxEntries = (int)r.ReadUBitLong(16);
        if (maxEntries <= 0 || r.IsOverflowed)
        {
            return false;
        }

        r.ReadUBitLong(BitMath.Log2(maxEntries) + 1);

        if (flagsBeforeLength && !ReadCreateFlags(ref r))
        {
            return false;
        }

        lengthBits = lengthKind switch
        {
            "varint" => (int)r.ReadVarInt32(),
            "ubitvar" => (int)r.ReadUBitVar(),
            _ => (int)r.ReadUBitLong(int.Parse(lengthKind)),
        };

        if (!flagsBeforeLength && !ReadCreateFlags(ref r))
        {
            return false;
        }

        for (var i = 0; i < extraBits; i++)
        {
            r.ReadOneBit();
        }

        if (r.IsOverflowed || lengthBits < 0 || lengthBits > r.BitsLeft)
        {
            return false;
        }

        r.SeekRelative(lengthBits);
        endBit = r.BitsRead;
        if (r.BitsLeft < 8)
        {
            return false;
        }

        nextType = (NetMessageType)r.ReadUBitLong(NetMessageLayout.TypeBits);
        if (nextType != NetMessageType.SvcCreateStringTable)
        {
            return true;
        }

        if (r.PeekUBitLong(8) == ':')
        {
            r.ReadByte();
        }

        nextName = r.ReadString(64);
        return !r.IsOverflowed;
    }

    private static bool ReadCreateFlags(ref BitReader r)
    {
        if (r.ReadOneBit() != 0)
        {
            r.ReadUBitLong(12);
            r.ReadUBitLong(4);
        }

        r.ReadOneBit();
        return !r.IsOverflowed;
    }

    private static bool LooksLikeTableName(string name) =>
        name.Length is >= 3 and <= 64 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    private static void DumpUserInfoNeighbourhood(byte[] payload)
    {
        var needle = "userinfo"u8.ToArray();
        foreach (var (bit, _) in FindBitAligned(payload, needle).Take(4))
        {
            var r = new BitReader(payload);
            r.Seek(bit);
            var raw = r.ReadBytes(48);
            var hex = Convert.ToHexString(raw);
            var ascii = new string(raw.Select(b => b is >= 32 and < 127 ? (char)b : '.').ToArray());
            Console.WriteLine($"  at bit {bit}");
            Console.WriteLine($"    hex   {hex}");
            Console.WriteLine($"    ascii {ascii}");

            var typeBit = bit - NetMessageLayout.TypeBits;
            if (typeBit >= 0)
            {
                var header = new BitReader(payload);
                header.Seek(typeBit);
                var type = header.ReadUBitLong(6);
                var name = header.ReadString(32);
                var max = header.ReadUBitLong(16);
                Console.WriteLine($"    if type@-{NetMessageLayout.TypeBits}: type={type} name='{name}' max={max}");
            }

            foreach (var lzssBit in new[] { bit + 168, 228299 })
            {
                if (lzssBit < 0 || lzssBit >= payload.Length * 8)
                {
                    continue;
                }

                var lz = new BitReader(payload);
                lz.Seek(lzssBit);
                if (lz.BitsLeft < 8 * 8)
                {
                    continue;
                }

                var magic = lz.ReadBytes(4);
                if (magic[0] != (byte)'L' || magic[1] != (byte)'Z')
                {
                    continue;
                }

                lz.Seek(lzssBit);
                var blob = lz.ReadBytes(Math.Min(lz.BitsLeft / 8, 256 * 1024));
                var decompressed = Lzss.Decompress(blob);
                Console.WriteLine(
                    $"    LZSS@{lzssBit}: {(decompressed is null ? "decomp-fail" : $"{decompressed.Length} bytes")}");
                if (decompressed is not null)
                {
                    var text = System.Text.Encoding.ASCII.GetString(decompressed);
                    var steam = System.Text.RegularExpressions.Regex.Matches(text, @"STEAM_[0-5]:[0-1]:\d+");
                    Console.WriteLine($"      STEAM_ strings: {steam.Count}");
                    foreach (System.Text.RegularExpressions.Match match in steam.Cast<System.Text.RegularExpressions.Match>().Take(3))
                    {
                        Console.WriteLine($"        {match.Value}");
                    }
                }

                break;
            }
        }
    }
}
