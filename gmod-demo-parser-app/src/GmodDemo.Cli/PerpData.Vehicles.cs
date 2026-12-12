using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GmodDemo.Parser;
using MoonSharp.Interpreter;

namespace GmodDemo.Cli;

internal static partial class PerpData
{
    public static JsonObject VehiclePlates(IReadOnlyList<(string Path, string Text)> files)
    {
        var script = new Script(CoreModules.Preset_SoftSandbox);
        script.DoString("""
            CLIENT = false
            SERVER = false
            GM = {}
            vehicles = {}
            function Vector(x,y,z) return {x,y,z} end
            function Angle(x,y,z) return {x,y,z} end
            function Color(r,g,b,a) return {r,g,b,a or 255} end
            function Sound(s) return s end
            function T(s) return s end
            function CreateVehicleSound() end
            function AddCSLuaFile() end
            PoliceWhitelist = {}
            MedicJob = {}
            FirefighterJob = {}
            DeliveryDriverJob = {}
            SIRENCOLORS = {
                red = Color(247, 68, 79), white = Color(200, 200, 200), blue = Color(20, 155, 255),
                yellow = Color(255, 235, 50), amber = Color(255, 175, 10), green = Color(70, 255, 100),
            }
            SIRENANGLES = { OMNI = 0, FORWARD = "forward", BACKWARD = "backward", RIGHT = "right", LEFT = "left" }
            function table.shallow_copy(t)
                local out = {}; for k,v in pairs(t) do out[k] = v end; return out
            end
            function table.Copy(t)
                if type(t) ~= "table" then return t end
                local out = {}; for k,v in pairs(t) do out[k] = table.Copy(v) end; return out
            end
            function table.RemoveByValue(t,value)
                for i = #t,1,-1 do if t[i] == value then table.remove(t,i) end end
            end
            function GM:RegisterVehicle(v)
                assert(type(v.ID) == "string", "Vehicle has no ID")
                if not vehicles[v.ID] then
                    local copy = table.Copy(v)
                    copy.LicensePlates = copy.LicensePlates or
                        (copy.LicensePlate and {copy.LicensePlate}) or {}
                    vehicles[v.ID] = copy
                end
            end
            """, codeFriendlyName: "vehicle plate export environment");
        foreach (var file in files.Where(f => !Gluapack.IsStub(f.Text)
            && Regex.IsMatch(f.Text, @"\bGM:RegisterVehicle\(\s*(?:CIV_)?VEHICLE\s*\)"))
            .OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            try
            {
                script.DoString(Glua(file.Text), codeFriendlyName: file.Path);
            }
            catch (InterpreterException error)
            {
                throw new InvalidDataException($"Cannot export vehicle plates from {file.Path}: {error.DecoratedMessage}", error);
            }
        }
        var exported = script.DoString("""
            local out = {}
            for id,v in pairs(vehicles) do
                if #v.LicensePlates > 0 then
                    local placements, kits = {}, {}
                    for _,p in ipairs(v.LicensePlates) do
                        placements[#placements+1] = {pos=p.Pos, ang=p.Ang}
                    end
                    for _,kit in ipairs(v.CustomBodyGroup or {}) do
                        kits[#kits+1] = {groups=kit.Groups,
                            plate=kit.LicensePlate and {pos=kit.LicensePlate.Pos, ang=kit.LicensePlate.Ang}}
                    end
                    out[#out+1] = {id=id, placements=placements, kits=kits}
                end
            end
            table.sort(out, function(a,b) return a.id < b.id end)
            return out
            """, codeFriendlyName: "vehicle plate placements");
        // Emergency lamps, light bars and siren sounds, as cl_vehicle_lights draws and plays them.
        var sirens = script.DoString("""
            local out = {}
            for id,v in pairs(vehicles) do
                if v.TestSirens or v.LightBarOffsets or v.SirenNoise then
                    local entry = {id=id}
                    local lights = {}
                    for _,l in ipairs(v.TestSirens or {}) do
                        local angle = l.sirenangle or {}
                        if l.col and l.pos and l.pattern and #l.pos > 0 and #l.pattern > 0 then
                            lights[#lights+1] = {col=l.col, pos=l.pos, pattern=l.pattern, size=l.size or 40,
                                squish=l.sizesquish, dir=type(angle[1]) == "string" and angle[1] or nil,
                                mask=type(l.mask) == "string" and l.mask or nil,
                                cast=type(l.castLight) == "number" and l.castLight or nil,
                                cone=type(angle[2]) == "number" and angle[2] or nil}
                        end
                    end
                    if #lights > 0 then entry.lights = lights end
                    if v.LightBarOffsets and #v.LightBarOffsets > 0 then
                        entry.bars = #v.LightBarOffsets
                        if v.LightBarColors and #v.LightBarColors >= 2 then entry.barColors = v.LightBarColors end
                    end
                    if type(v.SirenNoise) == "string" then entry.noise = v.SirenNoise end
                    if type(v.SirenNoise_Alt) == "string" then entry.alt = v.SirenNoise_Alt end
                    if type(v.SirenNoise_Hold) == "table" and #v.SirenNoise_Hold > 0 then entry.hold = v.SirenNoise_Hold end
                    out[#out+1] = entry
                end
            end
            table.sort(out, function(a,b) return a.id < b.id end)
            return out
            """, codeFriendlyName: "vehicle sirens");
        // Headlights, tail lights and indicators, as cl_vehicle_lights places them.
        var lights = script.DoString("""
            local out = {}
            local function lamps(list)
                local rows = {}
                for _,l in ipairs(type(list) == "table" and list or {}) do
                    local p, a = l[1] or l.Pos, l[2] or l.Ang or {0,0,0}
                    if type(p) == "table" and type(a) == "table" then
                        rows[#rows+1] = {p[1] or 0, p[2] or 0, p[3] or 0, a[1] or 0, a[2] or 0, a[3] or 0, l[3] and 1 or 0}
                    end
                end
                return rows
            end
            for id,v in pairs(vehicles) do
                local head, tail, ind = lamps(v.HeadlightPositions), lamps(v.TaillightPositions), lamps(v.Indicators)
                if #head > 0 or #tail > 0 or #ind > 0 then
                    local entry = {id=id, cycle=tonumber(v.IndicatorCycleTime) or 0.4, mirror=tonumber(v.IndicatorMirrorX) or 0}
                    if #head > 0 then entry.head = head end
                    if #tail > 0 then entry.tail = tail end
                    if #ind > 0 then entry.ind = ind end
                    if type(v.HeadlightColor) == "table" then entry.color = v.HeadlightColor end
                    out[#out+1] = entry
                end
            end
            table.sort(out, function(a,b) return a.id < b.id end)
            return out
            """, codeFriendlyName: "vehicle lamps");
        var skins = new JsonArray();
        foreach (var file in files.Where(f => f.Text.Contains("ITEM.ID = \"license_plate_skin\"", StringComparison.Ordinal)
            && !Gluapack.IsStub(f.Text)))
        {
            script.Globals["ITEM"] = new Table(script);
            try
            {
                script.DoString(Glua(file.Text), codeFriendlyName: file.Path);
                var values = script.DoString("""
                    local out = {}
                    for _,s in ipairs(ITEM.BuyableItems or {}) do
                        out[#out+1] = {id=s.VariationID, material=s.PlateTexture, color=s.TextColor}
                    end
                    return out
                    """);
                if (values.Table.Length > 0)
                    foreach (var item in (JsonArray)Convert(values)!) skins.Add(item?.DeepClone());
            }
            catch (InterpreterException error)
            {
                throw new InvalidDataException($"Cannot export plate skins from {file.Path}: {error.DecoratedMessage}", error);
            }
        }
        return new JsonObject
        {
            ["vehicles"] = exported.Table.Length == 0 ? new JsonArray() : Convert(exported),
            ["skins"] = skins,
            ["sirens"] = sirens.Table.Length == 0 ? new JsonArray() : Convert(sirens),
            ["lights"] = lights.Table.Length == 0 ? new JsonArray() : Convert(lights),
            // Newer clients light lamp lenses through masks next to the lamp texture
            // (VehicleMaterials:InitializeLightMaterials) instead of drawing larger glows.
            ["lensGlow"] = files.Any(f => !Gluapack.IsStub(f.Text)
                && f.Text.Contains("function VehicleMaterials:InitializeLightMaterials", StringComparison.Ordinal)),
        };
    }
}
