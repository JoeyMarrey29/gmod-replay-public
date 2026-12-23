#include "app/ErrorReport.h"

#include "app/Edition.h"
#include "app/ErrorExplanation.h"
#include "ReleaseNotesData.h"

#include <algorithm>
#include <atomic>
#include <csignal>
#include <cstdarg>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <cwchar>
#include <iterator>

namespace gmod::app {
namespace {

constexpr DWORD CppException = 0xE06D7363;
constexpr int MaxFrames = 48;
constexpr UINT CrashExitCode = 3;

// Fixed storage: after a crash the heap may be locked or damaged, so everything up to the
// recent output is written without allocating.
wchar_t g_folder[1024]{};
wchar_t g_activity[1024]{};
std::atomic<float> g_demo_time{-1.0f};
bool g_quiet = false;
std::vector<std::wstring> (*g_recent_log)() = nullptr;

struct Crash {
    CONTEXT context{};
    EXCEPTION_RECORD record{};
    char message[1024]{};
    wchar_t file[1200]{};
    HANDLE saved = nullptr;
};
Crash g_crash;
std::atomic<bool> g_crashed{false};
std::atomic<DWORD> g_report_thread{0};

void put(HANDLE file, const char* text, std::size_t size) {
    DWORD written = 0;
    WriteFile(file, text, static_cast<DWORD>(size), &written, nullptr);
}

void print(HANDLE file, const char* format, ...) {
    char text[4096];
    va_list arguments;
    va_start(arguments, format);
    const int size = std::vsnprintf(text, sizeof(text), format, arguments);
    va_end(arguments);
    if (size > 0) put(file, text, std::min<std::size_t>(static_cast<std::size_t>(size), sizeof(text) - 1));
}

void print_wide(HANDLE file, const wchar_t* text, int length = -1) {
    char utf8[4096];
    if (length < 0) length = static_cast<int>(std::wcslen(text));
    length = std::min(length, 1300);  // at most three bytes each
    const int size = WideCharToMultiByte(CP_UTF8, 0, text, length, utf8, sizeof(utf8), nullptr, nullptr);
    if (size > 0) put(file, utf8, static_cast<std::size_t>(size));
}

std::wstring widen(const std::string& text) {
    // Messages carry file names in the system code page (std::filesystem::path::string).
    const int size = MultiByteToWideChar(CP_ACP, 0, text.data(), static_cast<int>(text.size()), nullptr, 0);
    std::wstring wide(static_cast<std::size_t>(std::max(size, 0)), L'\0');
    if (size > 0) MultiByteToWideChar(CP_ACP, 0, text.data(), static_cast<int>(text.size()), wide.data(), size);
    return wide;
}

HANDLE create_report(const wchar_t* folder, const SYSTEMTIME& now, wchar_t (&path)[1200]) {
    for (int attempt = 1; attempt <= 20; ++attempt) {
        wchar_t suffix[8]{};
        if (attempt > 1) std::swprintf(suffix, std::size(suffix), L"-%d", attempt);
        std::swprintf(path, std::size(path), L"%ls\\GModReplay-error-%04d-%02d-%02d_%02d-%02d-%02d%ls.log", folder,
                      now.wYear, now.wMonth, now.wDay, now.wHour, now.wMinute, now.wSecond, suffix);
        const HANDLE file = CreateFileW(path, GENERIC_WRITE, FILE_SHARE_READ, nullptr, CREATE_NEW,
                                        FILE_ATTRIBUTE_NORMAL, nullptr);
        if (file != INVALID_HANDLE_VALUE) return file;
        if (GetLastError() != ERROR_FILE_EXISTS) break;
    }
    path[0] = L'\0';
    return INVALID_HANDLE_VALUE;
}

// Creates the log file and writes what is known about the program; the caller adds the error.
HANDLE open_report(wchar_t (&path)[1200]) {
    SYSTEMTIME now{};
    GetLocalTime(&now);
    // The folder's own parent may be missing too on a first run.
    wchar_t parent[1024]{};
    wcscpy_s(parent, g_folder);
    if (wchar_t* slash = std::wcsrchr(parent, L'\\')) *slash = L'\0';
    CreateDirectoryW(parent, nullptr);
    CreateDirectoryW(g_folder, nullptr);
    HANDLE file = create_report(g_folder, now, path);
    if (file == INVALID_HANDLE_VALUE) {
        wchar_t temporary[MAX_PATH + 1]{};
        const DWORD length = GetTempPathW(static_cast<DWORD>(std::size(temporary)), temporary);
        if (length > 0 && length < std::size(temporary)) {
            temporary[length - 1] = L'\0';  // ends in a backslash
            file = create_report(temporary, now, path);
        }
    }
    if (file == INVALID_HANDLE_VALUE) return file;

    print(file, "GMod Replay error report - please send this file to Joey\r\n\r\n");
    print(file, "Version:  %.*s (%s)\r\n", static_cast<int>(gmod::ui::release_data::version.size()),
          gmod::ui::release_data::version.data(), gmod::edition::is_public ? "public" : "private");
    print(file, "Time:     %04d-%02d-%02d %02d:%02d:%02d\r\n", now.wYear, now.wMonth, now.wDay,
          now.wHour, now.wMinute, now.wSecond);
    // GetVersionEx reports an older Windows to programs without a manifest.
    using RtlGetVersionFunction = LONG(WINAPI*)(OSVERSIONINFOW*);
    if (const HMODULE ntdll = GetModuleHandleW(L"ntdll.dll")) {
        OSVERSIONINFOW version{sizeof(OSVERSIONINFOW)};
        const auto get_version = reinterpret_cast<RtlGetVersionFunction>(
            reinterpret_cast<void*>(GetProcAddress(ntdll, "RtlGetVersion")));
        if (get_version && get_version(&version) == 0)
            print(file, "Windows:  %lu.%lu.%lu\r\n", version.dwMajorVersion, version.dwMinorVersion, version.dwBuildNumber);
    }
    MEMORYSTATUSEX memory{sizeof(MEMORYSTATUSEX)};
    if (GlobalMemoryStatusEx(&memory))
        print(file, "Memory:   %llu MB free of %llu MB\r\n", memory.ullAvailPhys >> 20, memory.ullTotalPhys >> 20);
    print(file, "Activity: ");
    print_wide(file, g_activity[0] ? g_activity : L"Starting");
    print(file, "\r\n");
    if (const float time = g_demo_time; time >= 0.0f)
        print(file, "At:       %.1f seconds into the demo\r\n", time);
    return file;
}

// The error in plain words first, then the technical text.
void write_error(HANDLE file, const char* message, const wchar_t* wide_message) {
    const auto explanation = explain_error(message, g_activity);
    print(file, "\r\nWhat happened:\r\n");
    print_wide(file, explanation.happened);
    print(file, "\r\n\r\nThings to try:\r\n");
    print_wide(file, explanation.fixes);
    print(file, "\r\n\r\nTechnical error:\r\n");
    print_wide(file, wide_message);
    print(file, "\r\n");
}

void write_recent_log(HANDLE file) {
    if (!g_recent_log) return;
    print(file, "\r\nRecent output:\r\n");
    for (const auto& line : g_recent_log()) {
        print_wide(file, line.c_str(), static_cast<int>(line.size()));
        put(file, "\r\n", 2);
    }
}

// An address as "module+offset"; the offset is looked up in the .map file made with the exe.
void print_address(HANDLE file, DWORD64 address) {
    HMODULE module = nullptr;
    wchar_t path[MAX_PATH]{};
    if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                           reinterpret_cast<LPCWSTR>(address), &module)
        && GetModuleFileNameW(module, path, static_cast<DWORD>(std::size(path))) > 0) {
        const wchar_t* name = std::wcsrchr(path, L'\\');
        print_wide(file, name ? name + 1 : path);
        print(file, "+0x%llx\r\n", address - reinterpret_cast<DWORD64>(module));
    } else {
        print(file, "0x%llx\r\n", address);
    }
}

// The calls that led to `context`. The stack may be damaged, so reading it may fail part way.
int walk_stack(CONTEXT context, DWORD64* frames, int limit) {
    int count = 0;
    __try {
        while (count < limit && context.Rip != 0) {
            frames[count++] = context.Rip;
            DWORD64 base = 0;
            if (const auto entry = RtlLookupFunctionEntry(context.Rip, &base, nullptr)) {
                void* handler_data = nullptr;
                DWORD64 establisher = 0;
                RtlVirtualUnwind(UNW_FLAG_NHANDLER, base, context.Rip, entry, &context,
                                 &handler_data, &establisher, nullptr);
            } else {
                context.Rip = *reinterpret_cast<const DWORD64*>(context.Rsp);
                context.Rsp += 8;
            }
        }
    } __except (EXCEPTION_EXECUTE_HANDLER) {
    }
    return count;
}

const char* crash_name(DWORD code) {
    switch (code) {
    case EXCEPTION_ACCESS_VIOLATION: return "Access violation";
    case EXCEPTION_STACK_OVERFLOW: return "Stack overflow";
    case EXCEPTION_ILLEGAL_INSTRUCTION: return "Illegal instruction";
    case EXCEPTION_INT_DIVIDE_BY_ZERO: return "Division by zero";
    case EXCEPTION_IN_PAGE_ERROR: return "A file or memory page could not be read";
    case CppException: return "Unhandled C++ exception";
    default: return "Crash";
    }
}

void show_popup(HWND owner, const char* message, const wchar_t* wide_message, const wchar_t* file, bool closing) {
    // Static text and no allocation, for the same reason as above.
    static wchar_t text[4096];
    const auto explanation = explain_error(message, g_activity);
    std::swprintf(text, std::size(text),
        L"%ls\n\nWhat happened:\n%ls\n\nThings to try:\n%ls\n\n%ls%ls\n\nTechnical details: %.400ls%ls",
        closing ? L"GMod Replay hit a problem and has to close."
                : L"GMod Replay hit a problem and went back to the main menu.",
        explanation.happened, explanation.fixes,
        file[0] ? L"Send this to Joey! The error was saved to:\n"
                : L"Send this to Joey! The error could not be saved to a file, so send a screenshot of this message.",
        file, wide_message,
        file[0] ? L"\n\nOpen the folder with the file now?" : L"");
    const UINT icon = MB_ICONERROR | MB_SETFOREGROUND;
    const int answer = MessageBoxW(owner, text, L"Send this to Joey", (file[0] ? MB_YESNO : MB_OK) | icon);
    if (answer != IDYES) return;
    static wchar_t command[1400];
    wchar_t windows[MAX_PATH]{};
    GetWindowsDirectoryW(windows, static_cast<UINT>(std::size(windows)));
    std::swprintf(command, std::size(command), L"\"%ls\\explorer.exe\" /select,\"%ls\"", windows, file);
    STARTUPINFOW startup{sizeof(STARTUPINFOW)};
    PROCESS_INFORMATION process{};
    if (CreateProcessW(nullptr, command, nullptr, nullptr, FALSE, 0, nullptr, nullptr, &startup, &process)) {
        CloseHandle(process.hThread);
        CloseHandle(process.hProcess);
    }
}

// Runs on a thread of its own: the crashed thread may be out of stack, and showing the popup
// there would run the main window's code again.
DWORD WINAPI report_crash(void*) {
    g_report_thread = GetCurrentThreadId();
    static wchar_t wide_message[1024];
    MultiByteToWideChar(CP_ACP, 0, g_crash.message, -1, wide_message, static_cast<int>(std::size(wide_message)) - 1);
    const HANDLE file = open_report(g_crash.file);
    if (file != INVALID_HANDLE_VALUE) {
        write_error(file, g_crash.message, wide_message);
        print(file, "\r\nCall stack:\r\n");
        static DWORD64 frames[MaxFrames];
        const int count = walk_stack(g_crash.context, frames, MaxFrames);
        for (int index = 0; index < count; ++index) {
            print(file, "  ");
            print_address(file, frames[index]);
        }
        FlushFileBuffers(file);
        write_recent_log(file);
        CloseHandle(file);
    }
    SetEvent(g_crash.saved);
    if (!g_quiet) show_popup(nullptr, g_crash.message, wide_message, g_crash.file, true);
    return 0;
}

[[noreturn]] void crash(const CONTEXT& context, const char* message) {
    if (g_crashed.exchange(true)) {
        // The report itself crashed: give up. Another thread: wait for the report to end the program.
        if (GetCurrentThreadId() == g_report_thread) TerminateProcess(GetCurrentProcess(), CrashExitCode);
        Sleep(INFINITE);
    }
    g_crash.context = context;
    strncpy_s(g_crash.message, message, _TRUNCATE);
    g_crash.saved = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    const HANDLE thread = CreateThread(nullptr, 0, report_crash, nullptr, 0, nullptr);
    if (thread) {
        // Gathering the recent output can hang on a lock the crashed thread holds. The error
        // itself is in the file by then.
        const HANDLE waits[]{g_crash.saved, thread};
        if (WaitForMultipleObjects(2, waits, FALSE, 10000) != WAIT_TIMEOUT)
            WaitForSingleObject(thread, INFINITE);
        else if (!g_quiet)
            show_popup(nullptr, g_crash.message, L"The program stopped responding after a crash.", g_crash.file, true);
    }
    TerminateProcess(GetCurrentProcess(), CrashExitCode);
    Sleep(INFINITE);
}

LONG WINAPI on_unhandled_exception(EXCEPTION_POINTERS* info) {
    const auto& record = *info->ExceptionRecord;
    // The file the crash happened in tells a graphics driver's crash from the viewer's own.
    char module_path[MAX_PATH]{};
    HMODULE module = nullptr;
    if (GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                           static_cast<LPCSTR>(record.ExceptionAddress), &module))
        GetModuleFileNameA(module, module_path, static_cast<DWORD>(std::size(module_path)) - 1);
    const char* slash = std::strrchr(module_path, '\\');
    const char* name = slash ? slash + 1 : "an unknown module";
    char message[512];
    if (record.ExceptionCode == EXCEPTION_ACCESS_VIOLATION && record.NumberParameters >= 2) {
        const auto kind = record.ExceptionInformation[0];
        std::snprintf(message, sizeof(message), "Access violation %s address 0x%llx in %s",
                      kind == 1 ? "writing" : kind == 8 ? "executing" : "reading",
                      static_cast<unsigned long long>(record.ExceptionInformation[1]), name);
    } else {
        std::snprintf(message, sizeof(message), "%s (code 0x%08lX) in %s", crash_name(record.ExceptionCode),
                      record.ExceptionCode, name);
    }
    crash(*info->ContextRecord, message);
}

// abort(), which is also where an exception that nothing caught on a worker thread ends up.
void on_abort(int) {
    CONTEXT context{};
    RtlCaptureContext(&context);
    std::string message = "The program aborted";
    if (const auto error = std::current_exception()) message = "Unhandled error: " + describe_exception(error);
    crash(context, message.c_str());
}

void on_invalid_parameter(const wchar_t*, const wchar_t*, const wchar_t*, unsigned int, uintptr_t) {
    CONTEXT context{};
    RtlCaptureContext(&context);
    crash(context, "Invalid parameter passed to a C runtime function");
}

void on_pure_call() {
    CONTEXT context{};
    RtlCaptureContext(&context);
    crash(context, "Pure virtual function call");
}

} // namespace

void install_crash_handlers(const std::filesystem::path& folder, bool quiet,
                            std::vector<std::wstring> (*recent_log)()) {
    wcsncpy_s(g_folder, folder.c_str(), _TRUNCATE);
    g_quiet = quiet;
    g_recent_log = recent_log;
    // Leaves the handler room to run after the main thread overflows its stack.
    ULONG reserve = 64 * 1024;
    SetThreadStackGuarantee(&reserve);
    SetUnhandledExceptionFilter(on_unhandled_exception);
    std::signal(SIGABRT, on_abort);
    _set_invalid_parameter_handler(on_invalid_parameter);
    _set_purecall_handler(on_pure_call);
}

void set_activity(std::wstring_view activity) {
    wcsncpy_s(g_activity, activity.data(), std::min(activity.size(), std::size(g_activity) - 1));
}

void set_demo_time(float seconds) { g_demo_time = seconds; }

std::string describe_exception(const std::exception_ptr& error) {
    try {
        if (error) std::rethrow_exception(error);
    } catch (const std::exception& exception) {
        return exception.what();
    } catch (...) {
    }
    return "Unknown error";
}

std::filesystem::path write_error_report(const std::string& message) {
    wchar_t path[1200]{};
    const HANDLE file = open_report(path);
    if (file == INVALID_HANDLE_VALUE) return {};
    write_error(file, message.c_str(), widen(message).c_str());
    write_recent_log(file);
    CloseHandle(file);
    return path;
}

void show_error_popup(HWND owner, const std::string& message, const std::filesystem::path& file, bool closing) {
    if (!g_quiet) show_popup(owner, message.c_str(), widen(message).c_str(), file.c_str(), closing);
}

} // namespace gmod::app
