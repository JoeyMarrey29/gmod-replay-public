#include "ui/PerpUi.h"

#include <algorithm>
#include <cmath>
#include <cwctype>
#include <map>
#include <mutex>
#include <set>
#include <tuple>
#include <unordered_map>

namespace gmod::ui::perp {
namespace {

constexpr std::uint32_t KeyPixel = 0x020103u;  // RGB(2, 1, 3), the overlay's unused background

Surface g_surface;
std::set<std::wstring> g_font_files;  // lower-case file names that were added
std::mutex g_font_files_mutex;       // added while a map loads, asked for while drawing

std::uint32_t premultiplied(Color color, float opacity = 1.0f) {
    const float alpha = std::clamp(color.a / 255.0f * opacity, 0.0f, 1.0f);
    const auto channel = [&](unsigned char value) {
        return static_cast<std::uint32_t>(std::lround(value * alpha));
    };
    return static_cast<std::uint32_t>(std::lround(alpha * 255.0f)) << 24
        | channel(color.r) << 16 | channel(color.g) << 8 | channel(color.b);
}

std::uint32_t scaled_pixel(std::uint32_t pixel, int factor256) {
    const std::uint32_t a = ((pixel >> 24) * factor256) >> 8;
    const std::uint32_t r = (((pixel >> 16) & 255u) * factor256) >> 8;
    const std::uint32_t g = (((pixel >> 8) & 255u) * factor256) >> 8;
    const std::uint32_t b = ((pixel & 255u) * factor256) >> 8;
    return a << 24 | r << 16 | g << 8 | b;
}

// Source over destination, both premultiplied.
void compose(std::uint32_t& destination, std::uint32_t source) {
    const std::uint32_t alpha = source >> 24;
    if (alpha == 0) return;
    std::uint32_t under = destination;
    if ((under >> 24) == 0) under = (under & 0xFFFFFFu) == KeyPixel ? 0u : under | 0xFF000000u;
    const std::uint32_t keep = 255u - alpha;
    const auto channel = [&](int shift) {
        const std::uint32_t value = ((source >> shift) & 255u) + (((under >> shift) & 255u) * keep + 127u) / 255u;
        return std::min(value, 255u) << shift;
    };
    destination = channel(24) | channel(16) | channel(8) | channel(0);
}

const wchar_t* face_name(Face face) {
    std::lock_guard lock(g_font_files_mutex);
    const auto added = [](const wchar_t* file) { return g_font_files.contains(file); };
    switch (face) {
    case Face::Roboto: return added(L"phroboto-regular.ttf") ? L"phroboto-regular.ttf" : L"Segoe UI";
    case Face::RobotoMedium: return added(L"phroboto-medium.ttf") ? L"phroboto-medium.ttf" : L"Segoe UI Semibold";
    case Face::RobotoBold: return added(L"phroboto-bold.ttf") ? L"phroboto-bold.ttf" : L"Segoe UI";
    default: return L"Tahoma";
    }
}

HFONT font_handle(const Font& font, bool smooth) {
    static std::map<std::tuple<int, int, int, bool, bool>, HFONT> fonts;
    const auto key = std::make_tuple(static_cast<int>(font.face), font.height, font.weight, font.italic, smooth);
    const auto found = fonts.find(key);
    if (found != fonts.end()) return found->second;
    // The engine asks for the font by its whole line height, as here.
    const HFONT created = CreateFontW(std::max(font.height, 1), 0, 0, 0, font.weight, font.italic, FALSE, FALSE,
        DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS,
        smooth ? ANTIALIASED_QUALITY : NONANTIALIASED_QUALITY, DEFAULT_PITCH | FF_DONTCARE, face_name(font.face));
    fonts.emplace(key, created);
    return created;
}

// A device context of its own for measuring text and rendering glyph coverage.
struct Scratch {
    HDC dc = CreateCompatibleDC(nullptr);
    HBITMAP bitmap = nullptr;
    std::uint32_t* pixels = nullptr;
    int width = 0, height = 0;

    void reserve(int w, int h) {
        if (w <= width && h <= height) return;
        width = std::max(w, width);
        height = std::max(h, height);
        BITMAPINFO info{};
        info.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
        info.bmiHeader.biWidth = width;
        info.bmiHeader.biHeight = -height;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        info.bmiHeader.biCompression = BI_RGB;
        void* bits = nullptr;
        const HBITMAP next = CreateDIBSection(dc, &info, DIB_RGB_COLORS, &bits, nullptr, 0);
        SelectObject(dc, next);
        if (bitmap) DeleteObject(bitmap);
        bitmap = next;
        pixels = static_cast<std::uint32_t*>(bits);
    }
};

Scratch& scratch() {
    static Scratch instance;
    return instance;
}

SIZE measure(const Font& font, std::wstring_view text) {
    auto& work = scratch();
    SelectObject(work.dc, font_handle(font, true));
    SIZE size{};
    GetTextExtentPoint32W(work.dc, text.data(), static_cast<int>(text.size()), &size);
    return size;
}

// The offsets draw.SimpleTextOutlined draws the outline at: it steps across the outline's
// width and rounds every position up.
std::vector<int> outline_offsets(float width) {
    std::vector<int> offsets;
    if (width <= 0.0f) return offsets;
    const float step = std::max(width * 2.0f / 3.0f, 1.0f);
    for (float at = -width; at <= width + 0.0001f; at += step)
        offsets.push_back(static_cast<int>(std::ceil(at - 0.0001f)));
    return offsets;
}

struct Sprite {
    int width = 0, height = 0;
    int origin = 0;  // the text's top left corner, in from the sprite's
    std::vector<std::uint32_t> pixels;
};

const Sprite& text_sprite(const Font& font, std::wstring_view text, Color color, float outline, Color outline_color) {
    static std::unordered_map<std::wstring, Sprite> sprites;
    std::wstring key(text);
    key.push_back(L'\x1');
    for (const int value : {static_cast<int>(font.face), font.height, font.weight, font.italic ? 1 : 0,
             static_cast<int>(color.r) << 16 | color.g << 8 | color.b, static_cast<int>(color.a),
             static_cast<int>(outline_color.r) << 16 | outline_color.g << 8 | outline_color.b,
             static_cast<int>(outline_color.a), static_cast<int>(std::lround(outline * 4.0f))}) {
        key.push_back(static_cast<wchar_t>(value & 0xFFFF));
        key.push_back(static_cast<wchar_t>((value >> 16) & 0xFFFF));
    }
    const auto found = sprites.find(key);
    if (found != sprites.end()) return found->second;
    if (sprites.size() > 1500) sprites.clear();

    const SIZE size = measure(font, text);
    const int slack = font.italic ? font.height / 2 : 2;  // slanted and overhanging glyphs
    const int text_width = size.cx + slack;
    const int text_height = size.cy;
    auto& work = scratch();
    work.reserve(text_width, text_height);
    for (int row = 0; row < text_height; ++row)
        std::fill_n(work.pixels + static_cast<std::size_t>(row) * work.width, text_width, 0u);
    SelectObject(work.dc, font_handle(font, true));
    SetBkMode(work.dc, TRANSPARENT);
    SetTextColor(work.dc, RGB(255, 255, 255));
    TextOutW(work.dc, 0, 0, text.data(), static_cast<int>(text.size()));
    GdiFlush();

    const auto offsets = outline_offsets(outline);
    Sprite sprite;
    sprite.origin = offsets.empty() ? 0 : static_cast<int>(std::ceil(outline)) + 1;
    sprite.width = text_width + sprite.origin * 2;
    sprite.height = text_height + sprite.origin * 2;
    std::vector<float> layers(static_cast<std::size_t>(sprite.width) * sprite.height * 4, 0.0f);
    const auto stamp = [&](int dx, int dy, Color ink) {
        const float ink_alpha = ink.a / 255.0f;
        for (int row = 0; row < text_height; ++row) {
            const std::uint32_t* from = work.pixels + static_cast<std::size_t>(row) * work.width;
            float* to = layers.data()
                + (static_cast<std::size_t>(row + sprite.origin + dy) * sprite.width + sprite.origin + dx) * 4;
            for (int column = 0; column < text_width; ++column, to += 4) {
                const std::uint32_t coverage = (from[column] >> 8) & 255u;
                if (coverage == 0) continue;
                const float alpha = coverage / 255.0f * ink_alpha;
                to[0] = to[0] * (1.0f - alpha) + ink.r * alpha;
                to[1] = to[1] * (1.0f - alpha) + ink.g * alpha;
                to[2] = to[2] * (1.0f - alpha) + ink.b * alpha;
                to[3] = to[3] * (1.0f - alpha) + alpha;
            }
        }
    };
    for (const int dx : offsets)
        for (const int dy : offsets) stamp(dx, dy, outline_color);
    stamp(0, 0, color);
    sprite.pixels.resize(static_cast<std::size_t>(sprite.width) * sprite.height);
    for (std::size_t index = 0; index < sprite.pixels.size(); ++index) {
        const float* from = layers.data() + index * 4;
        const auto byte = [](float value) {
            return static_cast<std::uint32_t>(std::clamp(std::lround(value), 0l, 255l));
        };
        sprite.pixels[index] = byte(from[3] * 255.0f) << 24 | byte(from[0]) << 16 | byte(from[1]) << 8 | byte(from[2]);
    }
    return sprites.emplace(std::move(key), std::move(sprite)).first->second;
}

// The engine's ease curves are cubic Béziers through (0, 0) and (1, 1).
float bezier(float x1, float y1, float x2, float y2, float x) {
    x = std::clamp(x, 0.0f, 1.0f);
    const auto at = [](float a, float b, float t) {
        const float u = 1.0f - t;
        return 3.0f * u * u * t * a + 3.0f * u * t * t * b + t * t * t;
    };
    float low = 0.0f, high = 1.0f;
    for (int step = 0; step < 24; ++step) {
        const float middle = 0.5f * (low + high);
        (at(x1, x2, middle) < x ? low : high) = middle;
    }
    return at(y1, y2, 0.5f * (low + high));
}

// PerpChat.ReadableColor: dark colours are lifted towards white.
Color readable(Color color, float least = 120.0f) {
    const float luminance = 0.299f * color.r + 0.587f * color.g + 0.114f * color.b;
    if (luminance >= least) return color;
    const float t = (least - luminance) / (255.0f - luminance);
    const auto lift = [&](unsigned char value) {
        return static_cast<unsigned char>(std::lround(value + (255.0f - value) * t));
    };
    return {lift(color.r), lift(color.g), lift(color.b), color.a};
}

}  // namespace

void set_surface(const Surface& surface) { g_surface = surface; }

bool has_font(const std::wstring& file_name) {
    std::lock_guard lock(g_font_files_mutex);
    return g_font_files.contains(file_name);
}

void add_font(const std::wstring& file_name, const std::vector<std::uint8_t>& bytes) {
    if (bytes.empty()) return;
    std::lock_guard lock(g_font_files_mutex);
    if (g_font_files.contains(file_name)) return;
    DWORD fonts = 0;
    // Kept for the life of the process, as the fonts are.
    if (AddFontMemResourceEx(const_cast<std::uint8_t*>(bytes.data()), static_cast<DWORD>(bytes.size()), nullptr, &fonts)
        && fonts > 0)
        g_font_files.insert(file_name);
}

Canvas::Canvas(HDC dc, int width, int height) : dc_(dc), width_(width), height_(height) {
    if (g_surface.pixels && g_surface.width == width && g_surface.height == height) {
        GdiFlush();  // what GDI has drawn so far is underneath
        surface_ = g_surface;
    }
}

int Canvas::scaled(float size) const { return static_cast<int>(std::lround(scale(size))); }

int Canvas::font_height(const Font& font) const { return measure(font, L"Ag").cy; }

int Canvas::text_width(const Font& font, std::wstring_view text) const { return measure(font, text).cx; }

void Canvas::clip(const std::vector<std::array<POINT, 3>>* triangles, bool inside) {
    clip_ = triangles;
    clip_inside_ = inside;
    if (surface_.pixels) return;

    if (saved_clip_dc_) {
        RestoreDC(dc_, saved_clip_dc_);
        saved_clip_dc_ = 0;
    }
    if (!triangles) return;

    saved_clip_dc_ = SaveDC(dc_);
    if (!saved_clip_dc_) return;
    const HRGN lens = CreateRectRgn(0, 0, 0, 0);
    for (const auto& triangle : *triangles) {
        const HRGN part = CreatePolygonRgn(triangle.data(), 3, WINDING);
        CombineRgn(lens, lens, part, RGN_OR);
        DeleteObject(part);
    }
    ExtSelectClipRgn(dc_, lens, inside ? RGN_AND : RGN_DIFF);
    DeleteObject(lens);
}

bool Canvas::allowed(int x, int y) const {
    if (!clip_) return true;
    bool within = false;
    for (const auto& triangle : *clip_) {
        const auto edge = [&](int a, int b) {
            return static_cast<long long>(triangle[b].x - triangle[a].x) * (y - triangle[a].y)
                - static_cast<long long>(triangle[b].y - triangle[a].y) * (x - triangle[a].x);
        };
        const long long first = edge(0, 1), second = edge(1, 2), third = edge(2, 0);
        if ((first >= 0 && second >= 0 && third >= 0) || (first <= 0 && second <= 0 && third <= 0)) {
            within = true;
            break;
        }
    }
    return within == clip_inside_;
}

void Canvas::put(int x, int y, std::uint32_t pixel) {
    if (x < 0 || y < 0 || x >= surface_.width || y >= surface_.height || !allowed(x, y)) return;
    compose(surface_.pixels[static_cast<std::size_t>(y) * surface_.width + x], pixel);
}

void Canvas::fill(int x, int y, int w, int h, Color color, float opacity) {
    if (w <= 0 || h <= 0) return;
    if (!surface_.pixels) {
        if (color.a * opacity < 128.0f) return;
        const RECT rect{x, y, x + w, y + h};
        const HBRUSH brush = CreateSolidBrush(RGB(color.r, color.g, color.b));
        FillRect(dc_, &rect, brush);
        DeleteObject(brush);
        return;
    }
    const std::uint32_t pixel = premultiplied(color, opacity);
    for (int row = std::max(y, 0); row < std::min(y + h, surface_.height); ++row)
        for (int column = std::max(x, 0); column < std::min(x + w, surface_.width); ++column) put(column, row, pixel);
}

void Canvas::ring(float cx, float cy, float inner, float outer, float from, float to, Color color) {
    if (!surface_.pixels || outer <= 0.0f || to <= from) return;
    const std::uint32_t pixel = premultiplied(color);
    const bool whole = to - from >= 359.99f;
    for (int row = static_cast<int>(cy - outer) - 1; row <= static_cast<int>(cy + outer) + 1; ++row) {
        for (int column = static_cast<int>(cx - outer) - 1; column <= static_cast<int>(cx + outer) + 1; ++column) {
            const float dx = static_cast<float>(column) + 0.5f - cx, dy = static_cast<float>(row) + 0.5f - cy;
            const float distance = std::sqrt(dx * dx + dy * dy);
            if (distance < inner || distance > outer) continue;
            if (!whole) {
                float angle = std::atan2(dy, dx) * 57.29578f;
                if (angle < 0.0f) angle += 360.0f;
                if (angle < from) angle += 360.0f;
                if (angle >= to) continue;
            }
            put(column, row, pixel);
        }
    }
}

void Canvas::line(float x0, float y0, float x1, float y1, Color color) {
    if (!surface_.pixels) return;
    const std::uint32_t pixel = premultiplied(color);
    const int steps = std::max(1, static_cast<int>(std::max(std::fabs(x1 - x0), std::fabs(y1 - y0))));
    for (int step = 0; step <= steps; ++step) {
        const float along = static_cast<float>(step) / static_cast<float>(steps);
        put(static_cast<int>(x0 + (x1 - x0) * along), static_cast<int>(y0 + (y1 - y0) * along), pixel);
    }
}

void Canvas::image(const Icon& icon, int x, int y, int w, int h) {
    if (!surface_.pixels || icon.size <= 0 || w <= 0 || h <= 0
        || icon.pixels.size() < static_cast<std::size_t>(icon.size) * icon.size) return;
    // Each pixel is the average of the part of the picture it covers.
    for (int row = 0; row < h; ++row) {
        const int top = row * icon.size / h;
        const int bottom = std::max((row + 1) * icon.size / h, top + 1);
        for (int column = 0; column < w; ++column) {
            const int left = column * icon.size / w;
            const int right = std::max((column + 1) * icon.size / w, left + 1);
            std::uint32_t sum[4]{};
            for (int v = top; v < bottom; ++v)
                for (int u = left; u < right; ++u) {
                    const std::uint32_t pixel = icon.pixels[static_cast<std::size_t>(v) * icon.size + u];
                    sum[0] += pixel >> 24;
                    sum[1] += (pixel >> 16) & 255u;
                    sum[2] += (pixel >> 8) & 255u;
                    sum[3] += pixel & 255u;
                }
            const std::uint32_t count = static_cast<std::uint32_t>((bottom - top) * (right - left));
            if (sum[0] == 0) continue;
            put(x + column, y + row, (sum[0] / count) << 24 | (sum[1] / count) << 16
                | (sum[2] / count) << 8 | (sum[3] / count));
        }
    }
}

void Canvas::rounded(int radius, int x, int y, int w, int h, Color color, float opacity) {
    radius = std::clamp(radius, 0, std::min(w, h) / 2);
    if (!surface_.pixels || radius == 0) {
        fill(x, y, w, h, color, opacity);
        return;
    }
    const std::uint32_t pixel = premultiplied(color, opacity);
    for (int row = std::max(y, 0); row < std::min(y + h, surface_.height); ++row) {
        for (int column = std::max(x, 0); column < std::min(x + w, surface_.width); ++column) {
            // Distance from the nearest corner's centre, for the pixels in a corner's square.
            const float cx = column < x + radius ? x + radius - 0.5f : column >= x + w - radius ? x + w - radius - 0.5f : -1.0f;
            const float cy = row < y + radius ? y + radius - 0.5f : row >= y + h - radius ? y + h - radius - 0.5f : -1.0f;
            float coverage = 1.0f;
            if (cx >= 0.0f && cy >= 0.0f)
                coverage = std::clamp(radius + 0.5f - std::hypot(column - cx, row - cy), 0.0f, 1.0f);
            if (coverage <= 0.0f) continue;
            put(column, row, coverage >= 1.0f ? pixel : scaled_pixel(pixel, static_cast<int>(coverage * 256.0f)));
        }
    }
}

void Canvas::text(const Font& font, std::wstring_view text, int x, int y, Color color,
                  float outline, Color outline_color, float opacity) {
    if (text.empty() || opacity <= 0.0f) return;
    if (!surface_.pixels) {
        const HGDIOBJ previous = SelectObject(dc_, font_handle(font, false));
        SetBkMode(dc_, TRANSPARENT);
        SetTextColor(dc_, RGB(outline_color.r, outline_color.g, outline_color.b));
        const auto offsets = outline_offsets(outline);
        for (const int dx : offsets)
            for (const int dy : offsets)
                if (dx || dy) TextOutW(dc_, x + dx, y + dy, text.data(), static_cast<int>(text.size()));
        SetTextColor(dc_, RGB(color.r, color.g, color.b));
        TextOutW(dc_, x, y, text.data(), static_cast<int>(text.size()));
        SelectObject(dc_, previous);
        return;
    }
    const Sprite& sprite = text_sprite(font, text, color, outline, outline_color);
    const int factor = static_cast<int>(std::clamp(opacity, 0.0f, 1.0f) * 256.0f);
    const int left = x - sprite.origin, top = y - sprite.origin;
    for (int row = std::max(0, -top); row < sprite.height && top + row < surface_.height; ++row) {
        const std::uint32_t* from = sprite.pixels.data() + static_cast<std::size_t>(row) * sprite.width;
        for (int column = std::max(0, -left); column < sprite.width && left + column < surface_.width; ++column) {
            if ((from[column] >> 24) == 0) continue;
            put(left + column, top + row, factor >= 256 ? from[column] : scaled_pixel(from[column], factor));
        }
    }
}

void paint_chat(Canvas& canvas, const std::vector<ChatMessage>& messages) {
    constexpr float VisibleTime = 15.0f, FadeTime = 5.0f;
    constexpr Color Outline{0, 0, 0, 240};
    constexpr float OutlineWidth = 1.5f;

    // BOX:UpdateBounds and the fonts of cl_fonts.lua.
    const int font_size = std::max(static_cast<int>(canvas.scale(5.5f)), 20);
    const int tag_size = std::max(static_cast<int>(canvas.scale(4.4f)), 15);
    const Font body_font{Face::Roboto, font_size, 400};
    const Font name_font{Face::RobotoMedium, font_size, 600};
    const Font tag_font{Face::RobotoBold, tag_size, 700};
    const int line_height = canvas.font_height(body_font);
    const int margin = canvas.scaled(4.0f);
    const int box_width = canvas.scaled(300.0f);
    const int box_height = canvas.scaled(125.0f) - margin;
    const int box_top = canvas.height() - box_height - canvas.scaled(30.0f);
    const int padding = canvas.scaled(2.5f);
    const int input_height = static_cast<int>(std::lround(std::max(canvas.scale(11.0f), line_height + 10.0f)));
    const int view_left = margin + padding;
    const int view_top = box_top + padding;
    const int view_bottom = box_top + box_height - padding - input_height - padding;
    const int view_width = box_width - padding * 2;
    const int pad_x = canvas.scaled(2.0f), pad_y = canvas.scaled(0.5f);
    const int content_width = view_width - pad_x * 2 - canvas.scaled(2.5f);
    if (content_width <= 0) return;

    // PerpChat.Layout: the name in a column of its own, then the channel's tag and the words.
    const int name_gap = std::max(canvas.scaled(1.5f), 4);
    const int tag_spacing = std::max(canvas.scaled(2.0f), 6);
    const int tag_padding = std::max(canvas.scaled(1.5f), 4);
    const int tag_inset = std::max(canvas.scaled(0.4f), 1);
    const int tag_radius = canvas.scaled(0.8f);
    const int body_x = std::min(canvas.scaled(50.0f), static_cast<int>(content_width * 0.4f));
    const int body_width = content_width - body_x;

    struct Run {
        int line = 0, x = 0;
        std::wstring text;
        bool tag = false;
        int width = 0;
    };
    int y = view_bottom;
    for (auto message = messages.rbegin(); message != messages.rend(); ++message) {
        const float remaining = std::clamp(VisibleTime + FadeTime - message->age, 0.0f, FadeTime);
        if (remaining <= 0.0f || message->age < 0.0f) continue;
        // fadeAlpha: 1 - OutBezier(how far through the fade).
        const float alpha = 1.0f - bezier(0.0f, 0.0f, 0.58f, 1.0f, 1.0f - std::min(remaining / FadeTime, 1.0f));

        std::vector<Run> runs;
        int line = 0, x = body_x;
        const auto place = [&](const std::wstring& text, int advance) {
            if (!runs.empty() && !runs.back().tag && runs.back().line == line
                && runs.back().x + runs.back().width == x) {
                runs.back().text += text;
                runs.back().width += advance;
            } else {
                runs.push_back({line, x, text, false, advance});
            }
            x += advance;
        };
        if (!message->prefix.empty()) {
            const int width = canvas.text_width(tag_font, message->prefix) + tag_padding * 2;
            runs.push_back({line, x, message->prefix, true, width});
            x += width + tag_spacing;
        }
        const std::wstring& body = message->body;
        std::size_t at = 0;
        while (at < body.size()) {
            std::size_t word_end = at;
            while (word_end < body.size() && !std::iswspace(body[word_end])) ++word_end;
            std::size_t space_end = word_end;
            while (space_end < body.size() && std::iswspace(body[space_end])) ++space_end;
            if (word_end == at) {  // leading white space
                at = space_end;
                continue;
            }
            const std::wstring word = body.substr(at, word_end - at);
            const std::wstring spaced = word + (space_end > word_end ? L" " : L"");
            const int width = canvas.text_width(body_font, word);
            const int advance = canvas.text_width(body_font, spaced);
            at = space_end;
            const bool overflows = x + width > content_width;
            const bool split = overflows && width > body_width / 3;
            if (overflows && x > body_x && !split) {
                ++line;
                x = body_x;
            }
            if (!split) {
                place(spaced, advance);
                continue;
            }
            // A long word breaks wherever the line ends.
            std::wstring piece;
            for (const wchar_t ch : spaced) {
                if (x + canvas.text_width(body_font, piece + ch) > content_width && !piece.empty()) {
                    place(piece, canvas.text_width(body_font, piece));
                    piece.clear();
                    ++line;
                    x = body_x;
                }
                piece.push_back(ch);
            }
            if (!piece.empty()) place(piece, canvas.text_width(body_font, piece));
        }

        const int row_height = (line + 1) * line_height + pad_y * 2;
        y -= row_height;
        if (y < view_top) break;
        const int left = view_left + pad_x, top = y + pad_y;
        if (!message->name.empty()) {
            // fitName: the name and its colon, shortened to the column.
            const int available = body_x - name_gap;
            std::wstring name = message->name + L":";
            for (std::size_t keep = message->name.size(); keep > 0 && canvas.text_width(name_font, name) > available; --keep)
                name = message->name.substr(0, keep - 1) + L"\x2026:";
            const int width = canvas.text_width(name_font, name);
            canvas.text(name_font, name, left + std::max(available - width, 0), top,
                        readable(message->name_color), OutlineWidth, Outline, alpha);
        }
        const Color text_color = readable(message->text, message->system ? 200.0f : 120.0f);
        for (const auto& run : runs) {
            const int run_x = left + run.x, run_y = top + run.line * line_height;
            if (!run.tag) {
                canvas.text(body_font, run.text, run_x, run_y, text_color, OutlineWidth, Outline, alpha);
                continue;
            }
            // PerpChat.TagColors and DrawTag.
            const Color base = readable(message->category);
            const auto lighten = [](unsigned char value) {
                return static_cast<unsigned char>(std::lround(value + (255 - value) * 0.3f));
            };
            const auto darken = [](unsigned char value) { return static_cast<unsigned char>(value * 0.4f); };
            const Color fill{darken(base.r), darken(base.g), darken(base.b), 200};
            const Color ink{lighten(base.r), lighten(base.g), lighten(base.b), 255};
            const int height = line_height - tag_inset * 2;
            canvas.rounded(tag_radius, run_x, run_y + tag_inset, run.width, height, fill, alpha);
            const int text_width = canvas.text_width(tag_font, run.text);
            const int text_height = canvas.font_height(tag_font);
            canvas.text(tag_font, run.text, run_x + (run.width - text_width) / 2,
                        run_y + tag_inset + (height - text_height) / 2, ink, 1.0f, Color{0, 0, 0, 180}, alpha);
        }
    }
}

void paint_storage(Canvas& canvas, const StorageView& view) {
    // The storage entity window (OpenStorageEntWindow): measured from the game at 1920 wide,
    // in ScreenScale units. Each slot shows its item's model as the game draws it, or the
    // item's name when there is no picture of it.
    constexpr int Columns = 7;
    const int slot = canvas.scaled(22.7f);
    const int gap = std::max(canvas.scaled(1.7f), 1);
    const int inner = canvas.scaled(2.7f);
    const int outer = canvas.scaled(4.7f);
    const int between = std::max(canvas.scaled(2.0f), 1);
    const int bar = canvas.scaled(12.0f);
    const int pane_head = canvas.scaled(10.0f);
    const Font title{Face::RobotoBold, std::max(static_cast<int>(canvas.scale(6.3f)), 15), 700};
    const Font heading{Face::RobotoBold, std::max(static_cast<int>(canvas.scale(5.2f)), 13), 700};
    const Font label{Face::Roboto, std::max(static_cast<int>(canvas.scale(4.2f)), 12), 400};
    const Font tiny{Face::Roboto, std::max(static_cast<int>(canvas.scale(3.4f)), 10), 400};
    const auto rows_of = [&](const StoragePane& pane) {
        return (static_cast<int>(pane.slots.size()) + Columns - 1) / Columns;
    };
    const int rows = std::max({5, rows_of(view.own), rows_of(view.storage)});
    const int pane_width = inner * 2 + Columns * slot + (Columns - 1) * gap;
    const int pane_height = pane_head + rows * slot + (rows - 1) * gap + inner;
    const int hint_height = view.hint.empty() ? outer : canvas.font_height(label) + outer * 2;
    const int width = outer * 2 + pane_width * 2 + between;
    const int height = bar + outer + pane_height + hint_height;
    const int left = (canvas.width() - width) / 2;
    const int top = (canvas.height() - height) / 2;
    const Color white{255, 255, 255, 255};

    canvas.fill(left, top, width, height, Color{20, 20, 20, 250});
    canvas.fill(left, top, width, bar, Color{10, 10, 10, 255});
    const int title_y = top + (bar - canvas.font_height(title)) / 2;
    canvas.text(title, view.title, left + outer, title_y, white, 0.0f, Color{});
    if (!view.subtitle.empty())
        canvas.text(label, view.subtitle, left + outer + canvas.text_width(title, view.title) + canvas.scaled(3.0f),
                    top + (bar - canvas.font_height(label)) / 2 + 1, Color{225, 225, 225, 255}, 0.0f, Color{});
    const std::wstring close = L"\x00D7";
    canvas.text(title, close, left + width - outer - canvas.text_width(title, close), title_y, white, 0.0f, Color{});

    const auto fitted = [&](std::wstring text, int most) {
        if (canvas.text_width(tiny, text) <= most) return text;
        while (text.size() > 1 && canvas.text_width(tiny, text + L"\x2026") > most) text.pop_back();
        while (!text.empty() && text.back() == L' ') text.pop_back();
        return text + L"\x2026";
    };
    const auto pane = [&](const StoragePane& content, int x) {
        const int y = top + bar + outer;
        canvas.fill(x, y, pane_width, pane_height, Color{31, 31, 31, 255});
        canvas.text(heading, content.heading, x + inner, y + (pane_head - canvas.font_height(heading)) / 2,
                    white, 0.0f, Color{});
        if (!content.note.empty())
            canvas.text(label, content.note, x + pane_width - inner - canvas.text_width(label, content.note),
                        y + (pane_head - canvas.font_height(label)) / 2, Color{215, 215, 215, 255}, 0.0f, Color{});
        // The game draws as many slots as the storage has room for; the room is not in a
        // demo, so the filled ones are shown and a few empty ones after them.
        const int shown = std::max(static_cast<int>(content.slots.size()), 4);
        for (int index = 0; index < shown; ++index) {
            const int slot_x = x + inner + (index % Columns) * (slot + gap);
            const int slot_y = y + pane_head + (index / Columns) * (slot + gap);
            canvas.fill(slot_x, slot_y, slot, slot, Color{22, 22, 22, 255});
            if (index >= static_cast<int>(content.slots.size())) continue;
            const InventorySlot& item = content.slots[static_cast<std::size_t>(index)];
            const int room = slot - 4;
            // Up to three lines of the name, broken between words, for an item with no picture.
            std::vector<std::wstring> lines;
            std::wstring rest = item.name;
            if (item.icon && item.icon->size > 0) {
                canvas.image(*item.icon, slot_x, slot_y, slot, slot);
                rest.clear();
            }
            while (!rest.empty() && lines.size() < 3) {
                std::size_t cut = std::wstring::npos;
                if (canvas.text_width(tiny, rest) > room && lines.size() < 2) {
                    for (std::size_t at = rest.find(L' '); at != std::wstring::npos; at = rest.find(L' ', at + 1)) {
                        if (canvas.text_width(tiny, rest.substr(0, at)) > room) break;
                        cut = at;
                    }
                }
                if (cut == std::wstring::npos) {
                    lines.push_back(fitted(rest, room));
                    break;
                }
                lines.push_back(rest.substr(0, cut));
                rest.erase(0, cut + 1);
            }
            const int line_height = canvas.font_height(tiny);
            int line_y = slot_y + std::max((slot - line_height * static_cast<int>(lines.size())) / 2 - 2, 1);
            for (const auto& line : lines) {
                canvas.text(tiny, line, slot_x + (slot - canvas.text_width(tiny, line)) / 2, line_y,
                            Color{item.color.r, item.color.g, item.color.b, 255}, 0.0f, Color{});
                line_y += line_height;
            }
            if (item.amount > 1) {
                const std::wstring count = std::to_wstring(item.amount);
                canvas.text(label, count, slot_x + slot - canvas.scaled(1.2f) - canvas.text_width(label, count),
                            slot_y + slot - canvas.font_height(label), white, 1.0f, Color{0, 0, 0, 200});
            }
        }
    };
    pane(view.own, left + outer);
    pane(view.storage, left + outer + pane_width + between);
    if (!view.hint.empty())
        canvas.text(label, view.hint, left + outer, top + height - outer - canvas.font_height(label),
                    Color{225, 225, 225, 255}, 0.0f, Color{});
}

void paint_radio(Canvas& canvas, const std::vector<RadioChannel>& channels) {
    // The jobs module's "RadioTalking" overlay: a square 6% of the screen's height marks each
    // channel's place, 40% across for the primary channel and 60% for the other, 1% down.
    // The name is RobotoSS7 outlined in black, each talker RobotoSS5 outlined in their team's
    // colour, half a percent of the height apart. The muted sign stands 7% of the width to the
    // inner side, where the server draws its crossed-out radio.
    const Font title{Face::Roboto, std::max(static_cast<int>(canvas.scale(7.0f)), 14), 400};
    const Font line{Face::Roboto, std::max(static_cast<int>(canvas.scale(5.0f)), 12), 400};
    const int box = static_cast<int>(canvas.height() * 0.06f);
    const int padding = std::max(static_cast<int>(canvas.height() * 0.005f), 1);
    const Color white{255, 255, 255, 255};
    for (const auto& channel : channels) {
        const float across = channel.across >= 0.0f ? channel.across : channel.primary ? 0.4f : 0.6f;
        const int left = static_cast<int>((canvas.width() - box) * across);
        const int center = left + box / 2;
        int y = static_cast<int>(canvas.height() * 0.01f);
        if (!channel.talking.empty()) {
            canvas.text(title, channel.name, center - canvas.text_width(title, channel.name) / 2, y,
                        white, 1.0f, {0, 0, 0, 255});
            y += canvas.font_height(title);
        }
        y += padding;
        for (const auto& talker : channel.talking) {
            std::wstring text = talker.text;
            if (text.size() > 35) text = text.substr(0, 35) + L"...";
            canvas.text(line, text, center - canvas.text_width(line, text) / 2, y, white, 1.0f, talker.team);
            y += canvas.font_height(line) + padding;
        }
        if (channel.muted) {
            const std::wstring sign = L"MUTED";
            const int at = center + static_cast<int>(canvas.width() * (channel.primary ? 0.07f : -0.07f));
            canvas.text(line, sign, at - canvas.text_width(line, sign) / 2,
                        static_cast<int>(canvas.height() * 0.01f) + (box - canvas.font_height(line)) / 2,
                        {255, 90, 90, 255}, 1.0f, {0, 0, 0, 255});
        }
    }
}

void paint_progress(Canvas& canvas, const ProgressView& view) {
    // guicore/general/time_progressbar.lua: half the screen wide, 80 pixels high, the fill in
    // the interface's accent colour (blue unless the player chose another).
    constexpr int Height = 80, Inset = 2;
    const int width = canvas.width() / 2;
    const int x = canvas.width() / 2 - width / 2;
    const int y = canvas.height() / 2 - Height / 2;
    const int radius = canvas.scaled(2.0f);
    canvas.rounded(radius, x, y, width, Height, Color{20, 20, 20, 210});
    const int fill = static_cast<int>(static_cast<float>(width - Inset * 2) * std::clamp(view.fraction, 0.0f, 1.0f));
    if (fill > 0) {
        const int fill_radius = std::max(radius - Inset, 0);
        canvas.rounded(fill_radius, x + Inset, y + Inset, std::max(fill, fill_radius * 2), Height - Inset * 2,
                       Color{31, 130, 190, 240});
    }
    const Color white{255, 255, 255, 255}, black{0, 0, 0, 255};
    if (!view.title.empty()) {
        const Font font{Face::Roboto, std::max(canvas.scaled(10.0f), 14), 500};
        const int picture = view.icon ? Height - 16 : 0;
        const int left = canvas.width() / 2 - (canvas.text_width(font, view.title) + picture) / 2;
        if (view.icon) canvas.image(*view.icon, left, y + 8, picture, picture);
        canvas.text(font, view.title, left + picture, canvas.height() / 2 - canvas.font_height(font) / 2,
                    white, 1.0f, black);
    }
    if (view.cancellable) {
        const Font font{Face::Roboto, std::max(canvas.scaled(6.0f), 11), 500};
        const std::wstring hint = L"Press C to cancel";
        canvas.text(font, hint, canvas.width() / 2 - canvas.text_width(font, hint) / 2,
                    canvas.height() / 2 + Height / 2 + canvas.scaled(3.0f), white, 1.0f, black);
    }
}

void paint_notices(Canvas& canvas, const std::vector<Notice>& notices) {
    // guicore/general/phnotification.lua.
    constexpr float Duration = 5.0f, Fade = 0.5f;
    constexpr Color Colors[4]{{2, 136, 209, 255}, {237, 108, 2, 255}, {211, 47, 47, 255}, {46, 125, 50, 255}};
    constexpr const wchar_t* Signs[4]{L"i", L"!", L"\x00D7", L"\x2713"};
    const Font body{Face::Roboto, std::max(static_cast<int>(canvas.scale(4.5f)), 13), 500};
    const Font sign{Face::RobotoBold, std::max(static_cast<int>(canvas.scale(4.5f)), 13), 700};
    const int height = canvas.scaled(12.0f);
    const int icon = static_cast<int>(height * 0.6f);
    const int radius = canvas.scaled(1.5f);
    int y = canvas.height() - height - static_cast<int>(canvas.height() * 0.2f);
    for (auto notice = notices.rbegin(); notice != notices.rend(); ++notice) {
        if (notice->age < 0.0f || notice->age >= Duration + Fade) continue;
        const float opacity = std::clamp(std::min(notice->age / Fade, (Duration + Fade - notice->age) / Fade), 0.0f, 1.0f);
        const int type = std::clamp(notice->type, 0, 3);
        const int width = std::max(canvas.text_width(body, notice->text) + icon + canvas.scaled(7.0f), canvas.scaled(30.0f));
        const int x = canvas.width() - width - canvas.scaled(6.0f);
        canvas.rounded(radius, x, y, width, height, Colors[type], opacity);
        const Color edge{255, 255, 255, 22};
        canvas.fill(x + radius, y, width - radius * 2, 1, edge, opacity);
        canvas.fill(x + radius, y + height - 1, width - radius * 2, 1, edge, opacity);
        // The icon: a white disc carrying the kind's sign.
        const int icon_x = x + canvas.scaled(2.0f), icon_y = y + (height - icon) / 2;
        canvas.rounded(icon / 2, icon_x, icon_y, icon, icon, Color{255, 255, 255, 255}, opacity);
        canvas.text(sign, Signs[type], icon_x + (icon - canvas.text_width(sign, Signs[type])) / 2,
                    icon_y + (icon - canvas.font_height(sign)) / 2, Colors[type], 0.0f, Color{}, opacity);
        canvas.text(body, notice->text, icon_x + icon + canvas.scaled(2.0f), y + (height - canvas.font_height(body)) / 2,
                    Color{255, 255, 255, 255}, 0.0f, Color{}, opacity);
        y -= height + canvas.scaled(5.0f);
        if (y < 0) break;
    }
}

void paint_wheel(Canvas& canvas, const WheelView& view) {
    // The inventory wheel's Lua (drawInventoryHud, drawCircles, populateCircles): a ring a third
    // of the screen's height in radius and half of that inside; every kind of item has an
    // equal share of it (perp_inventory_drawmode 3, the default).
    const float cx = static_cast<float>(canvas.width()) / 2.0f, cy = static_cast<float>(canvas.height()) / 2.0f;
    const float outer = static_cast<float>(canvas.height()) / 3.0f;
    const float inner = outer / 2.0f;
    constexpr float Radians = 0.01745329f;
    const Color outline{0, 0, 0, 160}, white{255, 255, 255, 255}, black{0, 0, 0, 255};
    const Font big{Face::Tahoma, std::max(canvas.scaled(8.5f), 18), 700};
    const Font small{Face::Tahoma, std::max(canvas.scaled(6.0f), 14), 700};
    const Font count{Face::Tahoma, 20, 900};
    const auto centred = [&](const Font& font, const std::wstring& text, float x, float y, Color color, Color edge) {
        canvas.text(font, text, static_cast<int>(x) - canvas.text_width(font, text) / 2,
                    static_cast<int>(y) - canvas.font_height(font) / 2, color, 1.0f, edge);
    };
    const int kinds = static_cast<int>(view.items.size());
    const auto spoke = [&](float degrees) {
        const float c = std::cos(degrees * Radians), s = std::sin(degrees * Radians);
        canvas.line(cx + c * inner, cy + s * inner, cx + c * outer, cy + s * outer, outline);
    };
    if (kinds == 0) {
        canvas.ring(cx, cy, inner, outer, 0.0f, 360.0f, Color{150, 150, 150, 150});
    }
    for (int index = 0; index < kinds; ++index) {
        const float from = 360.0f * static_cast<float>(index) / static_cast<float>(kinds);
        const float to = 360.0f * static_cast<float>(index + 1) / static_cast<float>(kinds);
        Color sector = view.items[static_cast<std::size_t>(index)].color;
        sector.a = 95;
        canvas.ring(cx, cy, inner, outer, from, to, sector);
        spoke(from);
    }
    if (kinds > 0) spoke(360.0f);
    canvas.ring(cx, cy, inner - 0.6f, inner + 0.6f, 0.0f, 360.0f, outline);
    canvas.ring(cx, cy, outer - 0.6f, outer + 0.6f, 0.0f, 360.0f, outline);
    for (int index = 0; index < kinds; ++index) {
        const auto& item = view.items[static_cast<std::size_t>(index)];
        const float share = 360.0f / static_cast<float>(kinds);
        const float middle = (static_cast<float>(index) + 0.5f) * share * Radians;
        const float size = share > 90.0f ? 100.0f
            : std::clamp(std::fabs(std::sin(share * Radians)) * outer, 5.0f, 100.0f);
        const float x = cx + std::cos(middle) * (outer + inner) / 2.0f, y = cy + std::sin(middle) * (outer + inner) / 2.0f;
        if (item.icon)
            canvas.image(*item.icon, static_cast<int>(x - size / 2), static_cast<int>(y - size / 2),
                         static_cast<int>(size), static_cast<int>(size));
        if (size > 15.0f) centred(count, std::to_wstring(item.amount), x, y, white, black);
    }
    const int line = canvas.font_height(small);
    const std::wstring carried = L"Carried Items: " + std::to_wstring(view.total);
    canvas.text(small, carried, static_cast<int>(cx) - canvas.text_width(small, carried) / 2,
                static_cast<int>(cy + outer * 1.13f) - line * 2, white, 1.0f, black);
    if (view.middle >= 0 && view.middle < kinds) {
        const auto& item = view.items[static_cast<std::size_t>(view.middle)];
        Color disc = item.color;
        disc.a = 180;
        canvas.ring(cx, cy, 0.0f, inner, 0.0f, 360.0f, disc);
        if (item.icon) canvas.image(*item.icon, static_cast<int>(cx) - 70, static_cast<int>(cy) - 70, 140, 135);
        const float x = (static_cast<float>(canvas.width()) * 1.5f + outer) / 2.0f;
        float y = static_cast<float>(canvas.height()) * 0.3f;
        Color name = item.color;
        name.a = 255;
        centred(big, item.name, x, y - static_cast<float>(line) / 2.0f, name, black);
        y = static_cast<float>(canvas.height()) * 0.35f + static_cast<float>(line);
        centred(small, L"In inventory: " + std::to_wstring(item.amount), x, y, white, black);
        if (view.equipped) centred(small, L"Equipped", x, y + static_cast<float>(line), white, black);
    }
}

void paint_inventory(Canvas& canvas, const InventoryView& view) {
    // PerpUI's window and item slots (guicore/perpui): sizes are ScreenScale units. Each slot
    // carries its item's name underneath, in place of the model the game draws inside it.
    const int slot = canvas.scaled(20.0f);
    const int cell = canvas.scaled(34.0f);
    const int gap = static_cast<int>(canvas.scale(1.2f) * 1.5f);
    const int pad = static_cast<int>(canvas.scale(2.8f) * 1.5f);
    const int header = canvas.scaled(10.0f);
    const int radius = canvas.scaled(2.0f);
    const int slot_radius = canvas.scaled(1.5f);
    const Font heading{Face::RobotoBold, std::max(static_cast<int>(canvas.scale(6.0f)), 15), 700};
    const Font label{Face::RobotoMedium, std::max(static_cast<int>(canvas.scale(4.3f)), 12), 500};
    const Font small{Face::RobotoMedium, std::max(static_cast<int>(canvas.scale(3.8f)), 11), 500};
    const Font initials{Face::RobotoBold, std::max(static_cast<int>(canvas.scale(7.0f)), 16), 700};
    const int caption_line = canvas.font_height(small);
    const int row = slot + caption_line * 2 + gap;
    const int columns = std::max(view.columns, 1);
    const int rows = std::max(view.rows, (static_cast<int>(view.slots.size()) + columns - 1) / columns);
    const int footer = view.footer.empty() ? 0 : canvas.font_height(label) + gap;
    const int width = pad * 2 + columns * cell + (columns - 1) * gap;
    const int height = header + pad + rows * row + (rows - 1) * gap + footer + pad;
    const int left = (canvas.width() - width) / 2;
    const int top = (canvas.height() - height) / 2;

    canvas.rounded(radius, left, top, width, height, Color{20, 20, 20, 250});
    canvas.text(heading, view.title, left + pad, top + (header - canvas.font_height(heading)) / 2 + 1,
                Color{255, 255, 255, 255}, 0.0f, Color{});
    canvas.fill(left, top + header, width, 1, Color{150, 150, 150, 72});

    // The text that fits a width, ending in an ellipsis when it had to be cut.
    const auto fitted = [&](std::wstring text, int most) {
        if (canvas.text_width(small, text) <= most) return text;
        while (text.size() > 1 && canvas.text_width(small, text + L"\x2026") > most) text.pop_back();
        while (!text.empty() && text.back() == L' ') text.pop_back();
        return text + L"\x2026";
    };
    const int grid_top = top + header + pad;
    for (int index = 0; index < columns * rows; ++index) {
        const int cell_x = left + pad + (index % columns) * (cell + gap);
        const int x = cell_x + (cell - slot) / 2;
        const int y = grid_top + (index / columns) * (row + gap);
        canvas.rounded(slot_radius, x, y, slot, slot, Color{0, 0, 0, 120});
        if (index >= static_cast<int>(view.slots.size())) continue;
        const InventorySlot& item = view.slots[static_cast<std::size_t>(index)];
        // The item's model, or its initials where there is no picture of it.
        const bool pictured = item.icon && item.icon->size > 0;
        if (pictured) canvas.image(*item.icon, x, y, slot, slot);
        std::wstring letters;
        bool start = !pictured;
        for (const wchar_t ch : item.name) {
            if (start && std::iswalnum(ch) && letters.size() < 2) letters.push_back(static_cast<wchar_t>(std::towupper(ch)));
            start = ch == L' ' || ch == L'(' || ch == L'-';
        }
        canvas.text(initials, letters, x + (slot - canvas.text_width(initials, letters)) / 2,
                    y + (slot - canvas.font_height(initials)) / 2, Color{item.color.r, item.color.g, item.color.b, 255},
                    0.0f, Color{});
        if (item.amount > 1) {
            const std::wstring count = std::to_wstring(item.amount);
            const int count_x = x + slot - canvas.scaled(1.2f) - canvas.text_width(label, count);
            const int count_y = y + slot - canvas.scaled(0.4f) - canvas.font_height(label);
            canvas.text(label, count, count_x + 1, count_y + 1, Color{0, 0, 0, 200}, 0.0f, Color{});
            canvas.text(label, count, count_x, count_y, Color{255, 255, 255, 255}, 0.0f, Color{});
        }
        // Two lines of name, broken between words.
        std::wstring first = item.name, second;
        if (canvas.text_width(small, first) > cell) {
            std::size_t cut = std::wstring::npos;
            for (std::size_t at = first.find(L' '); at != std::wstring::npos; at = first.find(L' ', at + 1)) {
                if (canvas.text_width(small, first.substr(0, at)) > cell) break;
                cut = at;
            }
            if (cut != std::wstring::npos) {
                second = first.substr(cut + 1);
                first.erase(cut);
            }
        }
        first = fitted(first, cell);
        second = fitted(second, cell);
        const Color ink{225, 225, 225, 255};
        canvas.text(small, first, cell_x + (cell - canvas.text_width(small, first)) / 2, y + slot + 1, ink, 0.0f, Color{});
        if (!second.empty())
            canvas.text(small, second, cell_x + (cell - canvas.text_width(small, second)) / 2,
                        y + slot + 1 + caption_line, ink, 0.0f, Color{});
    }
    if (!view.footer.empty())
        canvas.text(label, view.footer, left + pad, top + height - pad - canvas.font_height(label),
                    Color{180, 180, 180, 255}, 0.0f, Color{});
}

}  // namespace gmod::ui::perp
