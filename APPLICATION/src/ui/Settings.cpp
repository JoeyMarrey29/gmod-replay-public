#include "ui/Settings.h"

#include <windows.h>

#include <algorithm>
#include <cstdlib>
#include <cwchar>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <string>

namespace gmod::ui {
namespace {

std::filesystem::path settings_path() {
    wchar_t buffer[MAX_PATH]{};
    const DWORD length = GetEnvironmentVariableW(L"APPDATA", buffer, MAX_PATH);
    if (length == 0 || length >= MAX_PATH) return {};
    return std::filesystem::path(buffer) / L"GModReplay" / L"settings.ini";
}

const KeyActionInfo KeyActions[KeyActionCount]{
    {"forward", L"Move forward", {'W', 0}},
    {"back", L"Move back", {'S', 0}},
    {"left", L"Move left", {'A', 0}},
    {"right", L"Move right", {'D', 0}},
    {"up", L"Move up", {VK_SPACE, 0}},
    {"down", L"Move down", {VK_CONTROL, 'C'}},
    {"fly_faster", L"Fly faster (hold)", {VK_SHIFT, 0}},
    {"speed_up", L"Free view speed up", {VK_OEM_PLUS, VK_ADD}},
    {"speed_down", L"Free view speed down", {VK_OEM_MINUS, VK_SUBTRACT}},
    {"free_view", L"Free view / follow", {'F', 0}},
    {"person", L"1st / 3rd person", {'R', 0}},
    {"play_pause", L"Play / pause (tap)", {VK_SHIFT, 0}},
    {"playback", L"Playback bar", {VK_TAB, 0}},
    {"player_list", L"Player list (hold)", {'P', 0}},
    {"inventory", L"Inventory", {'Q', 0}},
    {"storage", L"Trunk / storage", {'T', 0}},
    {"radio_mute", L"Mute radio", {'H', 0}},
    {"mute", L"Mute all sound", {'M', 0}},
    {"copy_position", L"Copy camera position", {'O', 0}},
    {"borderless", L"Windowed borderless", {VK_F11, 0}},
};

} // namespace

const KeyActionInfo& key_action_info(KeyAction action) {
    return KeyActions[std::clamp(static_cast<int>(action), 0, KeyActionCount - 1)];
}

KeyBindings default_key_bindings() {
    KeyBindings keys{};
    for (int action = 0; action < KeyActionCount; ++action) keys[action] = KeyActions[action].keys;
    return keys;
}

std::wstring key_name(int key) {
    switch (key) {
    case 0: return L"-";
    case VK_LBUTTON: return L"Mouse 1";
    case VK_RBUTTON: return L"Mouse 2";
    case VK_MBUTTON: return L"Mouse 3";
    case VK_XBUTTON1: return L"Mouse 4";
    case VK_XBUTTON2: return L"Mouse 5";
    case VK_SHIFT: return L"Shift";
    case VK_CONTROL: return L"Ctrl";
    case VK_MENU: return L"Alt";
    case VK_SPACE: return L"Space";
    case VK_TAB: return L"Tab";
    case VK_OEM_PLUS: return L"+";
    case VK_OEM_MINUS: return L"-";
    case VK_ADD: return L"Num +";
    case VK_SUBTRACT: return L"Num -";
    case VK_MULTIPLY: return L"Num *";
    case VK_DIVIDE: return L"Num /";
    case VK_DECIMAL: return L"Num .";
    default: break;
    }
    if (key >= VK_F1 && key <= VK_F24) return L"F" + std::to_wstring(key - VK_F1 + 1);
    if (key >= VK_NUMPAD0 && key <= VK_NUMPAD9) return L"Num " + std::to_wstring(key - VK_NUMPAD0);
    // Everything else as the keyboard layout names it. These keys share scan codes with the
    // keypad and need the extended bit to get their own names.
    const bool extended = key == VK_INSERT || key == VK_DELETE || key == VK_HOME || key == VK_END
        || key == VK_PRIOR || key == VK_NEXT || key == VK_LEFT || key == VK_RIGHT || key == VK_UP
        || key == VK_DOWN || key == VK_NUMLOCK || key == VK_RCONTROL || key == VK_RMENU;
    const UINT scan = MapVirtualKeyW(static_cast<UINT>(key), MAPVK_VK_TO_VSC);
    wchar_t name[64]{};
    if (scan != 0 && GetKeyNameTextW(static_cast<LONG>((scan << 16) | (extended ? 1u << 24 : 0u)), name, 64) > 0)
        return name;
    wchar_t code[16]{};
    swprintf_s(code, L"Key %02X", key);
    return code;
}

bool ViewerSettings::key_held(KeyAction action) const {
    for (const int key : keys_for(action))
        if (key != 0 && (GetAsyncKeyState(key) & 0x8000) != 0) return true;
    return false;
}

std::wstring ViewerSettings::keys_text(KeyAction action) const {
    std::wstring text;
    for (const int key : keys_for(action)) {
        if (key == 0) continue;
        if (!text.empty()) text += L" / ";
        text += key_name(key);
    }
    return text.empty() ? L"Unbound" : text;
}

namespace {

// What each view mode sets every option it governs to.
struct ViewOption {
    bool ViewerSettings::*option;
    bool analytic, cinematic, perp;
};
const ViewOption ViewOptions[]{
    {&ViewerSettings::names, true, false, true},
    {&ViewerSettings::steam_names, true, false, false},
    {&ViewerSettings::steam_ids, true, false, false},
    {&ViewerSettings::tag_job, true, false, false},
    {&ViewerSettings::tag_health, true, false, false},
    {&ViewerSettings::names_on_bodies, true, false, false},
    {&ViewerSettings::name_range_as_game, false, true, true},
    {&ViewerSettings::hide_secret_service, false, true, true},
    {&ViewerSettings::tag_restrained, true, false, false},
    {&ViewerSettings::tag_surrendering, true, false, false},
    {&ViewerSettings::tag_teamspeak, true, false, false},
    {&ViewerSettings::tag_phone, true, false, false},
    {&ViewerSettings::tag_robber, true, false, false},
    {&ViewerSettings::tag_warrant, true, false, false},
    {&ViewerSettings::tag_bolo, true, false, false},
    {&ViewerSettings::tag_search_warrant, true, false, false},
    {&ViewerSettings::tag_nlr, true, false, false},
    {&ViewerSettings::tag_reloading, true, false, false},
    {&ViewerSettings::tag_scoped, true, false, false},
    {&ViewerSettings::tag_aiming, true, false, false},
    {&ViewerSettings::chat_box, true, false, true},
    {&ViewerSettings::chat_logs, true, false, false},
    {&ViewerSettings::notifications, true, false, true},
    {&ViewerSettings::kill_feed, true, false, false},
    {&ViewerSettings::radio_hud, true, false, true},
    {&ViewerSettings::dialogs, true, false, true},
    {&ViewerSettings::car_speed, true, false, true},
    {&ViewerSettings::car_speed_above, true, false, false},
    {&ViewerSettings::storage_windows, true, false, true},
};

bool wanted(const ViewOption& option, ViewMode mode) {
    return mode == ViewMode::Analytic ? option.analytic
        : mode == ViewMode::Cinematic ? option.cinematic : option.perp;
}

} // namespace

ViewMode ViewerSettings::view_mode() const {
    for (const ViewMode mode : {ViewMode::Analytic, ViewMode::Cinematic, ViewMode::Perp}) {
        bool same = true;
        for (const auto& option : ViewOptions) same = same && this->*option.option == wanted(option, mode);
        if (same) return mode;
    }
    return ViewMode::Custom;
}

void ViewerSettings::set_view_mode(ViewMode mode) {
    if (mode == ViewMode::Custom) return;
    for (const auto& option : ViewOptions) this->*option.option = wanted(option, mode);
}

const wchar_t* ViewerSettings::view_mode_name(ViewMode mode) {
    return mode == ViewMode::Analytic ? L"Analytic" : mode == ViewMode::Cinematic ? L"Cinematic"
        : mode == ViewMode::Perp ? L"PERP" : L"Custom";
}

void ViewerSettings::load() {
    const auto path = settings_path();
    if (path.empty()) return;
    std::ifstream input(path);
    std::string line;
    bool saw_speed_above = false;
    bool saw_health = false;
    while (std::getline(input, line)) {
        const auto equals = line.find('=');
        if (equals == std::string::npos) continue;
        const std::string key = line.substr(0, equals);
        const int value = std::atoi(line.c_str() + equals + 1);
        const bool flag = value != 0;
        if (key == "names") names = flag;
        else if (key == "names_through_walls") names_through_walls = flag;
        else if (key == "outline_all_players") outline_all_players = flag;
        else if (key == "aim_lines") aim_lines = flag;
        else if (key == "crosshair") crosshair = std::clamp(value, 0, 2);
        else if (key == "steam_names") steam_names = flag;
        else if (key == "steam_ids") steam_ids = flag;
        else if (key == "tag_job") tag_job = flag;
        else if (key == "tag_health") { tag_health = flag; saw_health = true; }
        else if (key == "names_on_bodies") names_on_bodies = flag;
        else if (key == "chat_box") chat_box = flag;
        else if (key == "notifications") notifications = flag;
        else if (key == "storage_windows") storage_windows = flag;
        else if (key == "name_range_as_game") name_range_as_game = flag;
        else if (key == "hide_secret_service") hide_secret_service = flag;
        else if (key == "chat_logs") chat_logs = flag;
        else if (key == "tag_restrained") tag_restrained = flag;
        else if (key == "tag_surrendering") tag_surrendering = flag;
        else if (key == "tag_teamspeak") tag_teamspeak = flag;
        else if (key == "tag_phone") tag_phone = flag;
        else if (key == "tag_robber") tag_robber = flag;
        else if (key == "tag_warrant") tag_warrant = flag;
        else if (key == "tag_bolo") tag_bolo = flag;
        else if (key == "tag_search_warrant") tag_search_warrant = flag;
        else if (key == "tag_nlr") tag_nlr = flag;
        else if (key == "tag_reloading") tag_reloading = flag;
        else if (key == "tag_scoped") tag_scoped = flag;
        else if (key == "tag_aiming") tag_aiming = flag;
        else if (key == "car_speed") car_speed = flag;
        else if (key == "car_speed_above") { car_speed_above = flag; saw_speed_above = true; }
        else if (key == "speed_mph") speed_mph = flag;
        else if (key == "kill_feed") kill_feed = flag;
        else if (key == "radio_hud") radio_hud = flag;
        else if (key == "dialogs") dialogs = flag;
        else if (key == "decals") decals = flag;
        else if (key == "muzzle_flash") muzzle_flash = flag;
        else if (key == "flashbang_screen") flashbang_screen = flag;
        // Saved as on/off before there were two kinds; "on" becomes the cheap kind.
        else if (key == "reflections") reflections = std::clamp(value, 0, 2);
        else if (key == "lighting") lighting = flag;
        else if (key == "hdr") hdr = flag;
        else if (key == "bloom") bloom = flag;
        else if (key == "antialiasing")
            antialiasing = value >= 8 ? 8 : value >= 4 ? 4 : value >= 2 ? 2 : 1;
        else if (key == "game_draw_distance") game_draw_distance = flag;
        else if (key == "car_light_range") car_light_range = std::clamp(value, 1000, 3000);
        else if (key == "borderless") borderless = flag;
        else if (key == "chase_distance") chase_distance = std::clamp(value, min_chase_distance, max_chase_distance);
        else if (key == "free_speed") free_speed = std::clamp(value, min_free_speed, max_free_speed);
        else if (key.rfind("key_", 0) == 0) {
            // key_<action>=<first>,<second>: virtual-key codes, 0 for none.
            for (int action = 0; action < KeyActionCount; ++action) {
                if (key.compare(4, std::string::npos, KeyActions[action].id) != 0) continue;
                const char* text = line.c_str() + equals + 1;
                char* rest = nullptr;
                const long first = std::strtol(text, &rest, 10);
                const long second = rest && *rest == ',' ? std::strtol(rest + 1, nullptr, 10) : 0;
                keys[action] = {static_cast<int>(std::clamp(first, 0L, 0xFEL)),
                                static_cast<int>(std::clamp(second, 0L, 0xFEL))};
            }
        }
        else if (key == "mouse_sensitivity")
            mouse_sensitivity = std::clamp(value, min_mouse_sensitivity, max_mouse_sensitivity);
        else if (key == "volume") volume = std::clamp(value, 0, 100);
        else if (key == "cars_volume") cars_volume = std::clamp(value, 0, 100);
        else if (key == "voices_volume") voices_volume = std::clamp(value, 0, 100);
        else if (key == "gunshots_volume") gunshots_volume = std::clamp(value, 0, 100);
        else if (key == "doors_volume") doors_volume = std::clamp(value, 0, 100);
        else if (key == "alarms_volume") alarms_volume = std::clamp(value, 0, 100);
        else if (key == "ambient_volume") ambient_volume = std::clamp(value, 0, 100);
        else if (key == "other_volume") other_volume = std::clamp(value, 0, 100);
        else if (key == "cache_gpu_assets") cache_gpu_assets = flag;
        else if (key == "cache_demos_on_disk") cache_demos_on_disk = flag;
        else if (key == "demo_cache_gb")
            demo_cache_gb = std::clamp(value, min_demo_cache_gb, max_demo_cache_gb);
        else if (key == "demo_folder") {
            std::string text = line.substr(equals + 1);
            if (!text.empty() && text.back() == '\r') text.pop_back();
            const int size = MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0);
            demo_folder.assign(static_cast<std::size_t>(std::max(size, 0)), L'\0');
            if (size > 0) {
                MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), demo_folder.data(), size);
            }
        }
    }
    if (!saw_speed_above) {
        // Settings saved before the speed above cars had its own switch: it is off where the
        // rest of them make up a view that has it off, and on otherwise.
        car_speed_above = false;
        const ViewMode mode = view_mode();
        car_speed_above = mode != ViewMode::Perp && mode != ViewMode::Cinematic;
    }
    if (!saw_health) {
        // Settings saved before health had its switch: on where the rest make up Analytic,
        // so that mode stays Analytic, and off otherwise.
        tag_health = true;
        tag_health = view_mode() == ViewMode::Analytic;
    }
}

bool ViewerSettings::save() const {
    const auto path = settings_path();
    if (path.empty()) {
        std::cerr << "Could not save viewer settings: APPDATA is unavailable.\n";
        return false;
    }
    std::error_code error;
    std::filesystem::create_directories(path.parent_path(), error);
    if (error) {
        std::cerr << "Could not create viewer settings directory: " << error.message() << "\n";
        return false;
    }
    std::ofstream output(path, std::ios::trunc);
    output << "names=" << names << "\nnames_through_walls=" << names_through_walls
           << "\noutline_all_players=" << outline_all_players
           << "\naim_lines=" << aim_lines << "\ncrosshair=" << crosshair
           << "\nsteam_names=" << steam_names << "\nsteam_ids=" << steam_ids
           << "\ntag_job=" << tag_job << "\ntag_health=" << tag_health
           << "\nnames_on_bodies=" << names_on_bodies
           << "\nchat_box=" << chat_box << "\nnotifications=" << notifications
           << "\nstorage_windows=" << storage_windows
           << "\nname_range_as_game=" << name_range_as_game
           << "\nhide_secret_service=" << hide_secret_service << "\nchat_logs=" << chat_logs
           << "\ntag_restrained=" << tag_restrained << "\ntag_surrendering=" << tag_surrendering
           << "\ntag_teamspeak=" << tag_teamspeak << "\ntag_phone=" << tag_phone
           << "\ntag_robber=" << tag_robber << "\ntag_warrant=" << tag_warrant
           << "\ntag_bolo=" << tag_bolo << "\ntag_search_warrant=" << tag_search_warrant
           << "\ntag_nlr=" << tag_nlr << "\ntag_reloading=" << tag_reloading
           << "\ntag_scoped=" << tag_scoped << "\ntag_aiming=" << tag_aiming
           << "\ncar_speed=" << car_speed
           << "\ncar_speed_above=" << car_speed_above
           << "\nspeed_mph=" << speed_mph << "\nkill_feed=" << kill_feed
           << "\nradio_hud=" << radio_hud << "\ndialogs=" << dialogs
           << "\ndecals=" << decals << "\nmuzzle_flash=" << muzzle_flash
           << "\nflashbang_screen=" << flashbang_screen
           << "\nreflections=" << reflections << "\nlighting=" << lighting
           << "\nhdr=" << hdr << "\nbloom=" << bloom << "\nantialiasing=" << antialiasing
           << "\ngame_draw_distance=" << game_draw_distance
           << "\ncar_light_range=" << car_light_range
           << "\nborderless=" << borderless << "\nchase_distance=" << chase_distance
           << "\nfree_speed=" << free_speed << "\nmouse_sensitivity=" << mouse_sensitivity
           << "\nvolume=" << volume
           << "\ncars_volume=" << cars_volume
           << "\nvoices_volume=" << voices_volume
           << "\ngunshots_volume=" << gunshots_volume
           << "\ndoors_volume=" << doors_volume
           << "\nalarms_volume=" << alarms_volume
           << "\nambient_volume=" << ambient_volume
           << "\nother_volume=" << other_volume
           << "\ncache_gpu_assets=" << cache_gpu_assets
           << "\ncache_demos_on_disk=" << cache_demos_on_disk
           << "\ndemo_cache_gb=" << demo_cache_gb << "\n";
    for (int action = 0; action < KeyActionCount; ++action)
        output << "key_" << KeyActions[action].id << '=' << keys[action][0] << ',' << keys[action][1] << "\n";
    if (!demo_folder.empty()) {
        const int size = WideCharToMultiByte(CP_UTF8, 0, demo_folder.data(), static_cast<int>(demo_folder.size()),
                                             nullptr, 0, nullptr, nullptr);
        std::string utf8(static_cast<std::size_t>(std::max(size, 0)), '\0');
        if (size > 0) {
            WideCharToMultiByte(CP_UTF8, 0, demo_folder.data(), static_cast<int>(demo_folder.size()),
                                utf8.data(), size, nullptr, nullptr);
        }
        output << "demo_folder=" << utf8 << "\n";
    }
    output.flush();
    if (!output) {
        std::cerr << "Could not save viewer settings: " << path.string() << "\n";
        return false;
    }
    return true;
}

ViewerSettings& settings() {
    static ViewerSettings instance = [] {
        ViewerSettings loaded;
        loaded.load();
        return loaded;
    }();
    return instance;
}

} // namespace gmod::ui
