#pragma once

#include <array>
#include <string>

namespace gmod::ui {

// Everything the keyboard (or an extra mouse button) does in a replay that can be rebound on
// the Controls settings page. Esc, F1, the console key and Ctrl+C stay fixed.
enum class KeyAction : int {
    Forward, Back, Left, Right, Up, Down, FlyFaster, SpeedUp, SpeedDown,
    FreeView, Person, PlayPause, Playback, PlayerList,
    Inventory, Storage, RadioMute, Mute, CopyPosition, Borderless,
    Count
};
constexpr int KeyActionCount = static_cast<int>(KeyAction::Count);
// Two keys per action (0 = none), so an action can have a second key such as the keypad's +.
using KeyBindings = std::array<std::array<int, 2>, KeyActionCount>;

struct KeyActionInfo {
    const char* id;          // settings.ini name: key_<id>=<first>,<second>
    const wchar_t* label;    // shown on the Controls page
    std::array<int, 2> keys; // the default virtual-key codes
};
const KeyActionInfo& key_action_info(KeyAction action);
KeyBindings default_key_bindings();
// A key's name as printed on the keyboard ("W", "Space", "Num +", "Mouse 4"); "-" for none.
std::wstring key_name(int virtual_key);

// One choice for everything the viewer writes over the picture. Analytic shows all there is
// to know, Cinematic nothing, Perp what a player of the server sees; Custom is any other mix.
enum class ViewMode : int { Analytic = 0, Cinematic = 1, Perp = 2, Custom = 3 };

// The viewer's own options, edited from the Esc menu and kept between runs in
// %APPDATA%\GModReplay\settings.ini.
struct ViewerSettings {
    bool names = true;                // floating name tags
    bool names_through_walls = false; // effective only with player outlines enabled
    bool outline_all_players = false; // outline every player, not just the selected one
    bool aim_lines = false;           // line from each player's eyes to where their aim meets the world
    int crosshair = 0;                // 0 off, 1 screen centre, 2 where the followed player's aim lands
    bool steam_names = true;          // Steam profile name above the character name
    bool steam_ids = false;           // SteamID above the Steam name
    bool tag_job = true;              // job title under the name
    bool tag_health = false;          // health number under the name, green to red
    bool names_on_bodies = false;     // name tags on dead bodies (the game shows none)
    bool chat_box = true;             // the server's chat box, bottom left
    bool notifications = true;        // the server's notifications, bottom right
    bool storage_windows = true;      // the trunk or chest the recording player opens
    bool name_range_as_game = true;   // without ESP, names show only as near as the game shows them
    bool hide_secret_service = true;  // a Secret Service agent looks like a citizen to non-government players
    bool chat_logs = false;           // deaths and knock-outs slotted into the chat box
    ViewMode view_mode() const;       // Custom when the options match none of the three
    void set_view_mode(ViewMode mode);
    static const wchar_t* view_mode_name(ViewMode mode);
    // The mode a click moves to: the three in turn, Custom going to the first.
    static constexpr ViewMode next_view_mode(ViewMode mode) {
        return mode == ViewMode::Analytic ? ViewMode::Cinematic
            : mode == ViewMode::Cinematic ? ViewMode::Perp : ViewMode::Analytic;
    }
    // Player information: each status that can show under a name tag.
    bool tag_restrained = true;       // HANDCUFFED / ZIP-TIED
    bool tag_surrendering = true;
    bool tag_teamspeak = true;
    bool tag_phone = true;
    bool tag_robber = true;
    bool tag_warrant = true;
    bool tag_bolo = true;
    bool tag_search_warrant = true;
    bool tag_nlr = true;              // NLR countdown
    bool tag_reloading = true;
    bool tag_scoped = true;           // sniper rifles aiming through the scope
    bool tag_aiming = false;          // other guns aiming down sights
    bool car_speed = true;            // speedometer and speed above each occupied car
    bool car_speed_above = true;      // the speed above cars (with car_speed); the game has none
    bool speed_mph = false;           // mph instead of km/h
    bool kill_feed = true;
    bool radio_hud = true;
    bool dialogs = true;              // NPC dialogue boxes
    bool decals = true;               // bullet holes, scorch marks, blood
    bool muzzle_flash = true;
    bool flashbang_screen = true;     // white-screen fade for an affected first-person player
    // Water reflections: 0 off, 1 the sky and the map itself, 2 everything (props, cars and
    // players too, which is most of the cost).
    int reflections = 0;
    static constexpr int next_reflections(int mode) { return mode >= 2 ? 0 : mode <= 0 ? 1 : 2; }
    bool lighting = true;            // off: fullbright world and models
    bool hdr = true;                  // the map's HDR lighting shown through exposure; read when a map loads
    bool bloom = true;                // glow around bright surfaces (needs hdr)
    int antialiasing = 4;             // MSAA samples per pixel: 1 (off), 2, 4 or 8
    // Stop drawing the map where the game does, on a map that says where: the 3D skybox's
    // copy of the map shows beyond it. Off: everything is drawn at any distance.
    bool game_draw_distance = false;
    // How far from the camera cars' lamps light what is round them, in game units: their
    // headlight beams' reach, and the cars whose lamps cast light at all. PERP's own
    // "Headlight range" (ph_carheadlights), 1000 by default and up to 3000 there.
    int car_light_range = 3000;
    static constexpr int next_car_light_range(int range) {
        return range >= 3000 ? 1000 : range >= 2000 ? 3000 : range >= 1500 ? 2000 : 1500;
    }
    // The next anti-aliasing choice after `samples`, wrapping from 8 back to off.
    static constexpr int next_antialiasing(int samples) {
        return samples >= 8 ? 1 : samples >= 4 ? 8 : samples >= 2 ? 4 : 2;
    }
    int chase_distance = 220;         // third-person camera distance (mouse wheel)
    static constexpr int min_chase_distance = 40;
    static constexpr int max_chase_distance = 1000;
    int free_speed = 100;             // free view flying speed, percent of normal (mouse wheel)
    static constexpr int min_free_speed = 10;
    static constexpr int max_free_speed = 1000;
    int mouse_sensitivity = 100;      // mouse look speed, percent of normal
    static constexpr int min_mouse_sensitivity = 10;
    static constexpr int max_mouse_sensitivity = 300;
    bool borderless = false;          // windowed borderless: captionless window covering the monitor (F11)
    int volume = 100;                 // 0..100
    int cars_volume = 100;
    int voices_volume = 100;
    int gunshots_volume = 100;
    int doors_volume = 100;
    int alarms_volume = 100;
    int ambient_volume = 100;
    int other_volume = 100;
    bool esp_through_walls() const { return outline_all_players && names_through_walls; }
    bool cache_gpu_assets = false;    // retain visited maps/renderers, assets and pristine parsed demos for this session
    bool cache_demos_on_disk = false;
    static constexpr int min_demo_cache_gb = 1;
    static constexpr int max_demo_cache_gb = 100;
    int demo_cache_gb = 25;           // disk budget in GiB; least-recently-used recordings are evicted first
    std::wstring demo_folder;         // folder the demo browser shows; empty = find Garry's Mod
    KeyBindings keys = default_key_bindings();
    // Not saved: true while the Controls page waits for a key to bind, so that key does
    // nothing else.
    bool capturing_key = false;

    const std::array<int, 2>& keys_for(KeyAction action) const { return keys[static_cast<int>(action)]; }
    // Whether any key bound to the action is held down now.
    bool key_held(KeyAction action) const;
    // The action's keys for help text: "W", "Ctrl / C", or "Unbound".
    std::wstring keys_text(KeyAction action) const;

    void load();
    bool save() const;
};

ViewerSettings& settings();

} // namespace gmod::ui
