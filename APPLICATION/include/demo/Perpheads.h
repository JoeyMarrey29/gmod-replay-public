#pragma once

#include "demo/DemoData.h"

#include <algorithm>
#include <filesystem>
#include <string>
#include <unordered_map>
#include <utility>
#include <vector>

namespace gmod::demo {

// Registries exported from the server's own Lua (tools\export\*.py), so nothing about
// clothing or jobs is guessed by the viewer.
struct ClothingSkinDef {
    std::vector<std::pair<std::string, std::string>> sub_materials;  // original -> replacement
    bool can_tint = false;
};

struct ClothingModelVariant {
    bool missing_feet = false;
    bool missing_thighs = false;
    std::string model;
};

struct ClothingType {
    int index = 0;
    std::string identifier;
    std::string model;
    bool accessory = false;
    bool government = false;
    bool body_part = false;
    bool attach_body_parts_for_slots = false;
    std::vector<int> slots;
    std::vector<int> optional_slots;
    std::vector<std::string> excluded_body_parts;
    std::vector<ClothingSkinDef> skins;
    std::vector<ClothingModelVariant> variants;
    std::string data_number_bodygroup;
    std::string data_number_material_base;
};

struct PlatePlacement {
    std::array<float, 3> pos{}, ang{};
};

struct VehiclePlateDef {
    struct Kit {
        std::vector<int> groups;
        std::optional<PlatePlacement> plate;
    };
    std::vector<PlatePlacement> placements;
    std::vector<Kit> kits;
};

// A vehicle's emergency lamps (VEHICLE.TestSirens), light bars and siren sounds.
struct VehicleSirenDef {
    struct Light {
        float color[3]{255.0f, 255.0f, 255.0f};
        std::vector<std::array<float, 3>> positions;  // in the vehicle's space
        std::vector<bool> pattern;                    // lit or not at each step
        float size = 40.0f;
        float squish = -1.0f;   // height over width; under zero for the script's default
        int direction = 0;      // seen from: 0 anywhere, 1 the front, 2 the rear, 3 the right, 4 the left
        float cone = 0.0f;      // within this many degrees of that
        int cast = 0;           // which of its positions throws light on the street; 0 for none
        // The lamp lens it lights: masks "<material>_glow_siren_<mask>[_left|_right]" (data
        // format 19); empty for none.
        std::string mask;
    };
    std::vector<Light> lights;
    int bars = 0;
    float bar_colors[2][3]{{20.0f, 155.0f, 255.0f}, {247.0f, 68.0f, 79.0f}};  // left, right
    std::string noise, alt;         // the siren, and its tone while "siren_loud"
    std::vector<std::string> hold;  // its tones while "siren3", one picked at each press
};

// The siren sound a car loops at `time`; empty while its siren is off. The faster tone wins over
// the hold tone, as in the game's script. The game picks a hold tone at random; here the press
// itself picks, so that seeking back plays the same one.
inline std::string siren_sound_at(const DemoProp& car, const VehicleSirenDef& def, float time) {
    if (timed_int_at(car.siren, time, 0) == 0) return {};
    if (!def.alt.empty() && timed_int_at(car.siren_loud, time, 0) != 0) return def.alt;
    if (!def.hold.empty() && timed_int_at(car.siren_hold, time, 0) != 0) {
        const auto presses = std::count_if(car.siren_hold.begin(), car.siren_hold.end(),
            [&](const TimedInt& key) { return key.time <= time && key.value != 0; });
        return def.hold[static_cast<std::size_t>(car.entity + presses) % def.hold.size()];
    }
    return def.noise;
}

// A vehicle's own lamps (VEHICLE.HeadlightPositions, TaillightPositions and Indicators).
struct VehicleLightDef {
    struct Lamp {
        std::array<float, 3> at{};      // in the vehicle's space
        std::array<float, 3> angles{};  // pitch, yaw, roll as the script gives them
        bool extra = false;             // a headlight the beam is not thrown from
    };
    std::vector<Lamp> head, tail, indicators;
    float head_color[3]{255.0f, 255.0f, 255.0f};
    float mirror_x = 0.0f;  // the other side's indicators are these mirrored about it
    float cycle = 0.4f;     // seconds an indicator is lit, and then dark
};

struct PlateSkinDef {
    std::string material;
    std::array<float, 3> color{29.0f / 255, 36.0f / 255, 71.0f / 255};
};

struct JobTeam {
    int id = 0;
    std::string name;
    unsigned char color[3]{255, 255, 255};
};

struct RankTable {
    std::unordered_map<int, std::string> names;
    std::unordered_map<int, std::string> short_names;
};

struct GunSoundEntry {
    std::string name;
    std::vector<std::string> files;  // relative to sound/, lower-case
    float level = 120.0f;
    float volume = 1.0f;
};

struct SwepInfo {
    std::string name;   // SWEP.PrintName
    std::string base;   // SWEP.Base
    bool gun = false;   // derived from the firearm base (aiming/passive vars are valid)
    float iron_pos[3]{};
    float iron_ang[3]{};
    std::optional<std::array<float,3>> rail_pos;
    float rail_ang[3]{};
    float fov = 70.0f;  // SWEP.ViewModelFOV (the firearm base's default)
    bool flip = false;
    bool melee = false;
    float melee_primary_delay = 0, melee_secondary_delay = 0;
    GunSoundEntry melee_swing;
    GunSoundEntry doll_shake;
    GunSoundEntry doll_fidget;
};

struct WeaponAttachmentDef {
    int id = 0;
    int slot = 0;
    bool sight = false;
    int sequence = 0;
    int sight_sequence = 0;
    std::string name;
    std::string model;
    std::string sound;  // attachment GetSound override, empty for non-sound attachments
    float magnification = 0.0f;
    std::optional<std::array<float,3>> iron_pos;
    std::array<float,3> iron_ang{};
};

struct PerpheadsRegistry {
    std::unordered_map<int, ClothingType> clothing;
    std::vector<int> required_slots;
    std::unordered_map<int, JobTeam> teams;
    RankTable police;
    RankTable medic;
    RankTable firefighter;
    int team_police = 3;
    int team_medic = 4;
    int team_firefighter = 5;
    int team_dispatcher = 15;
    int team_citizen = 1;
    // Fixed government radio channels (id -> name).
    std::unordered_map<int, std::string> radio_channels;
    // NPC_DATABASE id (perpheads_npc_used) -> NPC.Name.
    std::unordered_map<int, std::string> npc_names;
    // SWEP first-person model -> the world model other players see (both normalized, no .mdl).
    std::unordered_map<std::string, std::string> swep_world_models;
    // SWEP first-person model -> its SWEP.Primary.Sound name (lower-case, e.g. "m1911_shoot").
    std::unordered_map<std::string, std::string> swep_fire_sounds;
    // SWEP first-person model -> script facts (name, base, iron sights, view model FOV).
    std::unordered_map<std::string, SwepInfo> swep_info;
    // GunSounds registration index (ph_bullet_sound) -> the sound (sh_gun_sounds.lua).
    std::unordered_map<int, GunSoundEntry> gun_sounds;
    // sound.Add scripts by lower-case name ("ak47_magout", "dry_rifle"): what view model
    // animation events play (sound_scripts.json).
    std::unordered_map<std::string, GunSoundEntry> sound_scripts;
    std::unordered_map<int, WeaponAttachmentDef> weapon_attachments;
    std::unordered_map<std::string, VehiclePlateDef> vehicle_plates;
    std::unordered_map<std::string, PlateSkinDef> plate_skins;
    std::unordered_map<std::string, VehicleSirenDef> vehicle_sirens;
    std::unordered_map<std::string, VehicleLightDef> vehicle_lights;
    // The recording's client lights a car's lamp lenses through the masks its lamp texture comes
    // with (VehicleMaterials:InitializeLightMaterials, on the server from December 2026).
    bool vehicle_lens_glow = false;
    float gun_sound_distance = 4000.0f;     // GunSounds.MAX_BULLET_SOUND_DISTANCE
    float impact_sound_distance = 2000.0f;  // GunSounds.MAX_IMPACT_SOUND_DISTANCE

    bool empty() const { return clothing.empty(); }
};

// Reads clothing_types.json and perpheads_jobs.json from `directory`.
PerpheadsRegistry load_perpheads_registry(const std::filesystem::path& directory);
// Player index inferred from a matching weapon leaving inventory as this world item appears.
// Returns -1 for missing, ambiguous or out-of-view drops; never guesses from proximity alone.
int prop_dropper_at(const DemoData& demo, const PerpheadsRegistry& registry,
                    const DemoProp& prop, float time);
std::string weapon_sound_override_at(const PerpheadsRegistry& registry, const DemoData& demo,
                                     int handle, float time);
int weapon_attachment_sequence_at(const PerpheadsRegistry& registry, const DemoData& demo,
                                  int attachment, int handle, float time);

// One drawn piece of a character's outfit.
struct OutfitPart {
    std::string model;  // normalized, no extension
    int skin = 0;       // MDL skin family
    int type = 0;       // clothing type index
    int item_skin = 0;  // 1-based skin of the clothing type, 0 for bare body parts
    bool tint = false;
    unsigned char color[4]{255, 255, 255, 255};
    std::vector<std::pair<std::string, std::string>> sub_materials;
    int data_number = 0;
    std::string number_bodygroup;

    bool operator==(const OutfitPart& other) const {
        return model == other.model && skin == other.skin && type == other.type
            && item_skin == other.item_skin && tint == other.tint
            && data_number == other.data_number && number_bodygroup == other.number_bodygroup
            && sub_materials == other.sub_materials
            && std::equal(color, color + 4, other.color);
    }
};

// Applies the server's attachment rules (cl_clothing.lua): worn items first, then bare
// body parts for every required slot nothing covers.
std::vector<OutfitPart> compose_outfit(const PerpheadsRegistry& registry, const ClothingRecord& record);

// Job short title ("SGT", "Dispatcher", "Courier"...) at `time`; empty for citizens.
std::string job_title_at(const PerpheadsRegistry& registry, const DemoPlayer& player, float time);
// Team colour at `time` (citizen green when unknown).
void job_color_at(const PerpheadsRegistry& registry, const DemoPlayer& player, float time,
                  unsigned char rgb[3]);

} // namespace gmod::demo
