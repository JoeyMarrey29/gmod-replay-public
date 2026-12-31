using System.Text.Json;
using GmodDemo.Parser;

namespace GmodDemo.Cli;

internal static partial class Program
{
    private static int RunJson(string[] args)
    {
        if (args.Length == 0)
        {
            return Fail("json requires a file path.");
        }

        var path = args[0];
        string? outputPath = null;
        var includeCommands = false;
        var includeRaw = false;
        var indent = true;
        var maxCommands = int.MaxValue;
        string? gluapackPath = null;
        var skipGluapack = false;
        string? perpDataRoot = null;
        var sidecars = true;

        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-o" or "--out":
                    if (++i >= args.Length)
                    {
                        return Fail("--out requires a path.");
                    }

                    outputPath = args[i];
                    break;

                case "--commands":
                    includeCommands = true;
                    break;

                case "--no-commands":
                    includeCommands = false;
                    break;

                case "--include-raw":
                    includeRaw = true;
                    break;

                case "--indent":
                    indent = true;
                    break;

                case "--compact":
                    indent = false;
                    break;

                case "--max-commands":
                    if (++i >= args.Length || !int.TryParse(args[i], out maxCommands) || maxCommands < 0)
                    {
                        return Fail("--max-commands requires a non-negative integer.");
                    }

                    break;

                case "--gluapack":
                    if (++i >= args.Length)
                    {
                        return Fail("--gluapack requires a .bsp path.");
                    }

                    gluapackPath = args[i];
                    break;

                case "--no-gluapack":
                    skipGluapack = true;
                    break;

                case "--no-sidecars":
                    sidecars = false;
                    break;

                case "--perp-data":
                    if (++i >= args.Length)
                    {
                        return Fail("--perp-data requires a cache directory.");
                    }

                    perpDataRoot = args[i];
                    break;

                case "--full-bodies":
                    NetMessageLog.MaxBodyBytes = int.MaxValue;
                    break;

                default:
                    return Fail($"Unknown option '{args[i]}'.");
            }
        }

        outputPath ??= CliReport.Current?.OutputPath ?? Path.ChangeExtension(Path.GetFullPath(path), ".json");

        using var file = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        // The document is written to disk on another thread while the export goes on; it is
        // complete once this method returns and the stream is disposed.
        using var output = new BackgroundWriteStream(file);
        using var reader = DemoReader.Open(path);
        var exporter = new JsonExporter(includeCommands, includeRaw, maxCommands, indent);
        var summary = exporter.Write(
            output,
            reader,
            new FileInfo(path).Length,
            CliReport.ReportProgress,
            outputPath,
            choosePackFile: (pack, demoDir) => ChooseGluapack(pack, demoDir, gluapackPath, skipGluapack),
            afterWalk: perpDataRoot is null ? null : events => WritePerpDataPointer(events, path, outputPath, perpDataRoot),
            sidecars: sidecars);
        if (summary.TailRecovery is { } recovery)
        {
            Console.Error.WriteLine("DEMO_TAIL_RECOVERED: " + recovery.Message);
        }

        RegisterJsonSidecars(outputPath);

        return summary.Errors.Count > 0 ? 3 : 0;
    }

    // Writes <output>.perp.txt: line 1 is the data folder matching the demo's server Lua (empty
    // when there is none), line 2 says why. A failure here never fails the demo export.
    private static void WritePerpDataPointer(EventCollector events, string demo, string outputPath, string cacheRoot)
    {
        string? dir;
        string note;
        try
        {
            dir = PerpData.EnsureCached(events, demo, Path.GetFullPath(cacheRoot), out note);
        }
        catch (Exception error)
        {
            dir = null;
            note = "failed: " + error.Message;
        }

        Console.WriteLine("perp-data: " + note);
        File.WriteAllText(
            Path.ChangeExtension(outputPath, ".perp.txt"),
            (dir ?? "") + "\n" + note + "\n",
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static string? ChooseGluapack(Gluapack pack, string? demoDirectory, string? forcedPath, bool skip)
    {
        CliReport.Current?.EndBar();

        if (skip)
        {
            Console.WriteLine();
            Console.WriteLine("  " + Term.Warn("gluapack") + "  " + Term.Muted("skipped. Lua files stay as placeholders (return gluapack())."));
            pack.MarkSkipped();
            return null;
        }

        if (forcedPath is { Length: > 0 })
        {
            if (File.Exists(forcedPath))
            {
                return Path.GetFullPath(forcedPath);
            }

            Console.WriteLine();
            Console.WriteLine("  " + Term.Fail("gluapack file not found") + Term.Muted("  " + forcedPath));
            Console.WriteLine("  " + Term.Muted("Lua files stay as placeholders (return gluapack())."));
            pack.MarkSkipped();
            return null;
        }

        if (Console.IsInputRedirected)
        {
            Console.WriteLine();
            Console.WriteLine("  " + Term.Warn("gluapack") + "  " + Term.Muted("no prompt (input redirected). Lua files stay as placeholders."));
            pack.MarkSkipped();
            return null;
        }

        var suggested = pack.SuggestPackPath(demoDirectory);
        Console.WriteLine();
        Console.WriteLine("  " + Term.Title("gluapack"));
        Console.WriteLine("  " + Term.Muted("This demo packed client Lua into a CDN .bsp. It is not inside the .dem."));
        Console.WriteLine();
        if (suggested is not null)
        {
            Console.WriteLine("  " + Term.Muted("found in the usual Steam GMod download folder:"));
            Console.WriteLine("    " + suggested);
            Console.WriteLine();
            Console.WriteLine("    y       use that file");
            Console.WriteLine("    n       skip; lua stays as return gluapack() placeholders");
            Console.WriteLine("    <path>  a different .bsp");
        }
        else
        {
            Console.WriteLine("  " + Term.Muted("no pack in the usual Steam GMod download folder."));
            Console.WriteLine();
            Console.WriteLine("    n       skip; lua stays as return gluapack() placeholders");
            Console.WriteLine("    <path>  path to the .bsp");
        }

        Console.WriteLine();
        while (true)
        {
            Console.Write("  > ");
            var line = Console.ReadLine();
            if (line is null)
            {
                pack.MarkSkipped();
                return null;
            }

            var text = line.Trim().Trim('"');
            if (text is "n" or "N" or "no" or "skip")
            {
                Console.WriteLine("  " + Term.Muted("skipped. Lua files stay as placeholders (return gluapack())."));
                pack.MarkSkipped();
                return null;
            }

            if (suggested is not null && text is "y" or "Y" or "yes")
            {
                return suggested;
            }

            if (text.Length > 0 && File.Exists(text))
            {
                return Path.GetFullPath(text);
            }

            if (text.Length > 0)
            {
                Console.WriteLine("  " + Term.Fail("not a file") + Term.Muted("  " + text));
            }
        }
    }

    private static void RegisterJsonSidecars(string jsonPath)
    {
        var report = CliReport.Current;
        if (report is null)
        {
            return;
        }

        report.AddOutput(jsonPath);
        var dir = Path.GetDirectoryName(Path.GetFullPath(jsonPath));
        var stem = Path.GetFileNameWithoutExtension(jsonPath);
        if (dir is not { Length: > 0 } || stem is not { Length: > 0 })
        {
            return;
        }

        var net = Path.Combine(dir, stem + ".net.jsonl");
        var lua = Path.Combine(dir, stem + ".lua");
        var audio = Path.Combine(dir, stem + ".audio");
        if (File.Exists(net))
        {
            report.AddOutput(net);
        }

        if (Directory.Exists(lua))
        {
            report.AddOutput(lua);
        }

        if (Directory.Exists(audio))
        {
            report.AddOutput(audio);
        }
    }
}
