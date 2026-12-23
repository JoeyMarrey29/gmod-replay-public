#include "app/ErrorExplanation.h"

#include <cstdio>
#include <cwchar>

// Each technical error must reach the explanation written for it, not a broader one.
int main() {
    struct Case {
        const char* message;
        const wchar_t* activity;
        const wchar_t* expected;  // part of the explanation
    };
    constexpr Case cases[]{
        {"Map rp_test was not found in Garry's Mod. Is the PERP Workshop content downloaded?", L"", L"map this demo was recorded on"},
        {"Demo file not found: C:\\a.dem", L"", L"moved, renamed or deleted"},
        {"Recording changed while loading: C:\\a.dem", L"", L"still recording"},
        {"The recording changed while it was being parsed: C:\\a.dem", L"", L"still recording"},
        {"gmoddem.exe was not found. Place it in C:\\tools.", L"", L"Antivirus"},
        {"gmoddem failed (exit code 1). Something", L"", L"demo file could not be read"},
        {"Parsed demo cache checksum mismatch.", L"", L"saved copy"},
        {"The demo has more players than the bone palette supports.", L"", L"than GMod Replay can show"},
        {"bad allocation", L"Loading a", L"(RAM)"},
        {"exists: Access is denied.: \"C:\\a\"", L"", L"did not let"},
        {"No hardware DirectX 12 adapter found.", L"", L"supports DirectX 12"},
        {"ID3D12Device::CreateCommittedResource failed: 0x8007000E", L"", L"card ran out of memory"},
        {"The GPU device was lost (driver reset or out of video memory). Reason: 0x887A0006", L"", L"stopped responding"},
        {"The GPU device was lost (driver reset or out of video memory). Reason: 0x887A0005", L"", L"lost its connection"},
        {"Map static buffer upload failed: 0x80070057", L"", L"refused something"},
        {"BSP magic is not VBSP.", L"", L"map could not be loaded"},
        {"VVD is truncated.", L"", L"model or texture"},
        {"Could not open C:\\x.wav", L"", L"details name the file"},
        {"Access violation reading address 0x0 in nvwgf2umx.dll", L"", L"inside your graphics driver"},
        {"Access violation reading address 0x0 in GModReplay.exe", L"", L"wasn't there"},
        {"Stack overflow (code 0xC00000FD) in GModReplay.exe", L"", L"stuck repeating"},
        {"invalid vector subscript", L"Loading a.dem", L"were loading"},
        {"invalid vector subscript", L"Playing a.dem", L"was playing"},
        {"invalid vector subscript", L"In the main menu", L"Something unexpected went wrong in"},
    };
    int failures = 0;
    for (const auto& test : cases) {
        const auto explanation = gmod::app::explain_error(test.message, test.activity);
        if (std::wcsstr(explanation.happened, test.expected) && explanation.fixes[0] == L'-') continue;
        std::printf("FAIL: %s\n  got: %ls\n", test.message, explanation.happened);
        ++failures;
    }
    if (!failures) std::puts("PASS: every error has its own explanation and fixes");
    return failures ? 1 : 0;
}
