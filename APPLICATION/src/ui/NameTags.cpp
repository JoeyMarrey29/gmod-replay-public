#include "ui/NameTags.h"

#include "ui/PerpUi.h"

#include <algorithm>
#include <cmath>

namespace gmod::ui {

COLORREF health_color(float fraction) {
    const float health = std::clamp(fraction, 0.0f, 1.0f);
    return RGB(std::lround(255.0f * std::min(1.0f, 2.0f - 2.0f * health)),
               std::lround(255.0f * std::min(1.0f, 2.0f * health)), 0);
}

// Drawn as the server's HUD draws player tags (guicore/cl_hud.lua, playercore/cl_player.lua):
// PlayerNameFont, white, outlined one pixel in the team's colour, the name at half strength.
void NameTags::paint(HDC dc, int width, int height, const std::vector<NameTag>& tags,
                     const ScopeProjection& scope) {
    perp::Canvas canvas(dc, width, height);
    // cl_fonts.lua: Tahoma at ScreenScale(6.25), weight 1000; the tiny one at 5.5, weight 600.
    const perp::Font name_font{perp::Face::Tahoma, std::max(static_cast<int>(canvas.scale(6.25f)), 13), 1000};
    const perp::Font tiny_font{perp::Face::Tahoma, std::max(static_cast<int>(canvas.scale(5.5f)), 11), 600};
    const int name_height = canvas.font_height(name_font);
    const int tiny_height = canvas.font_height(tiny_font);
    // Far tags first so near ones draw over them.
    std::vector<const NameTag*> ordered;
    ordered.reserve(tags.size());
    for (const auto& tag : tags) ordered.push_back(&tag);
    std::sort(ordered.begin(), ordered.end(),
              [](const NameTag* a, const NameTag* b) { return a->depth > b->depth; });
    std::vector<std::array<POINT, 3>> lens;
    for (const auto& triangle : scope.triangles) {
        std::array<POINT, 3> points;
        for (int i = 0; i < 3; ++i) {
            points[i] = {static_cast<LONG>(std::lround((triangle[i].clip[0]/triangle[i].clip[3]+1)*0.5f*width)),
                         static_cast<LONG>(std::lround((1-triangle[i].clip[1]/triangle[i].clip[3])*0.5f*height))};
        }
        lens.push_back(points);
    }
    for (const auto* tag : ordered) {
        canvas.clip(&lens, tag->scoped);
        const int center = static_cast<int>(std::lround(tag->x));
        int bottom = static_cast<int>(std::lround(tag->y));
        const int block_bottom = bottom;
        int block_width = 0;
        const perp::Color team{GetRValue(tag->color), GetGValue(tag->color), GetBValue(tag->color), 255};
        const auto line = [&](const perp::Font& font, int line_height, const std::wstring& text,
                              perp::Color color, perp::Color outline) {
            const int text_width = canvas.text_width(font, text);
            canvas.text(font, text, center - text_width / 2, bottom - line_height, color, 1.0f, outline, tag->opacity);
            block_width = std::max(block_width, text_width);
            bottom -= line_height;
        };
        if (!tag->status.empty())
            line(tiny_font, tiny_height, tag->status, {255, 255, 0, 255}, {50, 50, 50, 255});
        if (!tag->job.empty())
            line(tiny_font, tiny_height, tag->job, {255, 255, 255, 255}, team);
        if (tag->health >= 0) {
            const COLORREF color = health_color(tag->health / 100.0f);
            line(tiny_font, tiny_height, std::to_wstring(tag->health) + L" HP",
                 {GetRValue(color), GetGValue(color), GetBValue(color), 255}, {0, 0, 0, 255});
        }
        if (tag->plain)
            line(name_font, name_height, tag->name, {255, 255, 255, 255}, {0, 0, 0, 255});
        else
            line(name_font, name_height, tag->name, {255, 255, 255, 127},
                 {team.r, team.g, team.b, 127});
        if (!tag->steam.empty())
            line(tiny_font, tiny_height, tag->steam, {190, 190, 190, 255}, {0, 0, 0, 255});
        if (!tag->steam_id.empty())
            line(tiny_font, tiny_height, tag->steam_id, {160, 160, 160, 255}, {0, 0, 0, 255});
        if (tag->hovered) {
            // A frame around the tag marks the player the cursor would select.
            const int left = center - block_width / 2 - 4, right = center + block_width / 2 + 5;
            const int top = bottom - 2, base = block_bottom + 3;
            const perp::Color white{255, 255, 255, 255};
            canvas.fill(left, top, right - left, 1, white);
            canvas.fill(left, base - 1, right - left, 1, white);
            canvas.fill(left, top, 1, base - top, white);
            canvas.fill(right - 1, top, 1, base - top, white);
        }
    }
    canvas.clip(nullptr, true);
}

} // namespace gmod::ui
