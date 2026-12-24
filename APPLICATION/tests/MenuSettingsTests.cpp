#include "ui/EscMenu.h"
#include "ui/Settings.h"
#include "audio/SoundCategory.h"

#include <filesystem>
#include <fstream>
#include <iostream>
#include <stdexcept>

namespace {
void require(bool value, const char* message) {
    if (!value) throw std::runtime_error(message);
}

void click(HWND window, int x, int y) {
    SendMessageW(window, WM_LBUTTONDOWN, MK_LBUTTON, MAKELPARAM(x, y));
    SendMessageW(window, WM_LBUTTONUP, 0, MAKELPARAM(x, y));
}

// Optional review artifacts use the same GDI painter as the live menu.
void preview(gmod::ui::EscMenu& menu, const std::filesystem::path& path) {
    constexpr int width = 640, height = 660;
    BITMAPINFO info{};
    info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    info.bmiHeader.biWidth = width;
    info.bmiHeader.biHeight = -height;
    info.bmiHeader.biPlanes = 1;
    info.bmiHeader.biBitCount = 32;
    info.bmiHeader.biCompression = BI_RGB;
    void* pixels = nullptr;
    HDC dc = CreateCompatibleDC(nullptr);
    HBITMAP bitmap = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &pixels, nullptr, 0);
    require(bitmap != nullptr, "Cannot create menu preview.");
    auto old = SelectObject(dc, bitmap);
    menu.paint_preview(dc, width, height);
    GdiFlush();
    BITMAPFILEHEADER header{};
    header.bfType = 0x4d42;
    header.bfOffBits = sizeof(header) + sizeof(BITMAPINFOHEADER);
    header.bfSize = header.bfOffBits + width * height * 4;
    std::ofstream out(path, std::ios::binary);
    out.write(reinterpret_cast<const char*>(&header), sizeof(header));
    out.write(reinterpret_cast<const char*>(&info.bmiHeader), sizeof(BITMAPINFOHEADER));
    out.write(static_cast<const char*>(pixels), width * height * 4);
    SelectObject(dc, old);
    DeleteObject(bitmap);
    DeleteDC(dc);
    require(out.good(), "Cannot write preview.");
}
}

int main(int argc, char** argv) {
    const auto root = std::filesystem::temp_directory_path()
        / ("gmod-menu-settings-" + std::to_string(GetCurrentProcessId()));
    try {
        // The process exits with its own environment; the user's settings are never touched.
        require(SetEnvironmentVariableW(L"APPDATA", root.c_str()) != FALSE, "Cannot isolate settings.");
        using namespace gmod::audio;
        require(sound_category("VEHICLES\\tdmcars\\bmw1m\\idle.wav") == SoundCategory::Cars, "Engine category.");
        require(sound_category("vehicles/car_siren.wav") == SoundCategory::Alarms, "Vehicle siren priority.");
        require(sound_category("perp2.5/house_alarm_long.mp3", true) == SoundCategory::Alarms, "Map alarm category.");
        require(sound_category("doors/door_open_001.wav") == SoundCategory::Doors, "Door category.");
        require(sound_category("custom/rifle.mp3", false, true) == SoundCategory::Gunshots, "Explicit gunfire category.");
        require(sound_category("ambience/exterior/wind.mp3") == SoundCategory::Ambient, "Recorded ambience category.");
        require(sound_category("custom/wind.mp3", true) == SoundCategory::Ambient, "Soundscape category.");
        require(sound_category("player/footsteps/concrete1.wav") == SoundCategory::Other, "Footstep category.");
        auto& settings = gmod::ui::settings();
        require(settings.flashbang_screen, "Flashbang screen must default to enabled.");
        require(settings.reflections == 0 && settings.lighting,"Graphics defaults are incorrect.");
        require(gmod::ui::ViewerSettings::next_reflections(0) == 1 && gmod::ui::ViewerSettings::next_reflections(1) == 2
            && gmod::ui::ViewerSettings::next_reflections(2) == 0, "Water reflections must step off, sky and world, everything.");
        require(settings.hdr && settings.bloom && settings.antialiasing == 4, "HDR, bloom and 4x anti-aliasing must default to on.");
        settings.names_through_walls = true; // Legacy independent name setting.
        require(!settings.esp_through_walls(), "Legacy names must respect ESP None.");
        HWND owner = CreateWindowExW(0, L"STATIC", L"", WS_POPUP, 0, 0, 1200, 680,
                                     nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
        require(owner != nullptr, "Cannot create menu owner.");
        int changes = 0, resumes = 0;
        {
            gmod::ui::EscMenu menu(owner, {[&] { ++resumes; }, {}, {}, [&] { ++changes; }});
            menu.set_visible(true);
            HWND window = nullptr;
            do {
                window = FindWindowExW(nullptr, window, L"GModReplayEscMenu", nullptr);
            } while (window && GetWindowThreadProcessId(window, nullptr) != GetCurrentThreadId());
            require(window != nullptr, "Cannot create menu.");
            const auto capture = [&](const char* name) {
                if (argc > 1) {
                    std::filesystem::create_directories(argv[1]);
                    preview(menu, std::filesystem::path(argv[1]) / name);
                }
            };
            capture("settings.bmp");
            click(window, 200, 110); // Display submenu.
            capture("display-none.bmp");
            click(window, 200, 159);
            require(settings.outline_all_players && !settings.esp_through_walls(), "ESP Outline selection.");
            click(window, 200, 159);
            require(settings.outline_all_players && !settings.esp_through_walls(), "Selected ESP option must remain selected.");
            capture("display-outline.bmp");
            click(window, 200, 184);
            require(settings.esp_through_walls(), "ESP through-walls selection.");
            capture("display-through-walls.bmp");
            click(window, 200, 134);
            require(!settings.outline_all_players && !settings.esp_through_walls(), "ESP None selection.");
            click(window, 200, 184);
            require(settings.esp_through_walls(), "ESP mode must support direct selection from None.");
            click(window, 200, 134);
            require(!settings.aim_lines, "Aim lines must default to off.");
            click(window, 200, 236); // Aim lines.
            require(settings.aim_lines, "Display aim-lines toggle did not enable aim lines.");
            {
                gmod::ui::ViewerSettings aim_restored;
                aim_restored.load();
                require(aim_restored.aim_lines, "Enabled aim lines did not persist.");
            }
            click(window, 200, 236);
            require(!settings.aim_lines, "Display aim-lines toggle did not disable aim lines.");
            settings.crosshair = 2;
            require(settings.save(), "Cannot save crosshair mode.");
            {
                gmod::ui::ViewerSettings crosshair_restored;
                crosshair_restored.load();
                require(crosshair_restored.crosshair == 2, "Crosshair mode did not persist.");
            }
            settings.crosshair = 0;
            click(window, 200, 261); // Flashbang white-screen effect.
            require(!settings.flashbang_screen, "Display flashbang toggle did not disable the white screen.");
            gmod::ui::ViewerSettings flash_restored;
            flash_restored.load();
            require(!flash_restored.flashbang_screen, "Disabled flashbang screen did not persist.");
            capture("display-flash-disabled.bmp");
            click(window, 200, 261);
            require(settings.flashbang_screen, "Display flashbang toggle did not re-enable the white screen.");
            flash_restored.load();
            require(flash_restored.flashbang_screen, "Enabled flashbang screen did not persist.");
            click(window, 200, 350); // Back.
            click(window, 200, 230); // Audio submenu.
            RECT rect{};
            GetClientRect(window, &rect);
            require(rect.bottom <= 644, "Audio menu exceeds a 660px client area.");
            for (int row = 0; row < 8; ++row) click(window, 40, 126 + row * 47);
            int* levels[]{&settings.volume, &settings.cars_volume, &settings.voices_volume,
                &settings.gunshots_volume, &settings.doors_volume, &settings.alarms_volume,
                &settings.ambient_volume, &settings.other_volume};
            for (const auto level : levels) require(*level == 90, "Audio row edited the wrong category.");
            for (int i = 0; i < 12; ++i) click(window, 40, 173);
            require(settings.cars_volume == 0 && settings.volume == 90, "Category mute or lower bound failed.");
            for (int i = 0; i < 12; ++i) click(window, 400, 173);
            require(settings.cars_volume == 100, "Category upper bound failed.");
            click(window, 220, 173);
            require(settings.cars_volume == 50, "Clicking the volume track must set its position.");
            SendMessageW(window, WM_LBUTTONDOWN, MK_LBUTTON, MAKELPARAM(220, 173));
            SendMessageW(window, WM_MOUSEMOVE, MK_LBUTTON, MAKELPARAM(500, 173));
            SendMessageW(window, WM_LBUTTONUP, 0, MAKELPARAM(500, 173));
            require(settings.cars_volume == 100, "Dragging beyond the track must clamp to full volume.");
            capture("audio.bmp");
            gmod::ui::ViewerSettings restored;
            restored.load();
            require(restored.volume == 90 && restored.cars_volume == 100 && restored.voices_volume == 90
                && restored.gunshots_volume == 90 && restored.doors_volume == 90 && restored.alarms_volume == 90
                && restored.ambient_volume == 90 && restored.other_volume == 90, "Audio levels did not persist.");
            require(!restored.outline_all_players && !restored.esp_through_walls(), "ESP mode did not persist.");
            click(window, 200, 576); // Resume from Audio.
            require(resumes == 1 && changes > 0, "Menu callbacks failed.");
            menu.set_visible(false);
            menu.set_visible(true);
            click(window, 200, 150); // HUD submenu.
            click(window, 200, 106);
            require(!settings.car_speed, "HUD toggle failed.");
            click(window, 200, 341); // Back.
            click(window, 200, 190); // Effects submenu.
            click(window, 200, 106);
            require(!settings.decals, "Effects toggle failed.");
            menu.set_visible(false);
            menu.set_visible(true);
            click(window,200,270); // Graphics submenu.
            click(window,200,106);
            click(window,200,167);
            require(settings.reflections == 1 && !settings.lighting,"Graphics toggles failed.");
            click(window,200,228);
            require(settings.borderless,"Borderless toggle failed.");
            click(window,200,253); // HDR lighting.
            click(window,200,314); // Bloom.
            require(!settings.hdr && !settings.bloom, "HDR and bloom toggles failed.");
            click(window,200,339); // Anti-aliasing steps 4x -> 8x -> off -> 2x.
            require(settings.antialiasing == 8, "Anti-aliasing did not step from 4x to 8x.");
            click(window,200,339);
            require(settings.antialiasing == 1, "Anti-aliasing did not wrap from 8x to off.");
            click(window,200,339);
            require(settings.antialiasing == 2, "Anti-aliasing did not step from off to 2x.");
            click(window,200,364); // Draw distance as in game.
            require(settings.game_draw_distance, "Draw distance toggle failed.");
            {
                RECT graphics_rect{};
                GetClientRect(window, &graphics_rect);
                require(graphics_rect.bottom <= 644, "Graphics menu exceeds a 660px client area.");
            }
            capture("graphics.bmp");
            restored.load();
            require(restored.reflections == 1 && !restored.lighting,"Graphics settings did not persist.");
            require(restored.borderless,"Borderless setting did not persist.");
            require(!restored.hdr && !restored.bloom && restored.antialiasing == 2, "HDR, bloom or anti-aliasing did not persist.");
            require(restored.game_draw_distance, "Draw distance setting did not persist.");
            click(window,200,395); // Back to settings.
            click(window,200,270);
            click(window,200,106); // Water reflections: sky and world -> everything -> off.
            require(settings.reflections == 2, "Water reflections did not step to everything.");
            click(window,200,106);
            click(window,200,167);
            click(window,200,228);
            click(window,200,253);
            click(window,200,314);
            click(window,200,339);
            click(window,200,364);
            require(!settings.game_draw_distance, "Draw distance could not be restored.");
            require(settings.reflections == 0 && settings.lighting && !settings.borderless,"Graphics toggles could not be restored.");
            require(settings.hdr && settings.bloom && settings.antialiasing == 4, "HDR, bloom and anti-aliasing could not be restored.");
            menu.set_visible(false);
            menu.set_visible(true);
            require(settings.names && settings.steam_names && !settings.steam_ids, "Name defaults are incorrect.");
            require(settings.tag_restrained && settings.tag_surrendering && settings.tag_teamspeak && settings.tag_phone
                && settings.tag_robber && settings.tag_warrant && settings.tag_bolo && settings.tag_search_warrant
                && settings.tag_nlr && settings.tag_reloading && settings.tag_scoped, "Status defaults must be on.");
            require(!settings.tag_aiming, "Aiming down sights must default to off.");
            click(window,200,310); // Player information submenu.
            {
                RECT info_rect{};
                GetClientRect(window, &info_rect);
                require(info_rect.bottom <= 644, "Player information menu exceeds a 660px client area.");
            }
            click(window,200,156); // SteamIDs.
            click(window,200,455); // NLR countdown.
            click(window,200,524); // Aiming down sights.
            require(settings.steam_ids && !settings.tag_nlr && settings.tag_aiming, "Player information toggles failed.");
            capture("player-information.bmp");
            restored.load();
            require(restored.steam_ids && !restored.tag_nlr && restored.tag_aiming, "Player information did not persist.");
            click(window,200,156);
            click(window,200,455);
            click(window,200,524);
            require(!settings.steam_ids && settings.tag_nlr && !settings.tag_aiming, "Player information toggles could not be restored.");
            click(window,200,559); // Back to settings.
            {
                using gmod::ui::ViewMode;
                const auto custom = settings;
                click(window,200,310);
                require(!settings.tag_health, "Health must default to off.");
                click(window,200,202); // Health (HP).
                require(settings.tag_health, "Health toggle failed.");
                restored.load();
                require(restored.tag_health, "Health did not persist.");
                click(window,200,559);
                settings.set_view_mode(ViewMode::Analytic);
                require(settings.tag_health && settings.view_mode() == ViewMode::Analytic, "Analytic must show health.");
                settings.set_view_mode(ViewMode::Perp);
                require(!settings.tag_health, "PERP must not show health.");
                settings = custom;
                require(settings.save(), "Cannot restore settings.");
            }
            click(window,200,310);
            click(window,200,106); // Names above players.
            require(!settings.names, "Names toggle moved to Player information failed.");
            click(window,200,106);
            require(settings.names, "Names toggle could not be restored.");
            menu.set_visible(false);
            menu.set_visible(true);
            // Controls: sliders and rebindable keys.
            using gmod::ui::KeyAction;
            require(settings.keys_for(KeyAction::Forward)[0] == 'W'
                && settings.keys_for(KeyAction::Down)[0] == VK_CONTROL && settings.keys_for(KeyAction::Down)[1] == 'C',
                "Key defaults are incorrect.");
            click(window, 200, 350); // Controls submenu.
            capture("controls-page.bmp");
            {
                RECT controls_rect{};
                GetClientRect(window, &controls_rect);
                require(controls_rect.bottom <= 644, "Controls menu exceeds a 660px client area.");
            }
            click(window, 40, 127); // Mouse sensitivity -.
            require(settings.mouse_sensitivity == 90, "Mouse sensitivity button failed.");
            click(window, 210, 250); // Move forward, first key.
            require(menu.capturing_key() && settings.capturing_key, "Clicking a key box must wait for a key.");
            capture("controls-waiting.bmp");
            menu.capture_key('K');
            require(!menu.capturing_key() && !settings.capturing_key, "A key must end the wait.");
            require(settings.keys_for(KeyAction::Forward)[0] == 'K', "Key was not bound.");
            click(window, 210, 250);
            menu.capture_key(VK_ESCAPE);
            require(settings.keys_for(KeyAction::Forward)[0] == 'K', "Escape must cancel without changing the key.");
            click(window, 290, 250); // Move forward, second key.
            menu.capture_key(VK_XBUTTON1);
            capture("controls.bmp");
            restored.load();
            require(restored.keys_for(KeyAction::Forward)[0] == 'K' && restored.keys_for(KeyAction::Forward)[1] == VK_XBUTTON1
                && restored.mouse_sensitivity == 90, "Controls did not persist.");
            click(window, 290, 250);
            menu.capture_key(VK_DELETE);
            require(settings.keys_for(KeyAction::Forward)[1] == 0, "Delete must clear a key.");
            require(gmod::ui::key_name(VK_ADD) == L"Num +" && gmod::ui::key_name(0) == L"-"
                && gmod::ui::key_name('K') == L"K", "Key names are wrong.");
            click(window, 300, 500); // Reset keys to defaults.
            require(settings.keys == gmod::ui::default_key_bindings(), "Reset did not restore the default keys.");
            click(window, 210, 250);
            menu.set_visible(false);
            require(!settings.capturing_key, "Closing the menu must stop waiting for a key.");
        }
        DestroyWindow(owner);
        std::filesystem::remove(root / "GModReplay" / "settings.ini");
        std::filesystem::remove(root / "GModReplay");
        std::filesystem::remove(root);
        std::cout << "PASS: submenu navigation, exclusive ESP selection, audio category controls, bounds and persistence\n";
        return 0;
    } catch (const std::exception& error) {
        std::cerr << "FAIL: " << error.what() << " (settings in " << root << ")\n";
        return 1;
    }
}
