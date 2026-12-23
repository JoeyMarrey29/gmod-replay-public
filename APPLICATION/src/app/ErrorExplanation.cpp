#include "app/ErrorExplanation.h"

#include <cstddef>
#include <cwchar>

namespace gmod::app {
namespace {

struct Rule {
    const char* texts[8];  // any of these in the message, in any letter case
    ErrorExplanation explanation;
};

constexpr wchar_t DriverFixes[] =
    L"- Restart your PC, then open the demo again.\n"
    L"- Update your graphics driver from the NVIDIA, AMD or Intel website.\n"
    L"- Turn off any graphics card overclock.\n"
    L"- Lower Anti-aliasing and turn off Water reflections (press Escape in a replay, then Settings > Graphics).";

constexpr wchar_t VideoMemoryFixes[] =
    L"- Close other games and programs that use the graphics card, including Garry's Mod.\n"
    L"- Lower Anti-aliasing and turn off Water reflections (press Escape in a replay, then Settings > Graphics).\n"
    L"- On the main menu, open Cache Settings and turn off Session Cache, which keeps earlier maps in memory.\n"
    L"- Restart GMod Replay.";

constexpr wchar_t GameFileFixes[] =
    L"- In Steam, right-click Garry's Mod > Properties > Installed Files > Verify integrity of game files.\n"
    L"- Join the PERP server once so it downloads its content again.\n"
    L"- Restart GMod Replay and open the demo again.";

// The first match is used, so the more specific errors come first.
constexpr Rule Rules[] = {
    // Finding the demo and the game.
    {{"was not found in Garry's Mod"},
     {L"The map this demo was recorded on could not be found on your PC. GMod Replay uses the map "
      L"from your own Garry's Mod install, so it can't show the demo without it.",
      L"- Make sure Garry's Mod is installed on this PC.\n"
      L"- Join the server the demo was recorded on once, so Garry's Mod downloads the map.\n"
      L"- Check in Steam that the server's Workshop content has finished downloading.\n"
      L"- Restart GMod Replay and open the demo again."}},
    {{"Demo file not found"},
     {L"The demo file is no longer where it was. It was probably moved, renamed or deleted.",
      L"- Check that the demo file still exists.\n"
      L"- If it is on a USB or network drive, make sure the drive is connected.\n"
      L"- Pick the demo again from the main menu."}},
    {{"Recording changed", "recording changed while"},
     {L"The demo file changed while it was being opened. Garry's Mod is probably still recording it, "
      L"or it is still being copied or downloaded.",
      L"- In Garry's Mod, stop the recording (type stop in the console).\n"
      L"- Wait for any copy or download of the demo to finish.\n"
      L"- Open the demo again."}},

    // Reading the demo.
    {{"gmoddem.exe was not found", "Could not start gmoddem.exe"},
     {L"The part of GMod Replay that reads demo files (gmoddem.exe) is missing or was blocked from "
      L"starting. Antivirus software often causes this.",
      L"- Check whether your antivirus blocked or quarantined gmoddem.exe, and allow it.\n"
      L"- Install GMod Replay again over the top. Your settings are kept."}},
    {{"gmoddem failed", "no signon or packet records", "Demo contains an invalid", "Demo JSON is malformed",
      "Demo model table", "parser output could not be opened", "clothing event is missing"},
     {L"The demo file could not be read. It may be damaged or cut short (for example because the game "
      L"crashed while recording), or it may contain something GMod Replay doesn't understand yet.",
      L"- Try a different demo. If others work, the problem is with this one file.\n"
      L"- If you copied or downloaded the demo, copy or download it again.\n"
      L"- Make sure your disk isn't full.\n"
      L"- Check for a GMod Replay update (Updates on the main menu).\n"
      L"- Send Joey the demo file as well as the log."}},
    {{"parsed demo cache", "demo cache key", "demo cache directory", "LOCALAPPDATA is unavailable"},
     {L"The saved copy of a demo that GMod Replay keeps to open it faster could not be used.",
      L"- On the main menu, open Cache Settings and choose Clear Disk Demo Cache. Your demos are not deleted.\n"
      L"- Open the demo again."}},
    {{"more players than", "more vehicles than", "Too many demo", "Too many animated map props"},
     {L"This demo has more players, vehicles or objects in it than GMod Replay can show at once.",
      L"- Nothing on your PC is wrong. This limit has to be raised in GMod Replay itself.\n"
      L"- Check for a GMod Replay update (Updates on the main menu).\n"
      L"- Send Joey the demo file as well as the log."}},

    // Memory and disk.
    {{"bad allocation", "bad_alloc", "not enough memory"},
     {L"Your PC ran out of memory (RAM) while GMod Replay was working. Large maps and long demos need a lot.",
      L"- Close other programs, especially Garry's Mod and web browsers.\n"
      L"- On the main menu, open Cache Settings and turn off Session Cache, which keeps earlier maps in memory.\n"
      L"- Restart GMod Replay and open the demo again."}},
    {{"not enough space", "no space left", "disk is full"},
     {L"Your disk is full, so GMod Replay could not save a file it needs.",
      L"- Free up a few GB on your Windows drive.\n"
      L"- On the main menu, open Cache Settings and choose Clear Disk Demo Cache. Your demos are not deleted."}},
    {{"Access is denied", "permission denied", "being used by another process"},
     {L"Windows did not let GMod Replay open a file it needs. Another program may be using the file, or "
      L"you may not have permission to open it.",
      L"- Close Garry's Mod and any other program that may be using the file.\n"
      L"- Check that your antivirus isn't blocking GMod Replay.\n"
      L"- Move the demo to a normal folder such as Documents and open it from there."}},

    // The graphics card.
    {{"No hardware DirectX 12 adapter", "CreateDXGIFactory2 failed", "D3D12CreateDevice failed"},
     {L"GMod Replay could not find a graphics card that supports DirectX 12, which it needs to draw anything.",
      L"- Update your graphics driver from the NVIDIA, AMD or Intel website, then restart your PC.\n"
      L"- If you are connected through Remote Desktop, try on the PC itself.\n"
      L"- Check that the graphics card supports DirectX 12. Very old ones don't."}},
    {{"0x8007000E", "0x887A002C"},
     {L"Your graphics card ran out of memory while GMod Replay was loading or drawing the map.",
      VideoMemoryFixes}},
    {{"0x887A0006"},
     {L"Your graphics card stopped responding, so Windows restarted its driver. GMod Replay lost "
      L"everything it had loaded onto the card.",
      DriverFixes}},
    {{"0x887A0007", "0x887A0020", "0x887A0005", "device was lost"},
     {L"GMod Replay lost its connection to your graphics card. This usually means that the graphics "
      L"driver crashed, restarted or was being updated, or that the card ran out of memory.",
      DriverFixes}},
    {{" in nvwgf2", " in nvd3d", " in amdxc", " in amdxx", " in atidx", " in igd", " in igc", " in d3d12"},
     {L"GMod Replay crashed inside your graphics driver or DirectX. The driver may have a fault, or "
      L"GMod Replay may have asked it for something it can't do.",
      DriverFixes}},
    {{"failed: 0x", "shader compilation"},
     {L"Your graphics card or its driver refused something GMod Replay asked it to do, so the picture "
      L"could not be drawn.",
      DriverFixes}},

    // Game files.
    {{"BSP ", "sky_camera", "Static-prop", "world material", "VBSP"},
     {L"The map could not be loaded. The map file on your PC may be damaged or only partly downloaded, or "
      L"it may be a newer version than GMod Replay understands.",
      GameFileFixes}},
    {{"MDL ", "VVD ", "VTX ", "VTF ", "Model str", "Model relative"},
     {L"A model or texture from Garry's Mod or the server's content could not be read. The file may be "
      L"damaged or only partly downloaded.",
      GameFileFixes}},
    {{"Zip ", "LZMA", "VPK", "GMA file"},
     {L"One of the files that hold Garry's Mod's or the server's content could not be read. It may be "
      L"damaged or only partly downloaded.",
      GameFileFixes}},
    {{"weapon attachment", "vehicle plate", "registration", "badge", "plate skin"},
     {L"Some of the server's data, such as its licence plates, badges or weapon attachments, is not in "
      L"the form GMod Replay expects. The server has probably been updated.",
      L"- Check for a GMod Replay update (Updates on the main menu).\n"
      L"- Try a demo from another day.\n"
      L"- Send Joey the demo file as well as the log."}},
    {{"Could not open", "Could not read", "Read past the end"},
     {L"A file GMod Replay needs could not be opened or was shorter than expected. It may be missing, "
      L"damaged, in use by another program or still downloading. The technical details name the file.",
      GameFileFixes}},

    // Crashes.
    {{"Stack overflow"},
     {L"GMod Replay got stuck repeating the same step until it ran out of working space. This is a bug in "
      L"GMod Replay, not a problem with your PC.",
      L"- Start GMod Replay again. If the same demo does it again, try a different one.\n"
      L"- Check for a GMod Replay update (Updates on the main menu).\n"
      L"- Tell Joey what you clicked or were watching just before it happened."}},
    {{"memory page could not be read"},
     {L"Windows could not finish reading a file from your disk while GMod Replay was using it. The drive "
      L"may have been unplugged, or it may be failing.",
      L"- If the demo or Garry's Mod is on a USB or network drive, check that it is connected.\n"
      L"- Copy the demo to your main drive and open it from there.\n"
      L"- If this happens with other programs too, check the drive for errors."}},
    {{"Access violation", "Illegal instruction", "Division by zero", "Pure virtual", "Invalid parameter",
      "program aborted", "stopped responding", "Crash (code"},
     {L"GMod Replay tried to use something that wasn't there, such as a player, model or sound that had "
      L"not loaded, and Windows stopped it. This is almost certainly a bug in GMod Replay, not a "
      L"problem with your PC.",
      L"- Start GMod Replay again and open the same demo. If it works, it was a one-off.\n"
      L"- If it crashes at the same moment each time, skip past that part of the demo.\n"
      L"- Check for a GMod Replay update (Updates on the main menu).\n"
      L"- Tell Joey what you clicked or were watching just before it happened."}},
};

constexpr wchar_t LoadingFixes[] =
    L"- Open the demo again. If it fails again, try a different demo.\n"
    L"- Restart GMod Replay.\n"
    L"- Check for a GMod Replay update (Updates on the main menu).\n"
    L"- Send Joey the demo file as well as the log.";

constexpr ErrorExplanation WhileLoading{
    L"Something unexpected went wrong while the demo and its map were loading, so they could not be opened. "
    L"This is probably a bug in GMod Replay, not a problem with your PC.",
    LoadingFixes};
constexpr ErrorExplanation WhilePlaying{
    L"Something unexpected went wrong while the demo was playing, so playback had to stop. This is "
    L"probably a bug in GMod Replay, not a problem with your PC.",
    L"- Open the demo again. If it stops at the same moment, skip past that part.\n"
    L"- Restart GMod Replay.\n"
    L"- Check for a GMod Replay update (Updates on the main menu).\n"
    L"- Tell Joey what you clicked or were watching just before it happened."};
constexpr ErrorExplanation Otherwise{
    L"Something unexpected went wrong in GMod Replay. This is probably a bug in GMod Replay, not a "
    L"problem with your PC.",
    L"- Start GMod Replay again.\n"
    L"- Check for a GMod Replay update (Updates on the main menu).\n"
    L"- Tell Joey what you clicked just before it happened."};

constexpr char lower(char letter) {
    return letter >= 'A' && letter <= 'Z' ? static_cast<char>(letter - 'A' + 'a') : letter;
}

bool contains(const char* text, const char* part) {
    for (; *text; ++text) {
        std::size_t index = 0;
        while (part[index] && lower(text[index]) == lower(part[index])) ++index;
        if (!part[index]) return true;
    }
    return false;
}

} // namespace

ErrorExplanation explain_error(const char* message, const wchar_t* activity) {
    for (const auto& rule : Rules)
        for (const char* text : rule.texts)
            if (text && contains(message, text)) return rule.explanation;
    if (std::wcsncmp(activity, L"Loading", 7) == 0) return WhileLoading;
    if (std::wcsncmp(activity, L"Playing", 7) == 0) return WhilePlaying;
    return Otherwise;
}

} // namespace gmod::app
