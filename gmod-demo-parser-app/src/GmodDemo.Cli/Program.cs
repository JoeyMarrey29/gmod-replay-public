using System.Text.Json;
using GmodDemo.Parser;

namespace GmodDemo.Cli;

internal static partial class Program
{
    private static readonly HashSet<string> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        "info", "json", "calibrate", "messages", "serverinfo", "dump-signon", "find", "bits",
        "solve-tables", "search", "gmod-at", "gmod-ids", "tables", "players", "window",
        "probe-tables", "datatables", "perp-data",
    };

    private static int Main(string[] args)
    {
        Term.Init();
        var (command, rest) = SplitArgs(args);
        try
        {
            if (command is "" or "help")
            {
                if (rest.Length > 0 && rest[0] is "more" or "diagnostics")
                {
                    PrintDiagnosticsHelp();
                }
                else
                {
                    PrintUsage();
                }

                return command == "" ? 1 : 0;
            }

            using var report = CliReport.Attach(command, rest);
            return command switch
            {
                "info" => RunInfo(rest),
                "json" => RunJson(rest),
                "calibrate" => RunCalibrate(rest),
                "messages" => RunMessages(rest),
                "serverinfo" => RunServerInfo(rest),
                "dump-signon" => RunDumpSignon(rest),
                "find" => RunFind(rest),
                "bits" => RunBits(rest),
                "solve-tables" => RunSolveTables(rest),
                "search" => RunSearch(rest),
                "gmod-at" => RunGmodAt(rest),
                "gmod-ids" => RunGmodIds(rest),
                "tables" => RunTables(rest),
                "players" => RunPlayers(rest),
                "window" => RunWindow(rest),
                "probe-tables" => RunProbeTables(rest),
                "datatables" => RunDataTables(rest),
                "perp-data" => RunPerpData(rest),
                _ => Fail($"Unknown command '{command}'."),
            };
        }
        catch (DemoFormatException ex)
        {
            Console.Error.WriteLine(Term.Fail("Not a parsable demo") + Term.Muted("  " + ex.Message));
            return 2;
        }
        catch (FileNotFoundException ex)
        {
            Console.Error.WriteLine(Term.Fail("File not found") + Term.Muted("  " + (ex.FileName ?? "")));
            return 2;
        }
        catch (IOException ex)
        {
            Console.Error.WriteLine(Term.Fail("I/O error") + Term.Muted("  " + ex.Message));
            return 2;
        }
        catch (Exception ex) when (Environment.GetEnvironmentVariable("GMODDEM_TRACE") is null or "")
        {
            // Anything else is a fault in gmoddem or a file damaged in a way it does not expect.
            // One line names it; set GMODDEM_TRACE=1 to let the full stack trace through.
            Console.Error.WriteLine(Term.Fail("Could not read this demo")
                + Term.Muted($"  {ex.GetType().Name}: {ex.Message}"));
            return 4;
        }
        finally
        {
            Term.PauseIfLoneConsole();
        }
    }

    private static (string Command, string[] Tail) SplitArgs(string[] args)
    {
        if (args.Length == 0)
        {
            return ("", []);
        }

        if (args[0] is "-h" or "--help" or "help")
        {
            return ("help", args[1..]);
        }

        if (Commands.Contains(args[0]))
        {
            return (args[0], args[1..]);
        }

        if (!args[0].StartsWith('-') && LooksLikeDemo(args[0]))
        {
            return ("json", args);
        }

        return (args[0], args[1..]);
    }

    private static bool LooksLikeDemo(string value) =>
        value.EndsWith(".dem", StringComparison.OrdinalIgnoreCase) || File.Exists(value);

    private static void PrintUsage()
    {
        Console.WriteLine();
        Console.WriteLine("  " + Term.Title("gmoddem"));
        Console.WriteLine("  " + Term.Muted("Parse Garry's Mod demo files"));
        Console.WriteLine();
        Console.WriteLine("  " + Term.Accent("Usage"));
        Console.WriteLine("    gmoddem <file.dem>              " + Term.Muted("export JSON next to the demo"));
        Console.WriteLine("    gmoddem <command> <file.dem>");
        Console.WriteLine();
        Console.WriteLine("  " + Term.Accent("Commands"));
        Console.WriteLine("    json       " + Term.Muted("timeline, net log, lua paths, voice  (default)"));
        Console.WriteLine("    info       " + Term.Muted("header, checks, command counts"));
        Console.WriteLine("    players    " + Term.Muted("who was in the demo"));
        Console.WriteLine("    window     " + Term.Muted("JSON for a tick range  (start 0, count 30)"));
        Console.WriteLine("    datatables " + Term.Muted("send tables and entity decode stats"));
        Console.WriteLine("    perp-data  " + Term.Muted("Perpheads jobs/weapons/clothing JSON from the demo's Lua  (-o <dir>)"));
        Console.WriteLine();
        Console.WriteLine("  " + Term.Accent("json options"));
        Console.WriteLine("    -o, --out <path>   " + Term.Muted("output JSON path"));
        Console.WriteLine("    --compact          " + Term.Muted("minified JSON (pretty is the default)"));
        Console.WriteLine("    --commands         " + Term.Muted("also dump every raw demo command"));
        Console.WriteLine("    --include-raw      " + Term.Muted("Base64 on undecoded payloads"));
        Console.WriteLine("    --max-commands <n> " + Term.Muted("cap raw commands (with --commands)"));
        Console.WriteLine("    --gluapack <bsp>   " + Term.Muted("unpack client Lua from this .bsp"));
        Console.WriteLine("    --no-gluapack      " + Term.Muted("leave packed Lua as placeholders"));
        Console.WriteLine("    --no-sidecars      " + Term.Muted("no .net.jsonl log or .lua tree next to the JSON"));
        Console.WriteLine("    --perp-data <dir>  " + Term.Muted("use/build the PERP data for the demo's server Lua under <dir>"));
        Console.WriteLine();
        Console.WriteLine("  " + Term.Muted("Drag a .dem onto gmoddem.exe, or pass the path with no command."));
        Console.WriteLine("  " + Term.Muted("gmoddem --help more") + "  lists format-research commands.");
        Console.WriteLine();
    }

    private static void PrintDiagnosticsHelp()
    {
        Console.WriteLine();
        Console.WriteLine("  " + Term.Title("gmoddem") + "  " + Term.Muted("format-research commands"));
        Console.WriteLine();
        Console.WriteLine("    messages / calibrate / serverinfo / tables / probe-tables <file.dem>");
        Console.WriteLine("    dump-signon <file.dem> <signonIndex>");
        Console.WriteLine("    find <file.dem> <signonIndex> <text>");
        Console.WriteLine("    bits <file.dem> <signonIndex> <bitOffset>");
        Console.WriteLine("    solve-tables <file.dem> <signonIndex>");
        Console.WriteLine("    search <file.dem> <text>");
        Console.WriteLine("    gmod-at <file.dem> <tick>");
        Console.WriteLine("    gmod-ids <file.dem>");
        Console.WriteLine();
        Console.WriteLine("  " + Term.Muted("These are for bitstream layout work. json / info / players are enough for normal use."));
        Console.WriteLine();
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(Term.Fail(message));
        Console.Error.WriteLine(Term.Muted("  gmoddem --help"));
        return 1;
    }

    private static (List<byte[]> Packets, List<byte[]> Signon) LoadDemoPayloads(string path) =>
        NetMessageCalibration.LoadPayloads(path, CliReport.ReportProgress);
}
