#pragma once

#include <windows.h>

#include <array>
#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

// The server's own interface, drawn as its client Lua draws it: the same fonts, sizes, colours
// and layout rules (guicore/cl_fonts.lua, guicore/cl_hud.lua, chatsystem/cl_chatbox.lua and
// cl_chat_richtext.lua, itemsystem/cl_inventories.lua).
namespace gmod::ui::perp {

struct Color {
    unsigned char r = 255, g = 255, b = 255, a = 255;
};

enum class Face { Tahoma, Roboto, RobotoMedium, RobotoBold };

// surface.CreateFont: the height is the font's whole line, in pixels.
struct Font {
    Face face = Face::Tahoma;
    int height = 13;
    int weight = 400;
    bool italic = false;
};

// The frame overlay's own pixels while its painter runs: premultiplied BGRA, top row first.
// A pixel GDI wrote has no alpha and counts as solid, unless it is still the key colour.
struct Surface {
    std::uint32_t* pixels = nullptr;
    int width = 0, height = 0;
};
void set_surface(const Surface& surface);

// Makes one of the server's font files (resource/fonts) available to this process, under
// its file name: the name the Lua asks for it by.
bool has_font(const std::wstring& file_name);
void add_font(const std::wstring& file_name, const std::vector<std::uint8_t>& bytes);

// Draws with the game's own primitives. On the frame overlay text is antialiased and colours
// may be see-through; on any other device context everything is drawn solid with GDI.
// A square picture: premultiplied alpha, red, green, blue from the high byte down.
struct Icon {
    int size = 0;
    std::vector<std::uint32_t> pixels;
};

class Canvas {
public:
    Canvas(HDC dc, int width, int height);

    int width() const { return width_; }
    int height() const { return height_; }
    // ScreenScale: sizes in the Lua are written for a screen 640 wide.
    float scale(float size) const { return size * static_cast<float>(width_) / 640.0f; }
    int scaled(float size) const;  // rounded

    int font_height(const Font& font) const;
    int text_width(const Font& font, std::wstring_view text) const;

    void fill(int x, int y, int w, int h, Color color, float opacity = 1.0f);
    // draw.RoundedBox
    void rounded(int radius, int x, int y, int w, int h, Color color, float opacity = 1.0f);
    // draw.SimpleTextOutlined, the text's top left corner at x, y. No outline when its width is 0.
    void text(const Font& font, std::wstring_view text, int x, int y, Color color,
              float outline, Color outline_color, float opacity = 1.0f);
    // A square picture, stretched over w by h.
    void image(const Icon& icon, int x, int y, int w, int h);
    // Part of a ring about a point: between two radii and two angles, in degrees clockwise
    // from the right (the screen's y grows downwards).
    void ring(float cx, float cy, float inner, float outer, float from, float to, Color color);
    void line(float x0, float y0, float x1, float y1, Color color);
    // Limits what follows to the inside (or the outside) of these triangles; null for no limit.
    void clip(const std::vector<std::array<POINT, 3>>* triangles, bool inside);

private:
    bool allowed(int x, int y) const;
    void put(int x, int y, std::uint32_t premultiplied);

    HDC dc_ = nullptr;
    int width_ = 0, height_ = 0;
    Surface surface_;
    const std::vector<std::array<POINT, 3>>* clip_ = nullptr;
    bool clip_inside_ = true;
    int saved_clip_dc_ = 0;
};

// One line of the chat box.
struct ChatMessage {
    std::wstring name;    // who said it; empty for none
    Color name_color{230, 230, 230};
    std::wstring prefix;  // the channel's tag; empty for none
    Color category;       // the channel's colour
    std::wstring body;
    Color text;
    bool system = false;  // notices are kept brighter
    float age = 0.0f;     // seconds since it arrived
};

// The closed chat box: the newest messages, bottom left, each fading out after a while.
// The messages are given oldest first.
void paint_chat(Canvas& canvas, const std::vector<ChatMessage>& messages);

// A notification (ply:Notify): 0 information, 1 warning, 2 error, 3 success.
struct Notice {
    std::wstring text;
    int type = 0;
    float age = 0.0f;  // seconds since it arrived
};

// The notifications still showing, bottom right, the newest lowest. Given oldest first.
void paint_notices(Canvas& canvas, const std::vector<Notice>& notices);

// One stack of an inventory.
struct InventorySlot {
    std::wstring name;
    int amount = 0;
    Color color{120, 120, 125};  // of the initials shown in place of the item's model
    const Icon* icon = nullptr;  // the item's model as the game's inventory shows it; null for none
};

struct InventoryView {
    std::wstring title;
    int columns = 6;
    int rows = 3;  // at least; more are added to hold every stack
    std::vector<InventorySlot> slots;  // in the order to show them
    std::wstring footer;  // weight, cash...
};

void paint_inventory(Canvas& canvas, const InventoryView& view);

// The inventory wheel (the Q key): one sector for each kind of item carried, in the item's
// colour, and the item picked in the middle.
struct WheelView {
    std::vector<InventorySlot> items;  // around the ring, clockwise from the right
    int middle = -1;                   // the item picked; -1 for none
    bool equipped = false;             // of the item picked
    int total = 0;                     // items carried
};

void paint_wheel(Canvas& canvas, const WheelView& view);

struct StoragePane {
    std::wstring heading;  // "Inventory", "Trunk"
    std::wstring note;     // right of the heading, where the game shows the weight
    std::vector<InventorySlot> slots;
};

// The bar of a timed action in the middle of the screen ("Equipping", "Accessing inventory").
struct ProgressView {
    std::wstring title;
    float fraction = 0.0f;  // done, 0..1
    bool cancellable = false;
    const Icon* icon = nullptr;  // the item being taken out, shown before the title; null for none
};

void paint_progress(Canvas& canvas, const ProgressView& view);

// The server's storage window (a car's trunk, a chest): what the player carries on the left,
// what the storage holds on the right, seven slots to a row.
struct StorageView {
    std::wstring title;
    std::wstring subtitle;  // the car's name, when known
    StoragePane own;
    StoragePane storage;
    std::wstring hint;
};

void paint_storage(Canvas& canvas, const StorageView& view);

struct RadioTalker {
    std::wstring text;  // "SGT | Zovetta Aren"
    Color team;
};

struct RadioChannel {
    std::wstring name;
    bool primary = true;  // the job's own channel, left of centre; any other sits right of it
    bool muted = false;
    std::vector<RadioTalker> talking;
    float across = -1.0f;  // the column's place across the screen; below 0, set by `primary`
};

// The government radio as the server draws it: each channel's name with whoever is
// transmitting on it listed underneath, at the top of the screen.
void paint_radio(Canvas& canvas, const std::vector<RadioChannel>& channels);

}  // namespace gmod::ui::perp
