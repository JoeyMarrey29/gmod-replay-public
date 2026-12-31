using System.Text.Json;
using GmodDemo.Parser;

namespace GmodDemo.Cli;

internal static partial class Program
{
    private static int RunInfo(string[] args)
    {
        if (args.Length != 1)
        {
            return Fail("info requires exactly one file path.");
        }

        var summary = DemoSummary.FromFile(args[0], CliReport.ReportProgress);

        var header = summary.Header;
        Term.Heading("Header");
        Term.Kv("file", Path.GetFullPath(args[0]));
        Term.Kv("magic", $"{header.Magic} ({header.Variant})");
        Term.Kv("demo protocol", header.DemoProtocol.ToString());
        Term.Kv("network protocol", header.NetworkProtocol.ToString());
        Term.Kv("server", header.ServerName);
        Term.Kv("client", header.ClientName);
        Term.Kv("map", header.MapName);
        Term.Kv("game directory", header.GameDirectory);
        Term.Kv("playback time", $"{header.PlaybackTime:F3} s");
        Term.Kv("playback ticks", header.PlaybackTicks.ToString());
        Term.Kv("playback frames", header.PlaybackFrames.ToString());
        Term.Kv("signon length", header.SignonLength.ToString());
        Term.Kv("tick rate", header.TickRate is { } rate ? $"{rate:F2}/s" : "unknown");

        Term.Heading("Summary");
        Term.Kv("commands", summary.TotalCommands.ToString());
        Term.Kv("tick range", $"{summary.FirstTick} .. {summary.LastTick}");
        Term.Kv(
            "last content tick",
            summary.LastContentTick.ToString()
            + (summary.ContentTickCoverage is { } coverage ? $" ({coverage:P1} of declared range)" : ""));
        Term.Kv("saw dem_stop", summary.SawStopCommand.ToString());
        Term.Kv("end offset", summary.EndOffset.ToString());
        Term.Kv("file length", summary.FileLength.ToString());
        Term.Kv("trailing bytes", summary.TrailingBytes.ToString());
        Term.Kv("max packet payload", summary.MaxPacketPayloadBytes.ToString());
        Term.Kv("parsed cleanly", summary.ParsedCleanly.ToString());

        Term.Heading("Checks");
        WriteCheck("playback_frames == dem_packet count", summary.PlaybackFramesMatchPacketCount);
        WriteCheck("playback_ticks == final tick", summary.PlaybackTicksMatchLastTick);
        WriteCheck($"signon_length == signon region ({summary.SignonRegionLength})", summary.SignonLengthMatches);

        Term.Heading("Commands");
        foreach (var type in summary.CommandCounts.Keys.OrderBy(t => (byte)t))
        {
            var count = summary.CommandCounts[type];
            var bytes = summary.PayloadBytes.GetValueOrDefault(type);
            Console.WriteLine($"  {Term.Muted(type.ToString().PadRight(13))}  {count,-8}  {Term.Muted(bytes + " B")}");
        }

        if (summary.StringTablesLikelyTruncated)
        {
            Console.WriteLine();
            Console.WriteLine(Term.Warn($"  string tables are exactly {DemoSummary.StringTablesTruncationSize} bytes — treat as truncated"));
        }

        if (summary.TailRecovery is { } recovery)
        {
            Console.WriteLine();
            Console.WriteLine(Term.Warn("  recovered incomplete demo tail"));
            Console.WriteLine("  " + Term.Muted(recovery.Message));
        }

        if (summary.Errors.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine(Term.Fail($"  errors ({summary.Errors.Count})"));
            foreach (var error in summary.Errors)
            {
                Console.WriteLine($"  {Term.Muted(error.ToString())}");
            }

            return 3;
        }

        return 0;
    }

    private static void WriteCheck(string label, bool ok)
    {
        var mark = ok
            ? Term.Ok(Term.Unicode ? "✓" : "ok")
            : Term.Fail(Term.Unicode ? "✗" : "FAIL");
        Console.WriteLine($"  {mark}  {label}");
    }

    /// <summary>
    /// Decodes the first signon packet field by field. The string fields act as their own check:
    /// if the map and game directory come out matching the demo header, the layout is right.
    /// </summary>
    private static int RunServerInfo(string[] args)
    {
        if (args.Length != 1)
        {
            return Fail("serverinfo requires exactly one file path.");
        }

        var (_, signon) = LoadDemoPayloads(args[0]);
        if (signon.Count == 0)
        {
            return Fail("No signon packets found.");
        }

        var payload = signon[0];
        var r = new BitReader(payload);
        Console.WriteLine($"signon[0]: {payload.Length} bytes = {r.TotalBits} bits");
        Console.WriteLine();

        while (r.BitsLeft >= 8)
        {
            var type = (NetMessageType)r.ReadUBitLong(NetMessageLayout.TypeBits);
            Console.WriteLine($"--- {type} (at bit {r.BitsRead - 6})");

            if (type == NetMessageType.SvcPrint)
            {
                Console.WriteLine($"    text: {r.ReadString().TrimEnd('\n')}");
                continue;
            }

            if (type != NetMessageType.SvcServerInfo)
            {
                Console.WriteLine("    (stopping: expected ServerInfo here)");
                break;
            }

            Console.WriteLine($"    protocol      : {r.ReadUBitLong(16)}");
            Console.WriteLine($"    serverCount   : {r.ReadUBitLong(32)}");
            Console.WriteLine($"    isHLTV        : {r.ReadOneBit()}");
            Console.WriteLine($"    isDedicated   : {r.ReadOneBit()}");
            Console.WriteLine($"    clientCRC     : 0x{r.ReadUBitLong(32):X8}");
            Console.WriteLine($"    maxClasses    : {r.ReadUBitLong(16)}");
            Console.WriteLine($"    mapMD5        : {Convert.ToHexString(r.ReadBytes(16))}");
            Console.WriteLine($"    playerSlot    : {r.ReadByte()}");
            Console.WriteLine($"    maxClients    : {r.ReadByte()}");
            Console.WriteLine($"    tickInterval  : {r.ReadFloat()}");
            Console.WriteLine($"    os            : {(char)r.ReadByte()}");
            Console.WriteLine($"    gameDir       : {r.ReadString()}");
            Console.WriteLine($"    mapName       : {r.ReadString()}");
            Console.WriteLine($"    skyName       : {r.ReadString()}");
            Console.WriteLine($"    hostName      : {r.ReadString()}");
            Console.WriteLine($"    [bits left after stock layout: {r.BitsLeft}]");

            // Anything beyond this point is a Garry's Mod addition; show what follows so the
            // extra fields can be identified rather than guessed.
            Console.WriteLine($"    next string   : {r.ReadString()}");
            Console.WriteLine($"    [bits left: {r.BitsLeft}]");
            Console.WriteLine($"    next string   : {r.ReadString()}");
            Console.WriteLine($"    [bits left: {r.BitsLeft}]");

            var tail = r.BitsLeft;
            Console.Write("    trailing bits : ");
            for (var i = 0; i < tail; i++)
            {
                Console.Write(r.ReadOneBit());
            }

            Console.WriteLine();
            break;
        }

        return 0;
    }

    private static int RunPlayers(string[] args)
    {
        if (args.Length != 1)
        {
            return Fail("players requires a file path.");
        }

        var players = PlayerDirectory.FromDemo(args[0], CliReport.ReportProgress).Snapshot();
        Term.Heading("Players");
        Console.WriteLine("  " + Term.Muted($"{"id",4} {"slot",6} {"ent",6} {"userid",8} {"steamid64",20}  name"));
        using var reader = DemoReader.Open(args[0]);
        var recorderName = reader.Header.ClientName;
        foreach (var player in players)
        {
            var line =
                $"{player.Id,4} {(player.Slot >= 0 ? player.Slot.ToString() : "-"),6} " +
                $"{(player.Slot >= 0 ? player.Entity.ToString() : "-"),6} {player.UserId?.ToString() ?? "-",8} " +
                $"{player.SteamId64 ?? "-",20}  {player.Name ?? ""}";
            var isRecorder = recorderName.Length > 0
                && string.Equals(player.Name, recorderName, StringComparison.Ordinal);
            Console.WriteLine(isRecorder ? Term.Accent("  " + line) : "  " + line);
        }

        Console.WriteLine();
        Term.Kv("identified", $"{players.Count} in userinfo");
        var recorder = players.FirstOrDefault(p =>
            recorderName.Length > 0
            && string.Equals(p.Name, recorderName, StringComparison.Ordinal));
        if (recorder is not null)
        {
            Term.Kv(
                "recorder",
                $"{recorderName}  steamid={recorder.SteamId} steamid64={recorder.SteamId64}"
                + (recorder.Slot >= 0 ? $"  slot={recorder.Slot} entity={recorder.Entity}" : ""));
        }

        return players.Count == 0 ? 1 : 0;
    }

    /// <summary>
    /// Inventories the network messages present in a demo without interpreting their contents.
    /// </summary>
    private static int RunMessages(string[] args)
    {
        if (args.Length != 1)
        {
            return Fail("messages requires exactly one file path.");
        }

        var (packets, signon) = LoadDemoPayloads(args[0]);
        var walker = new NetMessageWalker();

        var counts = new Dictionary<NetMessageType, int>();
        var bits = new Dictionary<NetMessageType, long>();
        var failed = 0;

        foreach (var payload in packets)
        {
            var result = walker.Walk(payload);
            if (result.Status != PacketWalkStatus.Clean)
            {
                failed++;
            }

            foreach (var message in result.Messages)
            {
                counts[message.Type] = counts.GetValueOrDefault(message.Type) + 1;
                bits[message.Type] = bits.GetValueOrDefault(message.Type) + message.LengthBits;
            }
        }

        Console.WriteLine($"Gameplay packets   : {packets.Count} ({failed} failed to parse)");
        Console.WriteLine();
        Console.WriteLine($"{"message",-28} {"count",10} {"payload KiB",14}");
        foreach (var (type, count) in counts.OrderByDescending(kv => kv.Value))
        {
            Console.WriteLine($"{type,-28} {count,10} {bits[type] / 8192.0,14:F1}");
        }

        Console.WriteLine();
        Console.WriteLine("Signon packets (message sequence until first failure):");
        for (var i = 0; i < signon.Count; i++)
        {
            var result = walker.Walk(signon[i]);
            var summary = string.Join(", ", result.Messages
                .GroupBy(m => m.Type)
                .Select(g => g.Count() > 1 ? $"{g.Key}x{g.Count()}" : g.Key.ToString()));

            Console.WriteLine($"  [{i}] {signon[i].Length,8} bytes  {result.Status}"
                + (result.FailedAt is { } f ? $" at {f}" : string.Empty));
            Console.WriteLine($"      {summary}");
        }

        return 0;
    }

    /// <summary>
    /// Scores competing bit-width candidates against a real demo. Used to settle field widths
    /// that community sources report inconsistently.
    /// </summary>
    private static int RunCalibrate(string[] args)
    {
        if (args.Length != 1)
        {
            return Fail("calibrate requires exactly one file path.");
        }

        Console.WriteLine("Loading packet payloads...");
        var (packets, signon) = LoadDemoPayloads(args[0]);
        Console.WriteLine($"  {packets.Count} gameplay packets, {signon.Count} signon packets");
        Console.WriteLine();

        var scores = NetMessageCalibration.Run(packets, signon)
            .OrderByDescending(s => s.PacketCleanRate)
            .ThenByDescending(s => s.SignonCleanRate)
            .ToList();

        Console.WriteLine($"{"candidate",-52} {"packets",10} {"signon",11}");
        foreach (var score in scores)
        {
            Console.WriteLine(
                $"{score.Candidate,-52} {score.PacketCleanRate,10:P2} {score.SignonCleanRate,11:P2}");
        }

        Console.WriteLine();
        Console.WriteLine("svc_CreateStringTable payload length encoding (scored on signon):");
        Console.WriteLine($"  {"encoding",-12} {"signon clean",14} {"tables found",14}");
        foreach (var (width, clean, tables) in NetMessageCalibration.CalibrateStringTables(signon))
        {
            var label = width == 0 ? "varint" : $"{width} bits";
            Console.WriteLine($"  {label,-12} {clean + "/" + signon.Count,14} {tables,14}");
        }

        Console.WriteLine();
        var best = scores[0];
        Console.WriteLine($"Best: {best.Candidate}");
        Console.WriteLine($"  gameplay packets clean: {best.PacketsClean}/{best.PacketsTotal} ({best.PacketCleanRate:P3})");
        Console.WriteLine($"  signon packets clean  : {best.SignonClean}/{best.SignonTotal}");

        if (best.FailuresByType.Count > 0)
        {
            Console.WriteLine("  first-failure message types:");
            foreach (var (type, count) in best.FailuresByType.OrderByDescending(kv => kv.Value))
            {
                Console.WriteLine($"    {type,-28} {count}");
            }
        }

        return 0;
    }
}
