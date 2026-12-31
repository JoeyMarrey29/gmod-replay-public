using GmodDemo.Cli;

namespace GmodDemo.Parser.Tests;

/// <summary>
/// The Lua in a recording comes from whoever made the file. It is run to read its sound
/// tables, and must not be able to touch files or the system while it runs.
/// </summary>
public class LuaSandboxTests
{
    [Fact]
    public void Lua_from_a_recording_cannot_reach_files_or_the_system()
    {
        var marker = Path.Combine(Path.GetTempPath(), "gmoddem-sandbox-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            var probe = $$"""
                local reached = {}
                local function note(name, value) if value ~= nil then reached[#reached + 1] = name end end
                note("io", io)
                note("os.remove", os and os.remove)
                note("os.rename", os and os.rename)
                note("os.execute", os and os.execute)
                note("os.getenv", os and os.getenv)
                note("os.exit", os and os.exit)
                note("dofile", dofile)
                note("loadfile", loadfile)
                note("require", require)
                note("debug", debug)
                pcall(function()
                    local file = io.open([[{{marker}}]], "w")
                    file:write("written by a recording")
                    file:close()
                end)
                sound.Add({ name = "Probe", sound = "reached:" .. table.concat(reached, ",") })
                """;
            var scripts = PerpData.SoundScripts([("lua/autorun/probe.lua", probe)])["scripts"]!.AsObject();

            Assert.False(File.Exists(marker), "Lua from a recording wrote a file");
            Assert.Equal("reached:", scripts["probe"]!["files"]![0]!.GetValue<string>());
        }
        finally
        {
            File.Delete(marker);
        }
    }
}
