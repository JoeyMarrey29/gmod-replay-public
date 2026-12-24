#include "ui/EscMenu.h"

#include "ui/Settings.h"

#include <algorithm>
#include <cwchar>

namespace gmod::ui {
namespace {

constexpr wchar_t ClassName[] = L"GModReplayEscMenu";
constexpr int MenuWidth = 440;
constexpr int HelpWidth = 660;
constexpr int Pad = 22;
constexpr int RowHeight = 25;
constexpr int HeadingHeight = 28;
constexpr int ButtonHeight = 34;
constexpr COLORREF Background = RGB(24, 28, 34);
constexpr COLORREF Border = RGB(70, 140, 220);
constexpr COLORREF HoverFill = RGB(44, 54, 68);

HFONT make_font(int height, int weight) {
    return CreateFontW(-height, 0, 0, 0, weight, FALSE, FALSE, FALSE, DEFAULT_CHARSET,
                       OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
                       DEFAULT_PITCH | FF_DONTCARE, L"Tahoma");
}

} // namespace

enum class ItemKind { Heading, Note, Control, Page, Back, Esp, Toggle, Antialiasing, Reflections, LightRange, ViewMode, VolumeDown, VolumeUp, VolumeTrack, Binding, ResetKeys, Resume, MainMenu, ConfirmUnload, CancelUnload, Quit };

constexpr int HelpPage = 7;
constexpr int ControlsPage = 8;

static int menu_width(int page) { return page == HelpPage || page == ControlsPage ? HelpWidth : MenuWidth; }

// Every control of the replay, shown on the Help page: {heading or key, what it does}.
// An empty description starts a new heading. Rows for rebindable keys name `count`
// consecutive KeyActions from `first`, and show whatever keys are bound now.
struct ControlLine {
    const wchar_t* key;
    const wchar_t* action;
    int first = -1;
    int count = 0;
};
constexpr int bound(KeyAction action) { return static_cast<int>(action); }
constexpr ControlLine Controls[]{
    {L"Camera", nullptr},
    {L"", L"Switch between following a player and free view", bound(KeyAction::FreeView), 1},
    {L"", L"Switch first / third person (free look in vehicles)", bound(KeyAction::Person), 1},
    {L"", L"Show what the recording player carries (their inventory)", bound(KeyAction::Inventory), 1},
    {L"", L"Show the trunk, chest or storage the recording player last used", bound(KeyAction::Storage), 1},
    {L"", L"Mute or unmute the government radio", bound(KeyAction::RadioMute), 1},
    {L"Mouse wheel", L"Third person: camera closer / further\nFree view: fly faster / slower (kept between runs)"},
    {L"", L"Move the free view camera (forward / back fly where you look)", bound(KeyAction::Forward), 4},
    {L"", L"Move the free view camera up / down", bound(KeyAction::Up), 2},
    {L"", L"Free view: fly faster / slower (kept between runs)", bound(KeyAction::SpeedUp), 2},
    {L"", L"Hold to fly faster in free view", bound(KeyAction::FlyFaster), 1},
    {L"Mouse", L"In free view, click once to capture the mouse and look around"},
    {L"Click + drag", L"Turn the camera in third person, or in free view while\nthe Tab bar is open (the cursor is free there)"},
    {L"Playback", nullptr},
    {L"", L"Tap to play / pause", bound(KeyAction::PlayPause), 1},
    {L"", L"Show / hide the playback bar: seek, skip, speed, ESP", bound(KeyAction::Playback), 1},
    {L"Players and cars", nullptr},
    {L"Left click", L"Select the player or car under the cursor (the\ncrosshair while the mouse is captured)"},
    {L"Double click", L"Follow the player"},
    {L"Right click", L"Clear the selection"},
    {L"Drag on card", L"Highlight details in the info card; they are copied\nautomatically (double-click copies one value)"},
    {L"Ctrl + C", L"Copy the highlighted card text again"},
    {L"", L"Hold for the player list (it can be pinned open)", bound(KeyAction::PlayerList), 1},
    {L"Other", nullptr},
    {L"", L"Mute / unmute all sound", bound(KeyAction::Mute), 1},
    {L"", L"Copy the camera position", bound(KeyAction::CopyPosition), 1},
    {L"Key left of 1", L"Open / close the console"},
    {L"F1", L"This help"},
    {L"", L"Windowed borderless on / off", bound(KeyAction::Borderless), 1},
    {L"Esc", L"Options menu (also closes the console)"},
};

// The key column of a Help row: fixed text, or the keys bound to its actions now.
static std::wstring control_keys(const ControlLine& line) {
    if (line.first < 0) return line.key;
    const auto& options = settings();
    if (line.count == 1) return options.keys_text(static_cast<KeyAction>(line.first));
    std::wstring text;
    // Four movement keys read in the familiar order: forward, left, back, right (W A S D).
    constexpr int Order4[]{0, 2, 1, 3};
    for (int index = 0; index < line.count; ++index) {
        if (index) text += line.count > 2 ? L" " : L" / ";
        const int offset = line.count == 4 ? Order4[index] : index;
        text += key_name(options.keys_for(static_cast<KeyAction>(line.first + offset))[0]);
    }
    return text;
}

struct EscMenu::Item {
    ItemKind kind = ItemKind::Heading;
    std::wstring label;
    bool* flag = nullptr;
    RECT rect{};
    int* level = nullptr;
    int level_min = 0, level_max = 100;  // slider range
    int page = 0;
    int esp_mode = 0;
    std::wstring key;  // Control rows: the key or mouse action
    int action = -1;   // Binding boxes: the KeyAction and which of its two keys
    int slot = 0;
};

EscMenu::EscMenu(HWND owner, EscMenuActions actions) : owner_(owner), actions_(std::move(actions)) {
    WNDCLASSEXW window_class{};
    window_class.cbSize = sizeof(window_class);
    window_class.lpfnWndProc = &EscMenu::window_proc;
    window_class.hInstance = GetModuleHandleW(nullptr);
    window_class.lpszClassName = ClassName;
    window_class.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    if (!RegisterClassExW(&window_class) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS) return;
    window_ = CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, ClassName, L"", WS_POPUP, 0, 0,
                              MenuWidth, 400, owner_, nullptr, window_class.hInstance, this);
}

EscMenu::~EscMenu() {
    if (window_) DestroyWindow(window_);
}

std::vector<EscMenu::Item> EscMenu::layout(int width, int& height) const {
    auto& options = settings();
    std::vector<Item> items;
    int y = Pad + 44;
    const auto add = [&](ItemKind kind, std::wstring label, bool* flag, int item_height) {
        Item item;
        item.kind = kind;
        item.label = std::move(label);
        item.flag = flag;
        item.rect = {Pad, y, width - Pad, y + item_height};
        items.push_back(std::move(item));
        y += item_height;
    };
    if (confirm_unload_) {
        add(ItemKind::Heading, L"Are you sure you want to unload this scene?", nullptr, HeadingHeight);
        y += 10;
        add(ItemKind::CancelUnload, L"Cancel", nullptr, ButtonHeight);
        y += 6;
        add(ItemKind::ConfirmUnload, L"Yes, return to main menu", nullptr, ButtonHeight);
        height = y + Pad;
        return items;
    }
    const auto note = [&](const wchar_t* text) {
        add(ItemKind::Note, text, nullptr, 36);
    };
    const auto volume = [&](const wchar_t* label, int& value, int low = 0, int high = 100) {
        add(ItemKind::Note, std::wstring(label) + L"  " + std::to_wstring(value) + L"%", nullptr, 20);
        Item down;
        down.kind = ItemKind::VolumeDown;
        down.level = &value;
        down.level_min = low;
        down.level_max = high;
        down.rect = {Pad, y, Pad + 42, y + 26};
        items.push_back(down);
        Item up = down;
        up.kind = ItemKind::VolumeUp;
        up.rect = {width - Pad - 42, y, width - Pad, y + 26};
        items.push_back(up);
        // The centre is a volume track; its fill also makes muted groups obvious.
        Item track = down;
        track.kind = ItemKind::VolumeTrack;
        track.rect = {Pad + 52, y, width - Pad - 52, y + 26};
        items.push_back(track);
        y += 27;
    };
    if (page_ == 0) {
        add(ItemKind::Heading, L"Settings", nullptr, HeadingHeight);
        const wchar_t* labels[]{L"Display", L"HUD", L"Effects", L"Audio", L"Graphics", L"Player information"};
        for (int page = 1; page <= 6; ++page) {
            add(ItemKind::Page, labels[page - 1], nullptr, ButtonHeight);
            items.back().page = page;
            y += 6;
        }
        add(ItemKind::Page, L"Controls", nullptr, ButtonHeight);
        items.back().page = ControlsPage;
        y += 6;
        add(ItemKind::ViewMode, L"View mode", nullptr, RowHeight);
        add(ItemKind::Heading, L"Help", nullptr, HeadingHeight);
        add(ItemKind::Page, L"Controls  (F1)", nullptr, ButtonHeight);
        items.back().page = HelpPage;
        y += 6;
    } else if (page_ == HelpPage) {
        for (const auto& line : Controls) {
            if (!line.action) {
                add(ItemKind::Heading, line.key, nullptr, HeadingHeight - 4);
                continue;
            }
            const bool two_lines = std::wcschr(line.action, L'\n') != nullptr;
            add(ItemKind::Control, line.action, nullptr, two_lines ? 32 : 18);
            items.back().key = control_keys(line);
        }
        y += 8;
        add(ItemKind::Back, L"Back to options", nullptr, ButtonHeight);
        y += 6;
    } else if (page_ == ControlsPage) {
        add(ItemKind::Heading, L"Controls", nullptr, HeadingHeight);
        volume(L"Mouse sensitivity", options.mouse_sensitivity,
               ViewerSettings::min_mouse_sensitivity, ViewerSettings::max_mouse_sensitivity);
        volume(L"Free view speed", options.free_speed,
               ViewerSettings::min_free_speed, ViewerSettings::max_free_speed);
        add(ItemKind::Heading, L"Keys", nullptr, HeadingHeight);
        add(ItemKind::Note, L"Click a box, then press a key or mouse button 3-5. Esc cancels, Delete clears.",
            nullptr, 22);
        // Two columns of actions, each with its two key boxes.
        constexpr int BindRow = 24, Gap = 20, Box = 70;
        const int column = (width - 2 * Pad - Gap) / 2;
        const int rows = (KeyActionCount + 1) / 2;
        for (int action = 0; action < KeyActionCount; ++action) {
            const int left = Pad + (action / rows) * (column + Gap);
            const int top = y + (action % rows) * BindRow;
            Item label;
            label.kind = ItemKind::Note;
            label.label = key_action_info(static_cast<KeyAction>(action)).label;
            label.rect = {left, top + 3, left + column - 2 * Box - 8, top + BindRow};
            items.push_back(label);
            for (int slot = 0; slot < 2; ++slot) {
                Item box;
                box.kind = ItemKind::Binding;
                box.action = action;
                box.slot = slot;
                const int right = left + column - (1 - slot) * (Box + 4);
                box.rect = {right - Box, top + 1, right, top + BindRow - 2};
                items.push_back(box);
            }
        }
        y += rows * BindRow + 6;
        add(ItemKind::ResetKeys, L"Reset keys to defaults", nullptr, ButtonHeight);
        y += 6;
        add(ItemKind::Back, L"Back to settings", nullptr, ButtonHeight);
        y += 6;
    } else {
        const wchar_t* headings[]{L"", L"Display", L"HUD", L"Effects", L"Audio", L"Graphics", L"Player information"};
        add(ItemKind::Heading, headings[page_], nullptr, HeadingHeight);
        if (page_ == 1) {
            add(ItemKind::Heading, L"ESP", nullptr, HeadingHeight);
            const wchar_t* modes[]{L"None", L"Outline", L"Outline through walls"};
            for (int mode = 0; mode < 3; ++mode) {
                add(ItemKind::Esp, modes[mode], nullptr, RowHeight);
                items.back().esp_mode = mode;
            }
            note(L"Names show through walls only with\nOutline through walls enabled.");
            add(ItemKind::Toggle, L"Aim lines (where each player looks)", &options.aim_lines, RowHeight);
            add(ItemKind::Toggle, L"Flashbang white-screen effect", &options.flashbang_screen, RowHeight);
            add(ItemKind::Toggle, L"Names only as near as in game (no ESP)", &options.name_range_as_game, RowHeight);
            add(ItemKind::Toggle, L"Secret Service hidden from citizens", &options.hide_secret_service, RowHeight);
        } else if (page_ == 2) {
            add(ItemKind::Toggle, L"Car speed (HUD and above cars)", &options.car_speed, RowHeight);
            add(ItemKind::Toggle, L"Speed in mph (off: km/h)", &options.speed_mph, RowHeight);
            add(ItemKind::Toggle, L"Kill and death feed", &options.kill_feed, RowHeight);
            add(ItemKind::Toggle, L"Radio display", &options.radio_hud, RowHeight);
            add(ItemKind::Toggle, L"NPC dialogue boxes", &options.dialogs, RowHeight);
            add(ItemKind::Toggle, L"Chat box", &options.chat_box, RowHeight);
            add(ItemKind::Toggle, L"Notifications", &options.notifications, RowHeight);
            add(ItemKind::Toggle, L"Deaths and knock-outs in the chat box", &options.chat_logs, RowHeight);
            add(ItemKind::Toggle, L"Trunk, chest and storage windows", &options.storage_windows, RowHeight);
        } else if (page_ == 3) {
            add(ItemKind::Toggle, L"Bullet holes and decals", &options.decals, RowHeight);
            add(ItemKind::Toggle, L"Muzzle flash", &options.muzzle_flash, RowHeight);
        } else if (page_ == 4) {
            volume(L"Master volume", options.volume);
            volume(L"Cars", options.cars_volume);
            volume(L"Voices", options.voices_volume);
            volume(L"Gunshots", options.gunshots_volume);
            volume(L"Doors", options.doors_volume);
            volume(L"Alarms", options.alarms_volume);
            volume(L"Ambient sounds", options.ambient_volume);
            volume(L"Other", options.other_volume);
            note(L"Other: footsteps, impacts, UI sounds\nand uncategorized effects.");
        } else if (page_ == 5) {
            add(ItemKind::Reflections, L"Water reflections", nullptr, RowHeight);
            note(L"Everything adds props, cars and players (slow).");
            add(ItemKind::Toggle, L"Lighting", &options.lighting, RowHeight);
            note(L"Off: unlit world and players.\nSkips shading for better FPS.");
            add(ItemKind::Toggle, L"Windowed borderless  (F11)", &options.borderless, RowHeight);
            add(ItemKind::Toggle, L"HDR lighting", &options.hdr, RowHeight);
            note(L"The map's own brightness range and fog.\nChanges the next time a demo or map loads.");
            add(ItemKind::Toggle, L"Bloom", &options.bloom, RowHeight);
            add(ItemKind::Antialiasing, L"Anti-aliasing", nullptr, RowHeight);
            add(ItemKind::Toggle, L"Draw distance as in game  (faster)", &options.game_draw_distance, RowHeight);
            add(ItemKind::LightRange, L"Car light range", nullptr, RowHeight);
            note(L"How far away cars' headlights, sirens and light\nbars light the street and props. The game: 1000.");
        } else if (page_ == 6) {
            constexpr int InfoRow = 23;  // the longest page: tighter rows keep it on a 660px window
            add(ItemKind::Toggle, L"Names above players", &options.names, InfoRow);
            add(ItemKind::Toggle, L"Steam names", &options.steam_names, InfoRow);
            add(ItemKind::Toggle, L"SteamIDs", &options.steam_ids, InfoRow);
            add(ItemKind::Toggle, L"Job titles", &options.tag_job, InfoRow);
            add(ItemKind::Toggle, L"Health (HP)", &options.tag_health, InfoRow);
            add(ItemKind::Toggle, L"Names on dead bodies", &options.names_on_bodies, InfoRow);
            add(ItemKind::Heading, L"Status under the name", nullptr, HeadingHeight);
            add(ItemKind::Toggle, L"Handcuffed / zip-tied", &options.tag_restrained, InfoRow);
            add(ItemKind::Toggle, L"Surrendering", &options.tag_surrendering, InfoRow);
            add(ItemKind::Toggle, L"On TeamSpeak", &options.tag_teamspeak, InfoRow);
            add(ItemKind::Toggle, L"On phone", &options.tag_phone, InfoRow);
            add(ItemKind::Toggle, L"Robber", &options.tag_robber, InfoRow);
            add(ItemKind::Toggle, L"Warranted", &options.tag_warrant, InfoRow);
            add(ItemKind::Toggle, L"BOLO", &options.tag_bolo, InfoRow);
            add(ItemKind::Toggle, L"Search warrant", &options.tag_search_warrant, InfoRow);
            add(ItemKind::Toggle, L"NLR countdown", &options.tag_nlr, InfoRow);
            add(ItemKind::Toggle, L"Reloading", &options.tag_reloading, InfoRow);
            add(ItemKind::Toggle, L"Scoped in (sniper rifles)", &options.tag_scoped, InfoRow);
            add(ItemKind::Toggle, L"Aiming down sights", &options.tag_aiming, InfoRow);
        }
        y += 6;
        add(ItemKind::Back, L"Back to settings", nullptr, ButtonHeight);
        y += 6;
    }
    y += 6;
    add(ItemKind::Resume, L"Resume", nullptr, ButtonHeight);
    if (page_ == 0) {
        y += 6;
        add(ItemKind::MainMenu, L"Back to main menu", nullptr, ButtonHeight);
        y += 6;
        add(ItemKind::Quit, L"Quit", nullptr, ButtonHeight);
    }
    height = y + Pad;
    return items;
}

void EscMenu::set_visible(bool visible) {
    if (!window_ || visible == visible_) return;
    visible_ = visible;
    if (!visible) {
        stop_capture();
        confirm_unload_ = false;
        page_ = 0;
        if (drag_level_) {
            drag_level_ = nullptr;
            ReleaseCapture();
            settings().save();
        }
        ShowWindow(window_, SW_HIDE);
        hover_ = -1;
    } else {
        placed_x_ = -1;
        update();
    }
}

void EscMenu::show_help() {
    if (!window_) return;
    stop_capture();
    confirm_unload_ = false;
    page_ = HelpPage;
    hover_ = -1;
    if (!visible_) set_visible(true);
    else update();
    InvalidateRect(window_, nullptr, FALSE);
}

void EscMenu::update() {
    if (!window_ || !visible_) return;
    if (IsIconic(owner_)) {
        ShowWindow(window_, SW_HIDE);
        return;
    }
    int height = 0;
    const int width = menu_width(page_);
    layout(width, height);
    RECT client{};
    GetClientRect(owner_, &client);
    POINT origin{(client.right - width) / 2, std::max<int>(8, (client.bottom - height) / 2)};
    ClientToScreen(owner_, &origin);
    if (origin.x != placed_x_ || origin.y != placed_y_ || height != placed_height_) {
        SetWindowPos(window_, HWND_TOP, origin.x, origin.y, width, height,
                     SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        placed_x_ = origin.x;
        placed_y_ = origin.y;
        placed_height_ = height;
        InvalidateRect(window_, nullptr, FALSE);
    }
    if (!IsWindowVisible(window_)) {
        ShowWindow(window_, SW_SHOWNOACTIVATE);
        InvalidateRect(window_, nullptr, FALSE);
    }
}

void EscMenu::paint_preview(HDC dc, int client_width, int client_height) {
    int height = 0;
    const int width = menu_width(page_);
    layout(width, height);
    SetViewportOrgEx(dc, (client_width - width) / 2, std::max<int>(8, (client_height - height) / 2), nullptr);
    paint(dc, width, height);
    SetViewportOrgEx(dc, 0, 0, nullptr);
}

void EscMenu::preview_help() {
    page_ = HelpPage;
}

void EscMenu::stop_capture() {
    capture_action_ = -1;
    settings().capturing_key = false;
}

void EscMenu::capture_key(int virtual_key) {
    if (capture_action_ < 0) return;
    auto& options = settings();
    if (virtual_key != VK_ESCAPE) {
        const bool clear = virtual_key == VK_BACK || virtual_key == VK_DELETE;
        options.keys[capture_action_][capture_slot_] = clear ? 0 : virtual_key;
        options.save();
        if (actions_.changed) actions_.changed();
    }
    stop_capture();
    if (window_) InvalidateRect(window_, nullptr, FALSE);
}

void EscMenu::activate(const Item& item) {
    auto& options = settings();
    if (item.kind != ItemKind::Binding) stop_capture();
    switch (item.kind) {
    case ItemKind::Page:
        page_ = item.page;
        hover_ = -1;
        update();
        break;
    case ItemKind::Back:
        page_ = 0;
        hover_ = -1;
        update();
        break;
    case ItemKind::Binding:
        // A second click on the waiting box cancels.
        if (capture_action_ == item.action && capture_slot_ == item.slot) {
            stop_capture();
        } else {
            capture_action_ = item.action;
            capture_slot_ = item.slot;
            options.capturing_key = true;
        }
        break;
    case ItemKind::ResetKeys:
        options.keys = default_key_bindings();
        options.save();
        if (actions_.changed) actions_.changed();
        break;
    case ItemKind::Esp:
        options.outline_all_players = item.esp_mode != 0;
        options.names_through_walls = item.esp_mode == 2;
        options.save();
        if (actions_.changed) actions_.changed();
        break;
    case ItemKind::Toggle:
        if (item.flag) *item.flag = !*item.flag;
        options.save();
        if (actions_.changed) actions_.changed();
        break;
    case ItemKind::Antialiasing:
        options.antialiasing = ViewerSettings::next_antialiasing(options.antialiasing);
        options.save();
        if (actions_.changed) actions_.changed();
        break;
    case ItemKind::ViewMode:
        options.set_view_mode(ViewerSettings::next_view_mode(options.view_mode()));
        options.save();
        if (actions_.changed) actions_.changed();
        break;
    case ItemKind::LightRange:
        options.car_light_range = ViewerSettings::next_car_light_range(options.car_light_range);
        options.save();
        if (actions_.changed) actions_.changed();
        break;
    case ItemKind::Reflections:
        options.reflections = ViewerSettings::next_reflections(options.reflections);
        options.save();
        if (actions_.changed) actions_.changed();
        break;
    case ItemKind::VolumeDown:
        if (item.level) *item.level = std::max(item.level_min, *item.level - 10);
        options.save();
        if (actions_.changed) actions_.changed();
        break;
    case ItemKind::VolumeUp:
        if (item.level) *item.level = std::min(item.level_max, *item.level + 10);
        options.save();
        if (actions_.changed) actions_.changed();
        break;
    case ItemKind::Resume:
        if (actions_.resume) actions_.resume();
        break;
    case ItemKind::MainMenu:
        confirm_unload_ = true;
        hover_ = -1;
        update();
        break;
    case ItemKind::CancelUnload:
        confirm_unload_ = false;
        hover_ = -1;
        update();
        break;
    case ItemKind::ConfirmUnload:
        confirm_unload_ = false;
        if (actions_.main_menu) actions_.main_menu();
        break;
    case ItemKind::Quit:
        if (actions_.quit) actions_.quit();
        break;
    default:
        break;
    }
    InvalidateRect(window_, nullptr, FALSE);
}

void EscMenu::paint(HDC dc, int width, int height) {
    static const HFONT title_font = make_font(22, FW_BOLD);
    static const HFONT heading_font = make_font(14, FW_BOLD);
    static const HFONT body_font = make_font(14, FW_NORMAL);
    RECT all{0, 0, width, height};
    HBRUSH fill = CreateSolidBrush(Background);
    FillRect(dc, &all, fill);
    DeleteObject(fill);
    HBRUSH frame = CreateSolidBrush(Border);
    FrameRect(dc, &all, frame);
    DeleteObject(frame);
    SetBkMode(dc, TRANSPARENT);

    SelectObject(dc, title_font);
    SetTextColor(dc, RGB(240, 240, 240));
    RECT title{Pad, Pad - 4, width - Pad, Pad + 30};
    DrawTextW(dc, confirm_unload_ ? L"GMod Replay  -  Unload scene?" : page_ == HelpPage ? L"GMod Replay  -  Controls" : L"GMod Replay  -  Options",
              -1, &title, DT_LEFT | DT_SINGLELINE);

    int unused = 0;
    const auto items = layout(width, unused);
    for (std::size_t index = 0; index < items.size(); ++index) {
        const auto& item = items[index];
        const bool hot = static_cast<int>(index) == hover_;
        switch (item.kind) {
        case ItemKind::VolumeTrack:
        case ItemKind::Note: {
            if (item.level) {
                RECT track = item.rect;
                track.top += 8;
                track.bottom -= 8;
                HBRUSH empty = CreateSolidBrush(RGB(50, 60, 74));
                FillRect(dc, &track, empty);
                DeleteObject(empty);
                track.right = track.left + (track.right - track.left) * (*item.level - item.level_min)
                    / std::max(1, item.level_max - item.level_min);
                HBRUSH full = CreateSolidBrush(Border);
                FillRect(dc, &track, full);
                DeleteObject(full);
            } else {
                SelectObject(dc, body_font);
                SetTextColor(dc, RGB(180, 190, 205));
                RECT text = item.rect;
                DrawTextW(dc, item.label.c_str(), -1, &text, DT_LEFT | DT_WORDBREAK);
            }
            break;
        }
        case ItemKind::Control: {
            SelectObject(dc, heading_font);
            SetTextColor(dc, RGB(235, 235, 235));
            RECT key{item.rect.left + 6, item.rect.top, item.rect.left + 136, item.rect.bottom};
            DrawTextW(dc, item.key.c_str(), -1, &key, DT_LEFT | DT_TOP | DT_SINGLELINE);
            SelectObject(dc, body_font);
            SetTextColor(dc, RGB(180, 190, 205));
            RECT text{item.rect.left + 140, item.rect.top, item.rect.right, item.rect.bottom};
            DrawTextW(dc, item.label.c_str(), -1, &text, DT_LEFT | DT_TOP);
            break;
        }
        case ItemKind::Heading: {
            const bool is_volume = item.label.rfind(L"Volume", 0) == 0;
            SelectObject(dc, heading_font);
            SetTextColor(dc, is_volume ? RGB(235, 235, 235) : RGB(130, 180, 235));
            RECT text = item.rect;
            DrawTextW(dc, item.label.c_str(), -1, &text,
                      (is_volume ? DT_CENTER : DT_LEFT) | DT_VCENTER | DT_SINGLELINE);
            if (!is_volume) {
                HPEN pen = CreatePen(PS_SOLID, 1, RGB(50, 70, 95));
                HGDIOBJ old = SelectObject(dc, pen);
                MoveToEx(dc, item.rect.left, item.rect.bottom - 3, nullptr);
                LineTo(dc, item.rect.right, item.rect.bottom - 3);
                SelectObject(dc, old);
                DeleteObject(pen);
            }
            break;
        }
        case ItemKind::Esp:
        case ItemKind::Toggle: {
            if (hot) {
                HBRUSH hover = CreateSolidBrush(HoverFill);
                FillRect(dc, &item.rect, hover);
                DeleteObject(hover);
            }
            const int box = 14;
            const int top = item.rect.top + (RowHeight - box) / 2;
            RECT check{item.rect.left + 6, top, item.rect.left + 6 + box, top + box};
            const bool radio = item.kind == ItemKind::Esp;
            const auto& options = settings();
            const int esp_mode = !options.outline_all_players ? 0 : options.names_through_walls ? 2 : 1;
            const bool selected = radio ? item.esp_mode == esp_mode : item.flag && *item.flag;
            if (radio) {
                HPEN pen = CreatePen(PS_SOLID, 1, RGB(150, 160, 175));
                auto old_pen = SelectObject(dc, pen);
                auto old_brush = SelectObject(dc, GetStockObject(HOLLOW_BRUSH));
                Ellipse(dc, check.left, check.top, check.right, check.bottom);
                if (selected) {
                    HBRUSH on = CreateSolidBrush(RGB(70, 200, 110));
                    SelectObject(dc, on);
                    SelectObject(dc, GetStockObject(NULL_PEN));
                    Ellipse(dc, check.left + 3, check.top + 3, check.right - 3, check.bottom - 3);
                    SelectObject(dc, old_brush);
                    DeleteObject(on);
                }
                SelectObject(dc, old_pen);
                SelectObject(dc, old_brush);
                DeleteObject(pen);
            } else {
                HBRUSH border = CreateSolidBrush(RGB(150, 160, 175));
                FrameRect(dc, &check, border);
                DeleteObject(border);
            }
            if (!radio && selected) {
                RECT inner{check.left + 3, check.top + 3, check.right - 3, check.bottom - 3};
                HBRUSH on = CreateSolidBrush(RGB(70, 200, 110));
                FillRect(dc, &inner, on);
                DeleteObject(on);
            }
            SelectObject(dc, body_font);
            SetTextColor(dc, RGB(230, 230, 230));
            RECT text{item.rect.left + 30, item.rect.top, item.rect.right, item.rect.bottom};
            DrawTextW(dc, item.label.c_str(), -1, &text, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            break;
        }
        case ItemKind::Binding: {
            // A key box: its key, "press a key" while waiting, amber when another action
            // shares the key (Shift being both fly faster and play / pause is meant).
            const auto& options = settings();
            const int key = options.keys[item.action][item.slot];
            const bool waiting = capture_action_ == item.action && capture_slot_ == item.slot;
            bool shared = false;
            const auto action = static_cast<KeyAction>(item.action);
            const bool shift_pair = action == KeyAction::FlyFaster || action == KeyAction::PlayPause;
            for (int other = 0; other < KeyActionCount && key != 0 && !shared; ++other) {
                const auto other_action = static_cast<KeyAction>(other);
                if (other == item.action
                    || (shift_pair && (other_action == KeyAction::FlyFaster || other_action == KeyAction::PlayPause)))
                    continue;
                shared = options.keys[other][0] == key || options.keys[other][1] == key;
            }
            COLORREF fill = waiting ? Border : hot ? RGB(70, 80, 98) : RGB(44, 50, 62);
            HBRUSH brush = CreateSolidBrush(fill);
            HPEN pen = CreatePen(PS_SOLID, 1, waiting ? RGB(140, 190, 240) : RGB(80, 90, 108));
            HGDIOBJ old_brush = SelectObject(dc, brush);
            HGDIOBJ old_pen = SelectObject(dc, pen);
            RoundRect(dc, item.rect.left, item.rect.top, item.rect.right, item.rect.bottom, 6, 6);
            SelectObject(dc, old_brush);
            SelectObject(dc, old_pen);
            DeleteObject(brush);
            DeleteObject(pen);
            SelectObject(dc, body_font);
            SetTextColor(dc, waiting ? RGB(255, 255, 255) : key == 0 ? RGB(110, 120, 135)
                : shared ? RGB(240, 180, 60) : RGB(235, 235, 235));
            const std::wstring text = waiting ? L"Press a key" : key_name(key);
            RECT box = item.rect;
            DrawTextW(dc, text.c_str(), -1, &box, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS);
            break;
        }
        case ItemKind::Antialiasing:
        case ItemKind::ViewMode:
        case ItemKind::LightRange:
        case ItemKind::Reflections: {
            // One row that steps through the choices: the name on the left, the choice on the right.
            if (hot) {
                HBRUSH hover = CreateSolidBrush(HoverFill);
                FillRect(dc, &item.rect, hover);
                DeleteObject(hover);
            }
            const int samples = settings().antialiasing;
            const int reflections = settings().reflections;
            const int range = settings().car_light_range;
            const wchar_t* choice = item.kind == ItemKind::LightRange
                ? (range >= 3000 ? L"3000" : range >= 2000 ? L"2000" : range >= 1500 ? L"1500" : L"1000  (game)")
                : item.kind == ItemKind::ViewMode
                ? ViewerSettings::view_mode_name(settings().view_mode())
                : item.kind == ItemKind::Reflections
                ? (reflections >= 2 ? L"Everything" : reflections == 1 ? L"Sky and world" : L"Off")
                : samples >= 8 ? L"8x" : samples >= 4 ? L"4x" : samples >= 2 ? L"2x" : L"Off";
            SelectObject(dc, body_font);
            SetTextColor(dc, RGB(230, 230, 230));
            RECT text{item.rect.left + 30, item.rect.top, item.rect.right, item.rect.bottom};
            DrawTextW(dc, item.label.c_str(), -1, &text, DT_LEFT | DT_VCENTER | DT_SINGLELINE);
            SelectObject(dc, heading_font);
            SetTextColor(dc, RGB(130, 180, 235));
            RECT value{item.rect.left, item.rect.top, item.rect.right - 8, item.rect.bottom};
            DrawTextW(dc, choice, -1, &value, DT_RIGHT | DT_VCENTER | DT_SINGLELINE);
            break;
        }
        case ItemKind::Page:
        case ItemKind::Back:
        case ItemKind::ResetKeys:
        case ItemKind::VolumeDown:
        case ItemKind::VolumeUp:
        case ItemKind::Resume:
        case ItemKind::MainMenu:
        case ItemKind::ConfirmUnload:
        case ItemKind::CancelUnload:
        case ItemKind::Quit: {
            const bool primary = item.kind == ItemKind::Resume;
            const bool danger = item.kind == ItemKind::Quit;
            COLORREF color = primary ? RGB(40, 120, 60) : danger ? RGB(120, 45, 45) : RGB(60, 66, 80);
            if (hot) color = RGB(GetRValue(color) + 25, GetGValue(color) + 25, GetBValue(color) + 25);
            HBRUSH button = CreateSolidBrush(color);
            HPEN pen = CreatePen(PS_SOLID, 1, RGB(0, 0, 0));
            HGDIOBJ old_brush = SelectObject(dc, button);
            HGDIOBJ old_pen = SelectObject(dc, pen);
            RoundRect(dc, item.rect.left, item.rect.top, item.rect.right, item.rect.bottom, 8, 8);
            SelectObject(dc, old_brush);
            SelectObject(dc, old_pen);
            DeleteObject(button);
            DeleteObject(pen);
            SelectObject(dc, heading_font);
            SetTextColor(dc, RGB(255, 255, 255));
            const wchar_t* label = item.kind == ItemKind::VolumeDown ? L"-"
                : item.kind == ItemKind::VolumeUp ? L"+" : item.label.c_str();
            RECT text = item.rect;
            DrawTextW(dc, label, -1, &text, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
            break;
        }
        }
    }
}

void EscMenu::set_drag_level(int x) {
    if (!drag_level_) return;
    // Snapped to steps of 10, like the - / + buttons.
    const int raw = drag_min_ + (x - drag_rect_.left) * (drag_max_ - drag_min_) / std::max<int>(1, drag_rect_.right - drag_rect_.left);
    const int value = std::clamp<int>(drag_max_ - drag_min_ > 100 ? (raw + 5) / 10 * 10 : raw, drag_min_, drag_max_);
    if (*drag_level_ == value) return;
    *drag_level_ = value;
    if (actions_.changed) actions_.changed();
    InvalidateRect(window_, nullptr, FALSE);
}

LRESULT EscMenu::handle(UINT message, WPARAM wparam, LPARAM lparam) {
    switch (message) {
    case WM_MOUSEACTIVATE:
        return MA_NOACTIVATE;
    case WM_ERASEBKGND:
        return 1;
    case WM_PAINT: {
        PAINTSTRUCT paint_info{};
        HDC target = BeginPaint(window_, &paint_info);
        RECT client{};
        GetClientRect(window_, &client);
        HDC dc = CreateCompatibleDC(target);
        HBITMAP bitmap = CreateCompatibleBitmap(target, client.right, client.bottom);
        HGDIOBJ previous = SelectObject(dc, bitmap);
        paint(dc, client.right, client.bottom);
        BitBlt(target, 0, 0, client.right, client.bottom, dc, 0, 0, SRCCOPY);
        SelectObject(dc, previous);
        DeleteObject(bitmap);
        DeleteDC(dc);
        EndPaint(window_, &paint_info);
        return 0;
    }
    case WM_MOUSEMOVE: {
        if (drag_level_) {
            set_drag_level(static_cast<short>(LOWORD(lparam)));
            return 0;
        }
        if (!tracking_leave_) {
            TRACKMOUSEEVENT track{sizeof(track), TME_LEAVE, window_, 0};
            TrackMouseEvent(&track);
            tracking_leave_ = true;
        }
        const POINT at{static_cast<short>(LOWORD(lparam)), static_cast<short>(HIWORD(lparam))};
        RECT client{};
        GetClientRect(window_, &client);
        int unused = 0;
        const auto items = layout(client.right, unused);
        int hit = -1;
        for (std::size_t index = 0; index < items.size(); ++index) {
            if (items[index].kind != ItemKind::Heading && items[index].kind != ItemKind::Note && items[index].kind != ItemKind::Control && PtInRect(&items[index].rect, at)) {
                hit = static_cast<int>(index);
            }
        }
        if (hit != hover_) {
            hover_ = hit;
            InvalidateRect(window_, nullptr, FALSE);
        }
        return 0;
    }
    case WM_MOUSELEAVE:
        tracking_leave_ = false;
        hover_ = -1;
        InvalidateRect(window_, nullptr, FALSE);
        return 0;
    case WM_LBUTTONUP:
        if (drag_level_) {
            set_drag_level(static_cast<short>(LOWORD(lparam)));
            drag_level_ = nullptr;
            ReleaseCapture();
            settings().save();
        }
        return 0;
    case WM_CAPTURECHANGED:
        if (drag_level_) {
            drag_level_ = nullptr;
            settings().save();
        }
        return 0;
    case WM_LBUTTONDOWN: {
        const POINT at{static_cast<short>(LOWORD(lparam)), static_cast<short>(HIWORD(lparam))};
        RECT client{};
        GetClientRect(window_, &client);
        int unused = 0;
        const auto items = layout(client.right, unused);
        for (const auto& item : items) {
            if (item.kind != ItemKind::Heading && item.kind != ItemKind::Note && item.kind != ItemKind::Control && PtInRect(&item.rect, at)) {
                if (item.kind == ItemKind::VolumeTrack) {
                    drag_level_ = item.level;
                    drag_rect_ = item.rect;
                    drag_min_ = item.level_min;
                    drag_max_ = item.level_max;
                    SetCapture(window_);
                    set_drag_level(at.x);
                } else {
                    activate(item);
                }
                break;
            }
        }
        return 0;
    }
    default:
        return DefWindowProcW(window_, message, wparam, lparam);
    }
}

LRESULT CALLBACK EscMenu::window_proc(HWND window, UINT message, WPARAM wparam, LPARAM lparam) {
    EscMenu* self = nullptr;
    if (message == WM_NCCREATE) {
        self = static_cast<EscMenu*>(reinterpret_cast<CREATESTRUCTW*>(lparam)->lpCreateParams);
        SetWindowLongPtrW(window, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self));
        if (self) self->window_ = window;
    } else {
        self = reinterpret_cast<EscMenu*>(GetWindowLongPtrW(window, GWLP_USERDATA));
    }
    if (self) return self->handle(message, wparam, lparam);
    return DefWindowProcW(window, message, wparam, lparam);
}

} // namespace gmod::ui
