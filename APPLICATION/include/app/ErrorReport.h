#pragma once

#include <windows.h>

#include <exception>
#include <filesystem>
#include <string>
#include <string_view>
#include <vector>

// What happens when something goes wrong: the details are saved to a log file and a popup asks
// the user to send it to Joey. Errors the viewer can recover from are reported with
// write_error_report and show_error_popup; crashes on any thread are reported by the handlers
// that install_crash_handlers sets up, after which the program closes.
namespace gmod::app {

// `folder` is where the log files go. `quiet` runs (automated checks) never show a popup.
// `recent_log` returns the last lines the program printed, for the end of the log file.
void install_crash_handlers(const std::filesystem::path& folder, bool quiet,
                            std::vector<std::wstring> (*recent_log)());

// What the program is doing, for the log file.
void set_activity(std::wstring_view activity);

// How far into the demo playback is, for the log file; negative when nothing plays.
void set_demo_time(float seconds);

std::string describe_exception(const std::exception_ptr& error);

// The saved file, or an empty path when it could not be written.
std::filesystem::path write_error_report(const std::string& message);

// `closing`: the program ends after this popup, rather than going back to the menu.
void show_error_popup(HWND owner, const std::string& message, const std::filesystem::path& file, bool closing);

} // namespace gmod::app
