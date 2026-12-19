using GmodDemo.Cli;

namespace GmodDemo.Parser.Tests;

public class SoundScriptExportTests
{
    [Fact]
    public void Sound_scripts_registered_in_a_loop_are_exported_by_lower_case_name()
    {
        var scripts = PerpData.SoundScripts([
            ("lua/autorun/sh_gun_handling_sounds.lua", """
                AddCSLuaFile()
                local SNDLVL_NORM = 75
                local ups = util.PrecacheSound
                local sadd = sound.Add
                local PH_SND = {}
                PH_SND["ak47_MagOut"] = "weapons/ak47/ak47_magout.mp3"
                PH_SND["Dry_Rifle"] = {"weapons/empty_assault.wav", ")weapons/empty_assault_2.wav"}
                local tbl = {channel = CHAN_AUTO, volume = 1, level = SNDLVL_NORM, pitchstart = 100, pitchend = 100}
                for k, v in pairs(PH_SND) do
                    tbl.name = k
                    tbl.sound = v
                    sadd(tbl)
                end
                """),
            ("gamemodes/darkrp/gamemode/modules/core/sh_sounds.lua", """
                sound.Add({name = "Weapof_M4A1.Magin", channel = CHAN_ITEM, volume = {0.5, 0.7},
                    level = 65, sound = "weapons/ar_m4a1/m4_magin.mp3"})
                UndefinedHelper()
                sound.Add({name = "NeverReached", sound = "x.wav"})
                """),
        ])["scripts"]!.AsObject();

        Assert.Equal("weapons/ak47/ak47_magout.mp3", scripts["ak47_magout"]!["files"]![0]!.GetValue<string>());
        var dry = scripts["dry_rifle"]!["files"]!.AsArray();
        Assert.Equal(2, dry.Count);
        Assert.Equal("weapons/empty_assault_2.wav", dry[1]!.GetValue<string>());
        Assert.Equal(75, scripts["dry_rifle"]!["level"]!.GetValue<long>());
        // A file that fails part-way keeps the sounds it added first; volume ranges average.
        Assert.Equal(65, scripts["weapof_m4a1.magin"]!["level"]!.GetValue<long>());
        Assert.Equal(0.6, scripts["weapof_m4a1.magin"]!["volume"]!.GetValue<double>(), 3);
        Assert.False(scripts.ContainsKey("neverreached"));
    }
}
