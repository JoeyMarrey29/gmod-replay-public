#include "source/bsp/BspReader.h"

#include "source/bsp/BspFile.h"
#include "source/bsp/BspModelGeometry.h"

#include <algorithm>
#include <atomic>
#include <iostream>
#include <chrono>
#include <array>
#include <future>
#include <thread>
#include <cfloat>
#include <cctype>
#include <cstdlib>
#include <cmath>
#include <cstring>
#include <limits>
#include <map>
#include <sstream>
#include <stdexcept>
#include <set>
#include <unordered_map>
#include <mutex>

namespace gmod::source::bsp {
namespace {

constexpr std::size_t EntityLump = 0;
constexpr std::size_t VertexLump = 3;
constexpr std::size_t FaceLump = 7;
constexpr std::size_t EdgeLump = 12;
constexpr std::size_t SurfedgeLump = 13;
constexpr std::size_t ModelLump = 14;
constexpr std::size_t TexdataLump = 2;
constexpr std::size_t TexinfoLump = 6;
constexpr std::size_t OverlayLump = 45;
constexpr std::size_t OverlaySize = 352;
constexpr std::size_t TextureStringDataLump = 43;
constexpr std::size_t TextureStringTableLump = 44;
constexpr std::size_t DispInfoLump = 26;
constexpr std::size_t DispVertsLump = 33;
constexpr std::size_t DispInfoSize = 176;
constexpr std::size_t DispVertSize = 20;
constexpr std::size_t PlaneLump = 1;
constexpr std::size_t NodeLump = 5;
constexpr std::size_t LeafLump = 10;
constexpr std::size_t VisibilityLump = 4;
constexpr std::size_t LeafFaceLump = 16;
constexpr std::size_t WorldLightLump = 15;
constexpr std::size_t WorldLightSize = 88;
constexpr int32_t EmitSkylight = 3;
constexpr int LeafFlagSky = 0x1;
// SURF_SKY2D | SURF_SKY | SURF_TRIGGER | SURF_NODRAW | SURF_HINT | SURF_SKIP:
// faces the engine never draws.
constexpr int32_t HiddenSurfaceFlags = 0x2 | 0x4 | 0x40 | 0x80 | 0x100 | 0x200;
constexpr std::size_t LightingLump = 8;
// LDR variants: leaf ambient index and leaf ambient lighting samples.
constexpr std::size_t AmbientIndexLump = 52;
constexpr std::size_t AmbientLightingLump = 56;
// HDR variants of the lighting lumps. Their faces carry their own light offsets and styles.
constexpr std::size_t AmbientIndexHdrLump = 51;
constexpr std::size_t LightingHdrLump = 53;
constexpr std::size_t WorldLightHdrLump = 54;
constexpr std::size_t AmbientLightingHdrLump = 55;
constexpr std::size_t FaceHdrLump = 58;
constexpr int AtlasWidth = 4096;
constexpr int MaxAtlasHeight = 16384;
constexpr int MaxLightmapSide = 256;

struct Edge {
    uint16_t first;
    uint16_t second;
};

struct Face {
    int32_t first_edge;
    int16_t edge_count;
    int16_t texinfo;
    int16_t dispinfo;
    std::array<std::uint8_t, 4> styles;
    int32_t light_offset;
    int32_t lightmap_mins[2];
    int32_t lightmap_size[2];
};

// Cuts `host`, a triangle of a wall or floor, down to the part an overlay covers and appends
// it to `out` just in front of the surface, lit as the surface is. `corner` is the overlay's
// outline in world space, `corner_uv` its texture coordinates there.
void append_overlay(const Triangle& host, const Vec3 (&corner)[4], const float (&corner_uv)[4][2],
                    const Vec3& normal, float lift, const std::string& material,
                    const float (&texture_size)[2], std::vector<Triangle>& out) {
    const auto sub = [](const Vec3& p, const Vec3& q) { return Vec3{p.x - q.x, p.y - q.y, p.z - q.z}; };
    const auto dot = [](const Vec3& p, const Vec3& q) { return p.x * q.x + p.y * q.y + p.z * q.z; };
    struct Point { Vec3 at; float light[2]; float weight[3]; };
    for (const auto& half : {std::array<int, 3>{0, 1, 2}, std::array<int, 3>{0, 2, 3}}) {
        // Where a point lies in this half of the outline, seen along the overlay's normal.
        const Vec3 origin = corner[half[0]];
        const Vec3 e1 = sub(corner[half[1]], origin), e2 = sub(corner[half[2]], origin);
        const float d11 = dot(e1, e1), d12 = dot(e1, e2), d22 = dot(e2, e2);
        const float area = d11 * d22 - d12 * d12;
        if (!(area > 1e-6f)) continue;
        const auto weigh = [&](Point& point) {
            auto offset = sub(point.at, origin);
            const float out_of_plane = dot(offset, normal);
            offset = {offset.x - normal.x * out_of_plane, offset.y - normal.y * out_of_plane,
                      offset.z - normal.z * out_of_plane};
            const float p1 = dot(offset, e1), p2 = dot(offset, e2);
            point.weight[1] = (d22 * p1 - d12 * p2) / area;
            point.weight[2] = (d11 * p2 - d12 * p1) / area;
            point.weight[0] = 1.0f - point.weight[1] - point.weight[2];
        };
        std::vector<Point> polygon;
        const Vec3* host_points[3]{&host.a, &host.b, &host.c};
        for (int index = 0; index < 3; ++index) {
            Point point{*host_points[index], {host.lightmap_uv[index][0], host.lightmap_uv[index][1]}, {}};
            weigh(point);
            polygon.push_back(point);
        }
        for (int side = 0; side < 3 && !polygon.empty(); ++side) {
            std::vector<Point> kept;
            for (std::size_t index = 0; index < polygon.size(); ++index) {
                const auto& from = polygon[index];
                const auto& to = polygon[(index + 1) % polygon.size()];
                const bool from_in = from.weight[side] >= 0.0f, to_in = to.weight[side] >= 0.0f;
                if (from_in) kept.push_back(from);
                if (from_in == to_in) continue;
                const float f = from.weight[side] / (from.weight[side] - to.weight[side]);
                Point cut{};
                cut.at = {from.at.x + (to.at.x - from.at.x) * f, from.at.y + (to.at.y - from.at.y) * f,
                          from.at.z + (to.at.z - from.at.z) * f};
                for (int k = 0; k < 2; ++k) cut.light[k] = from.light[k] + (to.light[k] - from.light[k]) * f;
                for (int k = 0; k < 3; ++k) cut.weight[k] = from.weight[k] + (to.weight[k] - from.weight[k]) * f;
                kept.push_back(cut);
            }
            polygon = std::move(kept);
        }
        for (std::size_t index = 1; index + 1 < polygon.size(); ++index) {
            const Point* points[3]{&polygon[0], &polygon[index], &polygon[index + 1]};
            Triangle triangle;
            Vec3* target[3]{&triangle.a, &triangle.b, &triangle.c};
            for (int k = 0; k < 3; ++k) {
                const auto& point = *points[k];
                *target[k] = {point.at.x + normal.x * lift, point.at.y + normal.y * lift,
                              point.at.z + normal.z * lift};
                for (int axis = 0; axis < 2; ++axis) {
                    triangle.uv[k][axis] = point.weight[0] * corner_uv[half[0]][axis]
                        + point.weight[1] * corner_uv[half[1]][axis]
                        + point.weight[2] * corner_uv[half[2]][axis];
                    triangle.lightmap_uv[k][axis] = point.light[axis];
                }
            }
            triangle.material = material;
            triangle.texdata_size[0] = texture_size[0];
            triangle.texdata_size[1] = texture_size[1];
            triangle.sky_3d = host.sky_3d;
            out.push_back(std::move(triangle));
        }
    }
}

struct LightmapBlock {
    int x = -1;
    int y = -1;
    int width = 0;
    int height = 0;
};

struct DispInfo {
    Vec3 start_position;
    int32_t vert_start;
    int32_t power;
};

struct DispVert {
    Vec3 vector;
    float distance;
    float alpha;
};

template <typename T>
T read_value(const std::vector<std::uint8_t>& bytes, std::size_t offset) {
    if (offset + sizeof(T) > bytes.size()) {
        throw std::runtime_error("BSP structure extends beyond its lump.");
    }
    T value{};
    std::memcpy(&value, bytes.data() + offset, sizeof(T));
    return value;
}

std::vector<std::uint8_t> read_lump(const BspFile& file, std::size_t index) {
    return file.lump(index);
}

// The HDR lump when HDR lighting is in use and the map has one, otherwise the LDR lump.
std::size_t lit_lump(const BspFile& file, bool hdr, std::size_t hdr_lump, std::size_t ldr_lump) {
    return hdr && file.lump_location(hdr_lump).second > 0 ? hdr_lump : ldr_lump;
}

// A map compiled with HDR carries a second face array (its own light offsets and styles)
// and a second lighting lump. The two face arrays describe the same faces in the same order.
bool has_hdr_lighting(const BspFile& file) {
    const auto faces = file.lump_location(FaceHdrLump).second;
    return faces > 0 && faces == file.lump_location(FaceLump).second
        && file.lump_location(LightingHdrLump).second > 0;
}

// Source ColorRGBExp32: three 8-bit mantissas sharing one signed exponent.
// Lightmap luxels are stored in 0..255 light units; ambient samples in 0..1.
float rgbexp_to_linear(std::uint8_t mantissa, std::int8_t exponent) {
    // 2^e for every signed byte, so a luxel costs a multiply rather than an ldexp call.
    static const auto scales = [] {
        std::array<float, 256> table{};
        for (int index = 0; index < 256; ++index)
            table[static_cast<std::size_t>(index)] = std::ldexp(1.0f, static_cast<std::int8_t>(index));
        return table;
    }();
    return static_cast<float>(mantissa) * scales[static_cast<std::uint8_t>(exponent)];
}

std::uint32_t encode_rgb9e5(float red, float green, float blue) {
    constexpr int mantissa_bits = 9;
    constexpr int bias = 15;
    constexpr int max_exponent = 31;
    const float max_value = (511.0f / 512.0f) * std::ldexp(1.0f, max_exponent - bias);
    red = std::clamp(red, 0.0f, max_value);
    green = std::clamp(green, 0.0f, max_value);
    blue = std::clamp(blue, 0.0f, max_value);
    const float largest = std::max({red, green, blue});
    if (largest <= 0.0f) {
        return 0;
    }
    int exponent = std::max(-bias - 1, static_cast<int>(std::floor(std::log2(largest)))) + 1 + bias;
    float denominator = std::ldexp(1.0f, exponent - bias - mantissa_bits);
    if (static_cast<int>(std::floor(largest / denominator + 0.5f)) == 512) {
        ++exponent;
        denominator *= 2.0f;
    }
    auto mantissa = [&](float value) {
        return static_cast<std::uint32_t>(std::floor(value / denominator + 0.5f));
    };
    return (static_cast<std::uint32_t>(exponent) << 27) | (mantissa(blue) << 18)
        | (mantissa(green) << 9) | mantissa(red);
}

// Point-to-leaf lookup over the BSP node tree.
struct BspTree {
    static constexpr std::size_t PlaneSize = 20;
    static constexpr std::size_t NodeSize = 32;
    std::vector<std::uint8_t> planes;
    std::vector<std::uint8_t> nodes;
    std::vector<std::uint8_t> leaves;
    std::size_t leaf_size = 32;

    std::size_t leaf_count() const { return leaves.size() / leaf_size; }

    std::size_t leaf_at(const Vec3& point) const {
        const std::size_t node_count = nodes.size() / NodeSize;
        const std::size_t plane_count = planes.size() / PlaneSize;
        int32_t child = 0;
        for (std::size_t steps = 0; child >= 0; ++steps) {
            if (static_cast<std::size_t>(child) >= node_count || steps > node_count) {
                throw std::runtime_error("BSP node tree is invalid.");
            }
            const auto node = static_cast<std::size_t>(child) * NodeSize;
            const auto plane_number = read_value<int32_t>(nodes, node);
            if (plane_number < 0 || static_cast<std::size_t>(plane_number) >= plane_count) {
                throw std::runtime_error("BSP node references an invalid plane.");
            }
            const auto plane = static_cast<std::size_t>(plane_number) * PlaneSize;
            const float distance = point.x * read_value<float>(planes, plane)
                + point.y * read_value<float>(planes, plane + 4)
                + point.z * read_value<float>(planes, plane + 8)
                - read_value<float>(planes, plane + 12);
            child = read_value<int32_t>(nodes, node + (distance < 0.0f ? 8 : 4));
        }
        const auto leaf = static_cast<std::size_t>(-1 - child);
        if (leaf >= leaf_count()) {
            throw std::runtime_error("BSP node references an invalid leaf.");
        }
        return leaf;
    }

    bool clear_segment(const Vec3& a, const Vec3& b, int child=0, std::size_t depth=0) const {
        if (depth > nodes.size()/NodeSize) return false;
        if (child < 0) {
            const auto leaf = static_cast<std::size_t>(-1-child);
            return leaf < leaf_count() && (read_value<int32_t>(leaves,leaf*leaf_size)&1)==0;
        }
        const auto node = static_cast<std::size_t>(child)*NodeSize;
        if (node+NodeSize > nodes.size()) return false;
        const auto plane = static_cast<std::size_t>(read_value<int32_t>(nodes,node))*PlaneSize;
        if (plane+PlaneSize > planes.size()) return false;
        const auto distance = [&](const Vec3& p) {
            return p.x*read_value<float>(planes,plane)+p.y*read_value<float>(planes,plane+4)
                +p.z*read_value<float>(planes,plane+8)-read_value<float>(planes,plane+12);
        };
        const float da=distance(a), db=distance(b);
        const int side=da<0 ? 8 : 4;
        if ((da<0)==(db<0)) return clear_segment(a,b,read_value<int32_t>(nodes,node+side),depth+1);
        const float f=std::clamp(da/(da-db),0.0f,1.0f);
        const Vec3 mid{a.x+(b.x-a.x)*f,a.y+(b.y-a.y)*f,a.z+(b.z-a.z)*f};
        return clear_segment(a,mid,read_value<int32_t>(nodes,node+side),depth+1)
            && clear_segment(mid,b,read_value<int32_t>(nodes,node+(side==4?8:4)),depth+1);
    }

    int cluster(std::size_t leaf) const {
        return read_value<int16_t>(leaves, leaf * leaf_size + 4);
    }
};

BspTree load_tree(const BspFile& file, const std::vector<std::uint8_t>& header) {
    BspTree tree;
    tree.planes = read_lump(file, PlaneLump);
    tree.nodes = read_lump(file, NodeLump);
    tree.leaves = read_lump(file, LeafLump);
    // Lump version 0 leaves embed an ambient cube (56 bytes); later ones don't.
    tree.leaf_size = read_value<int32_t>(header, 8 + LeafLump * 16 + 8) == 0 ? 56 : 32;
    if (tree.planes.size() % BspTree::PlaneSize != 0 || tree.nodes.empty()
        || tree.nodes.size() % BspTree::NodeSize != 0
        || tree.leaves.size() % tree.leaf_size != 0) {
        throw std::runtime_error("BSP tree lumps have unexpected sizes.");
    }
    return tree;
}

std::string entity_value(const std::string& entity, const char* key) {
    const auto token = std::string("\"") + key + "\"";
    const auto key_start = entity.find(token);
    if (key_start == std::string::npos) {
        return {};
    }
    auto value_start = key_start + token.size();
    while (value_start < entity.size()
        && std::isspace(static_cast<unsigned char>(entity[value_start]))) {
        ++value_start;
    }
    if (value_start >= entity.size() || entity[value_start] != '"') {
        return {};
    }
    ++value_start;
    const auto value_end = entity.find('"', value_start);
    return value_end == std::string::npos
        ? std::string{}
        : entity.substr(value_start, value_end - value_start);
}

void read_vector3(const std::string& value, float output[3]) {
    std::istringstream stream(value);
    float parsed[3];
    if (stream >> parsed[0] >> parsed[1] >> parsed[2]) {
        std::copy(parsed, parsed + 3, output);
    }
}

std::optional<SkyCamera> find_sky_camera(const std::string& text) {
    std::size_t cursor = 0;
    while (cursor < text.size()) {
        const auto begin = text.find('{', cursor);
        if (begin == std::string::npos) {
            break;
        }
        const auto end = text.find('}', begin + 1);
        if (end == std::string::npos) {
            throw std::runtime_error("BSP entity lump has an unterminated entity.");
        }
        cursor = end + 1;
        const auto entity = text.substr(begin + 1, end - begin - 1);
        if (entity_value(entity, "classname") != "sky_camera") {
            continue;
        }
        SkyCamera camera{};
        std::istringstream origin_stream(entity_value(entity, "origin"));
        if (!(origin_stream >> camera.origin.x >> camera.origin.y >> camera.origin.z)) {
            continue;
        }
        const auto scale = entity_value(entity, "scale");
        if (!scale.empty()) {
            camera.scale = std::stof(scale);
        }
        if (camera.scale <= 0.0f) {
            throw std::runtime_error("sky_camera has a non-positive scale.");
        }
        camera.fog_enabled = entity_value(entity, "fogenable") == "1";
        auto number = [&](const char* key, float fallback) {
            const auto text_value = entity_value(entity, key);
            return text_value.empty() ? fallback : std::stof(text_value);
        };
        camera.fog_start = number("fogstart", 0.0f);
        camera.fog_end = number("fogend", 0.0f);
        camera.fog_max_density = number("fogmaxdensity", 1.0f);
        camera.fog_blend = entity_value(entity, "fogblend") == "1";
        // 0..255 colours become the linear-free 0..1 values the engine blends with.
        float color[3]{};
        read_vector3(entity_value(entity, "fogcolor"), color);
        for (int c = 0; c < 3; ++c) camera.fog_color[c] = color[c] / 255.0f;
        float color2[3]{color[0], color[1], color[2]};
        read_vector3(entity_value(entity, "fogcolor2"), color2);
        for (int c = 0; c < 3; ++c) camera.fog_color2[c] = color2[c] / 255.0f;
        read_vector3(entity_value(entity, "fogdir"), camera.fog_direction);
        return camera;
    }
    return std::nullopt;
}

std::optional<SkyPaint> find_sky_paint(const std::string& text) {
    std::size_t cursor = 0;
    while (cursor < text.size()) {
        const auto begin = text.find('{', cursor);
        if (begin == std::string::npos) {
            break;
        }
        const auto end = text.find('}', begin + 1);
        if (end == std::string::npos) {
            throw std::runtime_error("BSP entity lump has an unterminated entity.");
        }
        cursor = end + 1;
        const auto entity = text.substr(begin + 1, end - begin - 1);
        if (entity_value(entity, "classname") != "env_skypaint") {
            continue;
        }
        SkyPaint paint{};
        read_vector3(entity_value(entity, "topcolor"), paint.top);
        read_vector3(entity_value(entity, "bottomcolor"), paint.bottom);
        read_vector3(entity_value(entity, "sunnormal"), paint.sun_normal);
        read_vector3(entity_value(entity, "suncolor"), paint.sun_color);
        const auto size = entity_value(entity, "sunsize");
        if (!size.empty()) {
            paint.sun_size = std::stof(size);
        }
        const auto bias = entity_value(entity, "fadebias");
        if (!bias.empty()) {
            paint.fade_bias = std::stof(bias);
        }
        const auto hdr_scale = entity_value(entity, "hdrscale");
        if (!hdr_scale.empty()) {
            paint.hdr_scale = std::stof(hdr_scale);
        }
        return paint;
    }
    return std::nullopt;
}

// Calls `visit` with the text between the braces of every entity.
template <typename Visit>
void for_each_entity(const std::string& text, Visit&& visit) {
    std::size_t cursor = 0;
    while (cursor < text.size()) {
        const auto begin = text.find('{', cursor);
        const auto end = begin == std::string::npos ? begin : text.find('}', begin + 1);
        if (end == std::string::npos) {
            break;
        }
        cursor = end + 1;
        visit(text.substr(begin + 1, end - begin - 1));
    }
}

std::string lowercase(std::string value) {
    std::transform(value.begin(), value.end(), value.begin(),
        [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
    return value;
}

// The exposure range and bloom the map gives its env_tonemap_controller when it starts:
// its logic_auto fires SetAutoExposureMin/Max and SetBloomScale at the controller.
ToneMap find_tone_map(const std::string& text) {
    ToneMap tone{};
    std::vector<std::string> controllers;
    for_each_entity(text, [&](const std::string& entity) {
        if (entity_value(entity, "classname") == "env_tonemap_controller") {
            controllers.push_back(lowercase(entity_value(entity, "targetname")));
        }
    });
    if (controllers.empty()) {
        return tone;
    }
    for_each_entity(text, [&](const std::string& entity) {
        if (entity_value(entity, "classname") != "logic_auto") {
            return;
        }
        // Outputs are "<Output>" "target<ESC>Input<ESC>param<ESC>delay<ESC>once" pairs.
        std::vector<std::string> tokens;
        std::size_t cursor = 0;
        while ((cursor = entity.find('"', cursor)) != std::string::npos) {
            const auto close = entity.find('"', cursor + 1);
            if (close == std::string::npos) {
                break;
            }
            tokens.push_back(entity.substr(cursor + 1, close - cursor - 1));
            cursor = close + 1;
        }
        for (std::size_t i = 0; i + 1 < tokens.size(); i += 2) {
            if (tokens[i].rfind("On", 0) != 0) {
                continue;
            }
            auto value = tokens[i + 1];
            std::replace(value.begin(), value.end(), '\x1b', ',');
            std::vector<std::string> parts;
            std::stringstream stream(value);
            for (std::string part; std::getline(stream, part, ',');) {
                parts.push_back(part);
            }
            if (parts.size() < 3
                || std::find(controllers.begin(), controllers.end(), lowercase(parts[0]))
                    == controllers.end()) {
                continue;
            }
            char* parsed_end = nullptr;
            const float parameter = std::strtof(parts[2].c_str(), &parsed_end);
            if (parsed_end == parts[2].c_str() || !(parameter >= 0.0f)) {
                continue;
            }
            const auto input = lowercase(parts[1]);
            if (input == "setautoexposuremin") {
                tone.exposure_min = parameter;
            } else if (input == "setautoexposuremax") {
                tone.exposure_max = parameter;
            } else if (input == "setbloomscale") {
                tone.bloom_scale = parameter;
            }
        }
    });
    tone.exposure_max = std::max(tone.exposure_max, tone.exposure_min);
    return tone;
}

// The far clip distance the map's visibility was compiled with: the map compiler takes it from
// the first fog controller, and leaves out of each cluster's list whatever lies beyond it.
float find_visibility_radius(const std::string& text) {
    float radius = 0.0f;
    bool found = false;
    for_each_entity(text, [&](const std::string& entity) {
        if (found || entity_value(entity, "classname") != "env_fog_controller") {
            return;
        }
        found = true;
        radius = std::max(std::strtof(entity_value(entity, "farz").c_str(), nullptr), 0.0f);
    });
    return radius;
}

// The fog controller the map starts with: the one flagged as master, otherwise the first.
std::optional<WorldFog> find_world_fog(const std::string& text) {
    std::optional<WorldFog> found;
    bool found_master = false;
    for_each_entity(text, [&](const std::string& entity) {
        if (found_master || entity_value(entity, "classname") != "env_fog_controller") {
            return;
        }
        const bool master = (std::atoi(entity_value(entity, "spawnflags").c_str()) & 1) != 0;
        if (found && !master) {
            return;
        }
        found_master = master;
        if (entity_value(entity, "fogenable") != "1") {
            found.reset();
            return;
        }
        auto number = [&](const char* key, float fallback) {
            const auto text_value = entity_value(entity, key);
            char* parsed_end = nullptr;
            const float parsed = std::strtof(text_value.c_str(), &parsed_end);
            return parsed_end == text_value.c_str() ? fallback : parsed;
        };
        WorldFog fog{};
        fog.start = number("fogstart", 0.0f);
        fog.end = number("fogend", 0.0f);
        fog.max_density = std::clamp(number("fogmaxdensity", 1.0f), 0.0f, 1.0f);
        fog.blend = entity_value(entity, "fogblend") == "1";
        float color[3]{255.0f, 255.0f, 255.0f};
        read_vector3(entity_value(entity, "fogcolor"), color);
        float color2[3]{color[0], color[1], color[2]};
        read_vector3(entity_value(entity, "fogcolor2"), color2);
        for (int c = 0; c < 3; ++c) {
            fog.color[c] = color[c] / 255.0f;
            fog.color2[c] = color2[c] / 255.0f;
        }
        read_vector3(entity_value(entity, "fogdir"), fog.direction);
        if (fog.end > fog.start) {
            found = fog;
        } else {
            found.reset();
        }
    });
    return found;
}

} // namespace

BspReader::BspReader(std::filesystem::path path, bool prefer_hdr)
    : path_(std::move(path)), prefer_hdr_(prefer_hdr) {}

BspSummary BspReader::read() {
    auto profile_mark = std::chrono::steady_clock::now();
    std::string profile;
    const auto lap = [&](const char* name) {
        const auto now = std::chrono::steady_clock::now();
        profile += std::string(" ") + name + "="
            + std::to_string(std::chrono::duration<double>(now - profile_mark).count());
        profile_mark = now;
    };
    const auto bsp = BspFile::open(path_);
    const BspFile& file = *bsp;
    const auto& header = file.header();

    const auto magic = read_value<std::array<char, 4>>(header, 0);
    if (std::string(magic.data(), magic.size()) != "VBSP") {
        throw std::runtime_error("BSP magic is not VBSP.");
    }
    const auto version = read_value<int32_t>(header, 4);
    hdr_ = prefer_hdr_ && has_hdr_lighting(file);

    const auto vertex_bytes = read_lump(file, VertexLump);
    const auto edge_bytes = read_lump(file, EdgeLump);
    const auto surfedge_bytes = read_lump(file, SurfedgeLump);
    const auto face_bytes = read_lump(file, hdr_ ? FaceHdrLump : FaceLump);
    const auto model_bytes = read_lump(file, ModelLump);
    const auto texdata_bytes = read_lump(file, TexdataLump);
    const auto texinfo_bytes = read_lump(file, TexinfoLump);
    const auto texture_string_data = read_lump(file, TextureStringDataLump);
    const auto texture_string_table = read_lump(file, TextureStringTableLump);
    const auto dispinfo_bytes = read_lump(file, DispInfoLump);
    const auto dispvert_bytes = read_lump(file, DispVertsLump);
    if (dispinfo_bytes.size() % DispInfoSize != 0
        || dispvert_bytes.size() % DispVertSize != 0) {
        throw std::runtime_error("BSP displacement lump has an invalid size.");
    }
    std::vector<DispInfo> dispinfos;
    dispinfos.reserve(dispinfo_bytes.size() / DispInfoSize);
    for (std::size_t offset = 0; offset < dispinfo_bytes.size(); offset += DispInfoSize) {
        dispinfos.push_back({
            {read_value<float>(dispinfo_bytes, offset),
             read_value<float>(dispinfo_bytes, offset + 4),
             read_value<float>(dispinfo_bytes, offset + 8)},
            read_value<int32_t>(dispinfo_bytes, offset + 12),
            read_value<int32_t>(dispinfo_bytes, offset + 20)});
    }
    std::vector<DispVert> dispverts;
    dispverts.reserve(dispvert_bytes.size() / DispVertSize);
    for (std::size_t offset = 0; offset < dispvert_bytes.size(); offset += DispVertSize) {
        dispverts.push_back({
            {read_value<float>(dispvert_bytes, offset),
             read_value<float>(dispvert_bytes, offset + 4),
             read_value<float>(dispvert_bytes, offset + 8)},
            read_value<float>(dispvert_bytes, offset + 12),
            read_value<float>(dispvert_bytes, offset + 16)});
    }

    // The largest lump; it is wanted for the lightmaps only, after the tables, sky and lights.
    auto lighting_read = std::async(std::launch::async, [&file, hdr = hdr_] {
        return read_lump(file, hdr ? LightingHdrLump : LightingLump);
    });
    lap("lumps");
    if (vertex_bytes.size() % 12 != 0
        || edge_bytes.size() % 4 != 0
        || surfedge_bytes.size() % 4 != 0
        || face_bytes.size() % 56 != 0
        || model_bytes.size() < 48) {
        throw std::runtime_error("BSP geometry lump has an invalid size.");
    }

    std::vector<Vec3> vertices;
    vertices.reserve(vertex_bytes.size() / 12);
    for (std::size_t offset = 0; offset < vertex_bytes.size(); offset += 12) {
        vertices.push_back({
            read_value<float>(vertex_bytes, offset),
            read_value<float>(vertex_bytes, offset + 4),
            read_value<float>(vertex_bytes, offset + 8)
        });
    }

    std::vector<Edge> edges;
    edges.reserve(edge_bytes.size() / 4);
    for (std::size_t offset = 0; offset < edge_bytes.size(); offset += 4) {
        edges.push_back({
            read_value<uint16_t>(edge_bytes, offset),
            read_value<uint16_t>(edge_bytes, offset + 2)
        });
    }

    std::vector<int32_t> surfedges;
    surfedges.reserve(surfedge_bytes.size() / 4);
    for (std::size_t offset = 0; offset < surfedge_bytes.size(); offset += 4) {
        surfedges.push_back(read_value<int32_t>(surfedge_bytes, offset));
    }

    std::vector<std::string> texture_names;
    for (std::size_t offset = 0; offset + 4 <= texture_string_table.size(); offset += 4) {
        const auto string_offset = read_value<int32_t>(texture_string_table, offset);
        if (string_offset < 0
            || static_cast<std::size_t>(string_offset) >= texture_string_data.size()) {
            texture_names.emplace_back();
            continue;
        }
        const auto* start = reinterpret_cast<const char*>(
            texture_string_data.data() + string_offset);
        const auto* end = static_cast<const char*>(
            std::memchr(start, '\0', texture_string_data.size() - string_offset));
        texture_names.emplace_back(start, end ? end : start);
    }
    std::vector<int32_t> texdata_names;
    std::vector<int32_t> texdata_widths;
    std::vector<int32_t> texdata_heights;
    for (std::size_t offset = 0; offset + 32 <= texdata_bytes.size(); offset += 32) {
        texdata_names.push_back(read_value<int32_t>(texdata_bytes, offset + 12));
        texdata_widths.push_back(read_value<int32_t>(texdata_bytes, offset + 16));
        texdata_heights.push_back(read_value<int32_t>(texdata_bytes, offset + 20));
    }
    texdata_materials_.clear();
    for (const auto name : texdata_names)
        texdata_materials_.push_back(name >= 0 && static_cast<std::size_t>(name) < texture_names.size()
            ? texture_names[static_cast<std::size_t>(name)] : std::string());
    std::vector<int32_t> texinfo_texdata;
    std::vector<int32_t> texinfo_flags;
    struct TextureAxes {
        float A[4]{};
        float v[4]{};
        float lightmap_u[4]{};
        float lightmap_v[4]{};
    };
    std::vector<TextureAxes> texture_axes;
    for (std::size_t offset = 0; offset + 72 <= texinfo_bytes.size(); offset += 72) {
        texinfo_texdata.push_back(read_value<int32_t>(texinfo_bytes, offset + 68));
        texinfo_flags.push_back(read_value<int32_t>(texinfo_bytes, offset + 64));
        TextureAxes axes{};
        for (int component = 0; component < 4; ++component) {
            axes.A[component] = read_value<float>(
                texinfo_bytes, offset + component * 4);
            axes.v[component] = read_value<float>(
                texinfo_bytes, offset + 16 + component * 4);
            axes.lightmap_u[component] = read_value<float>(
                texinfo_bytes, offset + 32 + component * 4);
            axes.lightmap_v[component] = read_value<float>(
                texinfo_bytes, offset + 48 + component * 4);
        }
        texture_axes.push_back(axes);
    }

    std::vector<Face> faces;
    faces.reserve(face_bytes.size() / 56);
    for (std::size_t offset = 0; offset < face_bytes.size(); offset += 56) {
        faces.push_back({
            read_value<int32_t>(face_bytes, offset + 4),
            read_value<int16_t>(face_bytes, offset + 8),
            read_value<int16_t>(face_bytes, offset + 10),
            read_value<int16_t>(face_bytes, offset + 12),
            read_value<std::array<std::uint8_t, 4>>(face_bytes, offset + 16),
            read_value<int32_t>(face_bytes, offset + 20),
            {read_value<int32_t>(face_bytes, offset + 28),
             read_value<int32_t>(face_bytes, offset + 32)},
            {read_value<int32_t>(face_bytes, offset + 36),
             read_value<int32_t>(face_bytes, offset + 40)}
        });
    }

    lap("tables");
    const auto world_first_face = read_value<int32_t>(model_bytes, 40);
    const auto world_face_count = read_value<int32_t>(model_bytes, 44);
    if (world_first_face < 0 || world_face_count < 0
        || static_cast<std::size_t>(world_first_face + world_face_count) > faces.size()) {
        throw std::runtime_error("BSP world model face range is invalid.");
    }

    // The 3D skybox is a miniature map elsewhere in the BSP: exactly the leaves
    // in the PVS of the sky_camera's leaf.
    sky_camera_.reset();
    sky_paint_.reset();
    sky_clusters_.clear();
    std::vector<char> sky_face(faces.size(), 0);
    std::size_t sky_3d_faces = 0;
    std::size_t hidden_faces = 0;
    {
        const auto entity_bytes = read_lump(file, EntityLump);
        const std::string entity_text(
            reinterpret_cast<const char*>(entity_bytes.data()), entity_bytes.size());
        sky_camera_ = find_sky_camera(entity_text);
        sky_paint_ = find_sky_paint(entity_text);
        tone_map_ = find_tone_map(entity_text);
        world_fog_ = find_world_fog(entity_text);
        visibility_radius_ = find_visibility_radius(entity_text);
        if (sky_camera_) {
            const auto tree = load_tree(file, header);
            const int cluster = tree.cluster(tree.leaf_at(sky_camera_->origin));
            const auto visibility = read_lump(file, VisibilityLump);
            const auto leaf_faces = read_lump(file, LeafFaceLump);
            if (cluster < 0 || visibility.size() < 4) {
                throw std::runtime_error("sky_camera is not inside a visible leaf cluster.");
            }
            const auto cluster_count = static_cast<std::size_t>(
                read_value<int32_t>(visibility, 0));
            if (static_cast<std::size_t>(cluster) >= cluster_count) {
                throw std::runtime_error("sky_camera cluster exceeds the visibility table.");
            }
            sky_clusters_.assign(cluster_count, false);
            auto at = static_cast<std::size_t>(read_value<int32_t>(
                visibility, 4 + static_cast<std::size_t>(cluster) * 8));
            for (std::size_t visible = 0; visible < cluster_count;) {
                const auto packed = read_value<std::uint8_t>(visibility, at++);
                if (packed == 0) {
                    visible += 8 * static_cast<std::size_t>(
                        read_value<std::uint8_t>(visibility, at++));
                    continue;
                }
                for (int bit = 0; bit < 8 && visible + bit < cluster_count; ++bit) {
                    if ((packed >> bit) & 1) {
                        sky_clusters_[visible + bit] = true;
                    }
                }
                visible += 8;
            }
            for (std::size_t leaf = 0; leaf < tree.leaf_count(); ++leaf) {
                const int leaf_cluster = tree.cluster(leaf);
                if (leaf_cluster < 0 || !sky_clusters_[static_cast<std::size_t>(leaf_cluster)]) {
                    continue;
                }
                const auto base = leaf * tree.leaf_size;
                const std::size_t first = read_value<std::uint16_t>(tree.leaves, base + 20);
                const std::size_t count = read_value<std::uint16_t>(tree.leaves, base + 22);
                for (std::size_t index = first; index < first + count; ++index) {
                    const std::size_t face_number = read_value<std::uint16_t>(leaf_faces, index * 2);
                    if (face_number < sky_face.size()) {
                        sky_face[face_number] = 1;
                    }
                }
            }
        }
    }

    // Faces that sit entirely at or above the lowest visibility-selected
    // skybox vertex also belong to the miniature: its terrain is split into
    // clusters the sky_camera cannot see, but the main map never reaches that high.
    sky_floor_z_ = std::numeric_limits<float>::max();
    auto face_z_range = [&](const Face& face, float& low, float& high) {
        low = std::numeric_limits<float>::max();
        high = std::numeric_limits<float>::lowest();
        if (face.first_edge < 0 || face.edge_count < 3
            || static_cast<std::size_t>(face.first_edge + face.edge_count) > surfedges.size()) {
            return false;
        }
        for (int16_t offset = 0; offset < face.edge_count; ++offset) {
            const auto surfedge = surfedges[static_cast<std::size_t>(face.first_edge + offset)];
            const auto edge_index = static_cast<std::size_t>(surfedge < 0 ? -surfedge : surfedge);
            if (edge_index >= edges.size()) {
                return false;
            }
            const auto vertex_index = surfedge >= 0 ? edges[edge_index].first : edges[edge_index].second;
            if (vertex_index >= vertices.size()) {
                return false;
            }
            low = std::min(low, vertices[vertex_index].z);
            high = std::max(high, vertices[vertex_index].z);
        }
        return true;
    };
    if (sky_camera_) {
        for (int32_t index = world_first_face; index < world_first_face + world_face_count; ++index) {
            float low = 0.0f;
            float high = 0.0f;
            if (sky_face[static_cast<std::size_t>(index)] && face_z_range(faces[static_cast<std::size_t>(index)], low, high)) {
                sky_floor_z_ = std::min(sky_floor_z_, low);
            }
        }
        if (sky_floor_z_ != std::numeric_limits<float>::max()) {
            for (int32_t index = world_first_face; index < world_first_face + world_face_count; ++index) {
                float low = 0.0f;
                float high = 0.0f;
                auto& marked = sky_face[static_cast<std::size_t>(index)];
                if (!marked && face_z_range(faces[static_cast<std::size_t>(index)], low, high)
                    && low >= sky_floor_z_) {
                    marked = 1;
                }
            }
        }
    }

    lap("sky");
    sun_light_.reset();
    {
        const auto worldlights = read_lump(
            file, lit_lump(file, hdr_, WorldLightHdrLump, WorldLightLump));
        for (std::size_t offset = 0; offset + WorldLightSize <= worldlights.size();
             offset += WorldLightSize) {
            if (read_value<int32_t>(worldlights, offset + 40) != EmitSkylight) {
                continue;
            }
            SunLight sun{};
            for (int axis = 0; axis < 3; ++axis) {
                sun.color[axis] = read_value<float>(worldlights, offset + 12 + axis * 4);
                sun.direction[axis] = read_value<float>(worldlights, offset + 24 + axis * 4);
            }
            sun_light_ = sun;
        }
    }

    lap("lights");
    world_triangles_.clear();
    lightmap_atlas_ = {};
    // Indexed by face number: brush entities (doors...) share the face array.
    std::vector<LightmapBlock> blocks(faces.size());
    std::size_t lightmap_faces = 0;
    std::size_t lightmap_failures = 0;
    float lightmap_max = 0.0f;
    double lightmap_sum = 0.0;
    std::uint64_t luxel_total = 0;
    // Each face stores one lightmap per lightstyle slot. Style 0 is constant;
    // 1-31 are animated patterns (their average is used); 32-63 are switchable
    // lights, on at map start unless every light with that style is initially dark.
    std::array<float, 256> style_weight{};
    auto styled = std::make_shared<StyledLightmaps>();
    {
        static const char* const Patterns[12] = {
            "m", "mmnmmommommnonmmonqnmmo", "abcdefghijklmnopqrstuvwxyzyxwvutsrqponmlkjihgfedcba",
            "mmmmmaaaaammmmmaaaaaabcdefgabcdefg", "mamamamamama", "jklmnopqrstuvwxyzyxwvutsrqponmlkj",
            "nmonqnmomnmomomno", "mmmaaaabcdefgmmmmaaaammmaamm", "mmmaaammmaaammmabcdefaaaammmmabcdefmmmaaaa",
            "aaaaaaaazzzzzzzz", "mmamammmmammamamaaamammma", "abcdefghijklmnopqrrqponmlkjihgfedcba"};
        for (std::size_t style = 0; style < 12; ++style) {
            float sum = 0.0f;
            const std::string pattern = Patterns[style];
            for (const char c : pattern) {
                sum += static_cast<float>(c - 'a') / 12.0f;
            }
            style_weight[style] = sum / static_cast<float>(pattern.size());
        }
        for (std::size_t style = 12; style < 32; ++style) {
            style_weight[style] = 1.0f;
        }
        std::array<int, 256> lights_on{};
        std::array<int, 256> lights_total{};
        struct StartupLight { int style; bool on; std::string target; };
        std::vector<StartupLight> startup_lights;
        // Startup TurnOn/TurnOff outputs of logic_auto, by lowercase targetname.
        std::map<std::string, bool> startup_state;
        const auto entity_bytes = read_lump(file, EntityLump);
        const std::string text(
            reinterpret_cast<const char*>(entity_bytes.data()), entity_bytes.size());
        std::size_t at = 0;
        while (at < text.size()) {
            const auto begin = text.find('{', at);
            const auto end = begin == std::string::npos ? begin : text.find('}', begin + 1);
            if (end == std::string::npos) {
                break;
            }
            at = end + 1;
            const auto entity = text.substr(begin + 1, end - begin - 1);
            const auto classname = entity_value(entity, "classname");
            if (classname == "logic_auto") {
                // Outputs are "<Output>" "target<ESC>Input<ESC>param<ESC>delay<ESC>once" pairs.
                std::size_t cursor = 0;
                std::vector<std::string> tokens;
                while ((cursor = entity.find('"', cursor)) != std::string::npos) {
                    const auto close = entity.find('"', cursor + 1);
                    if (close == std::string::npos) {
                        break;
                    }
                    tokens.push_back(entity.substr(cursor + 1, close - cursor - 1));
                    cursor = close + 1;
                }
                for (std::size_t i = 0; i + 1 < tokens.size(); i += 2) {
                    if (tokens[i].rfind("On", 0) != 0) {
                        continue;
                    }
                    auto value = tokens[i + 1];
                    std::replace(value.begin(), value.end(), '\x1b', ',');
                    std::vector<std::string> parts;
                    std::stringstream stream(value);
                    for (std::string part; std::getline(stream, part, ',');) {
                        parts.push_back(part);
                    }
                    if (parts.size() < 2) {
                        continue;
                    }
                    std::string target = parts[0];
                    std::transform(target.begin(), target.end(), target.begin(),
                        [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
                    std::string input = parts[1];
                    std::transform(input.begin(), input.end(), input.begin(),
                        [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
                    if (input == "turnoff") {
                        startup_state[target] = false;
                    } else if (input == "turnon") {
                        startup_state[target] = true;
                    }
                }
                continue;
            }
            if (classname.rfind("light", 0) != 0) {
                continue;
            }
            const auto style_text = entity_value(entity, "style");
            const int style = style_text.empty() ? 0 : std::atoi(style_text.c_str());
            if (style < 32 || style > 63) {
                continue;
            }
            const auto flags_text = entity_value(entity, "spawnflags");
            const int flags = flags_text.empty() ? 0 : std::atoi(flags_text.c_str());
            auto target = entity_value(entity, "targetname");
            std::transform(target.begin(), target.end(), target.begin(),
                [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
            bool initially_on = (flags & 1) == 0;
            startup_lights.push_back({style, initially_on, target});
        }
        for (const auto& light : startup_lights) {
            const int style = light.style;
            bool initially_on = light.on;
            const auto& target = light.target;
            const auto startup = startup_state.find(target);
            if (!target.empty() && startup != startup_state.end()) {
                initially_on = startup->second;
            }
            ++lights_total[static_cast<std::size_t>(style)];
            lights_on[static_cast<std::size_t>(style)] += initially_on ? 1 : 0;
        }
        for (std::size_t style = 32; style < 64; ++style) {
            style_weight[style] = lights_total[style] == 0 || lights_on[style] > 0 ? 1.0f : 0.0f;
        }
    }
    styled->initial = style_weight;
    lightmap_atlas_.styled = styled;
    // SURF_BUMPLIGHT faces store 4 lightmaps per style (flat, then 3 directional);
    // the flat one is first.
    auto bump_multiplier = [&](const Face& face) -> std::size_t {
        return face.texinfo >= 0 && static_cast<std::size_t>(face.texinfo) < texinfo_flags.size()
            && (texinfo_flags[static_cast<std::size_t>(face.texinfo)] & 0x800) != 0 ? 4 : 1;
    };
    auto face_style_count = [](const Face& face) {
        std::size_t count = 0;
        while (count < 4 && face.styles[count] != 255) {
            ++count;
        }
        return count;
    };
    // Entities that draw geometry: .mdl props/doors and brush models ("*N").
    struct FaceJob {
        int32_t face = 0;
        std::size_t job = 0;
    };
    struct JobTransform {
        float origin[3]{};
        float rotation[3][3]{{1, 0, 0}, {0, 1, 0}, {0, 0, 1}};
    };
    std::vector<JobTransform> job_transforms(1);
    std::vector<FaceJob> jobs;
    // The entities are parsed on another thread while the lightmaps are packed and filled;
    // the triangles need the brush jobs, so the task is joined before them.
    std::future<void> entities_task = std::async(std::launch::async, [&] {
    jobs.reserve(static_cast<std::size_t>(world_face_count) + 4096);
    for (int32_t face_index = world_first_face; face_index < world_first_face + world_face_count; ++face_index) {
        jobs.push_back({face_index, 0});
    }
    entity_models_.clear();
    brush_models_.clear();
    entity_stats_ = {};
    {
        const auto entity_bytes = read_lump(file, EntityLump);
        const std::string text(
            reinterpret_cast<const char*>(entity_bytes.data()), entity_bytes.size());
        static const std::set<std::string> BrushClasses{
            "func_door", "func_door_rotating", "func_brush", "func_rotating",
            "func_movelinear", "func_illusionary", "func_breakable", "func_button",
            "func_breakable_surf", "func_reflective_glass", "func_wall",
            "func_wall_toggle", "func_physbox"};
        auto number = [](const std::string& value, float fallback) {
            return value.empty() ? fallback : static_cast<float>(std::atof(value.c_str()));
        };
        std::map<std::string, std::string> target_models;
        std::map<std::string, Vec3> target_angles;
        std::size_t cursor = 0;
        std::size_t entity_ordinal = 0;
        while (cursor < text.size()) {
            const auto begin = text.find('{', cursor);
            const auto end = begin == std::string::npos ? begin : text.find('}', begin + 1);
            if (end == std::string::npos) {
                break;
            }
            cursor = end + 1;
            const std::size_t current_entity_ordinal = entity_ordinal++;
            const auto entity = text.substr(begin + 1, end - begin - 1);
            const auto targetname = entity_value(entity, "targetname");
            const auto authored_model = entity_value(entity, "model");
            if (!targetname.empty()) {
                target_models[targetname] = authored_model;
                float rotation[3]{};
                read_vector3(entity_value(entity, "angles"), rotation);
                target_angles[targetname] = {rotation[0],rotation[1],rotation[2]};
            }
            const auto classname = entity_value(entity, "classname");
            const auto& model = authored_model;
            const bool brush = !model.empty() && model[0] == '*';
            const bool prop = classname.rfind("prop_", 0) == 0 && model.size() > 4
                && model.compare(model.size() - 4, 4, ".mdl") == 0
                && classname != "prop_static" && classname != "prop_detail";
            if (!(brush && BrushClasses.contains(classname)) && !prop) {
                continue;
            }
            const bool hidden = entity_value(entity, "rendermode") == "10"
                || entity_value(entity, "StartDisabled") == "1"
                || (static_cast<int>(number(entity_value(entity, "effects"), 0.0f)) & 32) != 0;
            if (hidden) {
                ++entity_stats_.skipped_hidden;
                if (brush) continue;
            }
            Vec3 origin{};
            Vec3 angles{};
            float parsed[3]{};
            read_vector3(entity_value(entity, "origin"), parsed);
            origin = {parsed[0], parsed[1], parsed[2]};
            parsed[0] = parsed[1] = parsed[2] = 0.0f;
            read_vector3(entity_value(entity, "angles"), parsed);
            angles = {parsed[0], parsed[1], parsed[2]};
            if (prop) {
                if (number(entity_value(entity, "modelscale"), 1.0f) != 1.0f) {
                    ++entity_stats_.scaled_models;
                }
                EntityModel result{classname, model, origin, angles, hidden,
                    static_cast<int>(number(entity_value(entity, "skin"), 0.0f)),
                    number(entity_value(entity, "fademaxdist"), 0.0f),
                    static_cast<int>(number(entity_value(entity, "body"), 0.0f)),
                    classname == "prop_door_rotating"
                        ? static_cast<int>(number(entity_value(entity, "hardware"), 0.0f)) : 0,
                    number(entity_value(entity, "distance"), 90.0f),
                    number(entity_value(entity, "speed"), 100.0f),
                    static_cast<int>(number(entity_value(entity, "opendir"), 1.0f))};
                result.map_created_id = map_creation_id(current_entity_ordinal);
                if (const float scale = number(entity_value(entity, "modelscale"), 1.0f); scale > 0.0f)
                    result.scale = scale;
                result.targetname = targetname;
                result.parent_name = entity_value(entity, "parentname");
                if (const auto attachment = result.parent_name.find(',');
                    attachment != std::string::npos) {
                    result.parent_name.resize(attachment);
                }
                entity_models_.push_back(std::move(result));
                ++entity_stats_.model_entities;
                continue;
            }
            const auto model_index = static_cast<std::size_t>(std::atoi(model.c_str() + 1));
            if (model_index == 0) {
                continue;
            }
            const auto face_range = model_face_range(model_bytes, model_index, faces.size());
            if (!face_range || face_range->count <= 0) {
                continue;
            }
            const auto first = face_range->first;
            const auto count = face_range->count;
            // Source AngleMatrix (the same one static props use).
            constexpr float degrees_to_radians = 0.01745329251994329577f;
            const float cp = std::cos(angles.x * degrees_to_radians);
            const float sp = std::sin(angles.x * degrees_to_radians);
            const float cy = std::cos(angles.y * degrees_to_radians);
            const float sy = std::sin(angles.y * degrees_to_radians);
            const float cr = std::cos(angles.z * degrees_to_radians);
            const float sr = std::sin(angles.z * degrees_to_radians);
            JobTransform transform;
            transform.origin[0] = origin.x;
            transform.origin[1] = origin.y;
            transform.origin[2] = origin.z;
            const float rotation[3][3] = {
                {cy * cp, cy * sp * sr - sy * cr, cy * sp * cr + sy * sr},
                {sy * cp, sy * sp * sr + cy * cr, sy * sp * cr - cy * sr},
                {-sp, cp * sr, cp * cr}};
            std::copy(&rotation[0][0], &rotation[0][0] + 9, &transform.rotation[0][0]);
            job_transforms.push_back(transform);
            BrushModel brush_model;
            brush_model.classname = classname;
            brush_model.targetname = entity_value(entity, "targetname");
            brush_model.model = model;
            brush_model.model_index = model_index;
            brush_model.origin = origin;
            brush_model.angles = angles;
            brush_models_.push_back(std::move(brush_model));
            for (int32_t face = first; face < first + count; ++face) {
                jobs.push_back({face, brush_models_.size()});
            }
            ++entity_stats_.brush_entities;
            entity_stats_.brush_faces += static_cast<std::size_t>(count);
        }
        for (auto& entity_model : entity_models_) {
            const auto parent = target_models.find(entity_model.parent_name);
            if (!entity_model.parent_name.empty() && parent != target_models.end()) {
                entity_model.parent_model = parent->second;
                entity_model.parent_angles = target_angles.at(entity_model.parent_name);
            }
        }
    }

    });
    // Function scope: the lightmap fill reads these from its own thread until it is joined, and
    // the future is declared after them so that it is the first to go should anything throw.
    const auto lighting = lighting_read.get();
    const auto lighting_length = static_cast<std::uint64_t>(lighting.size());
    std::vector<std::size_t> candidates;
    std::future<void> lightmap_fill;
    {
        for (std::size_t index = 0; index < blocks.size(); ++index) {
            const auto& face = faces[index];
            if (face.styles[0] == 255 || face.light_offset < 0) {
                continue;
            }
            // Warp (water) surfaces are never lightmapped by the engine; their
            // stored lightmaps are black.
            if (face.texinfo >= 0 && static_cast<std::size_t>(face.texinfo) < texinfo_flags.size()
                && (texinfo_flags[static_cast<std::size_t>(face.texinfo)] & 0x8) != 0) {
                continue;
            }
            const int width = face.lightmap_size[0] + 1;
            const int height = face.lightmap_size[1] + 1;
            if (width < 1 || height < 1 || width > MaxLightmapSide || height > MaxLightmapSide
                || static_cast<std::uint64_t>(face.light_offset)
                    + static_cast<std::uint64_t>(width) * height * 4 * face_style_count(face)
                        * bump_multiplier(face)
                        > lighting_length) {
                ++lightmap_failures;
                continue;
            }
            blocks[index].width = width;
            blocks[index].height = height;
            candidates.push_back(index);
        }
        std::sort(candidates.begin(), candidates.end(), [&](std::size_t a, std::size_t b) {
            return blocks[a].height != blocks[b].height
                ? blocks[a].height > blocks[b].height
                : blocks[a].width > blocks[b].width;
        });
        // Shelf packing with a replicated one-luxel border so bilinear
        // filtering never reads a neighbouring face.
        int cursor_x = 0;
        int shelf_y = 0;
        int shelf_height = 0;
        for (const auto index : candidates) {
            auto& block = blocks[index];
            const int footprint_width = block.width + 2;
            const int footprint_height = block.height + 2;
            if (cursor_x + footprint_width > AtlasWidth) {
                shelf_y += shelf_height;
                shelf_height = 0;
                cursor_x = 0;
            }
            block.x = cursor_x + 1;
            block.y = shelf_y + 1;
            cursor_x += footprint_width;
            shelf_height = std::max(shelf_height, footprint_height);
        }
        lap("lightmap_pack");
        const int atlas_height = shelf_y + shelf_height;
        if (atlas_height > MaxAtlasHeight) {
            throw std::runtime_error("BSP lightmaps do not fit in a Direct3D 12 texture.");
        }
        if (!candidates.empty()) {
            lightmap_atlas_.width = AtlasWidth;
            lightmap_atlas_.height = atlas_height;
            lightmap_atlas_.texels.assign(
                static_cast<std::size_t>(AtlasWidth) * atlas_height, 0);
            // The atlas fills on its own threads while the entities and triangles below are
            // built; nothing before the summary reads the texels or the totals.
            lightmap_fill = std::async(std::launch::async, [&] {
            // Every face owns its own block of the atlas, so faces decode on all cores. The
            // faces a switchable light reaches also keep their raw styles; those are done
            // first, on this thread, because they append to the shared styled list.
            struct Scratch {
                std::vector<float> accumulated;
                std::vector<std::uint32_t> encoded;
                float max = 0.0f;
                double sum = 0.0;
                std::uint64_t luxels = 0;
                std::size_t faces = 0;
            };
            // Every face a switchable light (styles 32 to 63) reaches keeps its raw styles:
            // the server turns those lights on and off, and a demo says which are lit.
            const auto switchable = [&](const Face& face, std::size_t styles) {
                return std::any_of(face.styles.begin(), face.styles.begin() + styles,
                                   [](std::uint8_t style) { return style >= 32 && style < 64; });
            };
            const auto decode_face = [&](std::size_t index, Scratch& scratch, bool retain_styles) {
                const auto& block = blocks[index];
                const auto& face = faces[index];
                const std::size_t luxels = static_cast<std::size_t>(block.width) * block.height;
                const std::size_t styles = face_style_count(face);
                const std::size_t stride = luxels * 4 * bump_multiplier(face);
                const auto* raw = lighting.data() + face.light_offset;
                auto& accumulated = scratch.accumulated;
                auto& encoded = scratch.encoded;
                accumulated.assign(luxels * 3, 0.0f);
                if (retain_styles) {
                    styled->blocks.push_back({block.x,block.y,block.width,block.height});
                    StyledLightmapBlock* retained = &styled->blocks.back();
                    for (std::size_t slot = 0; slot < styles; ++slot) {
                        retained->styles.push_back(face.styles[slot]);
                        auto& values = retained->samples.emplace_back(luxels * 3);
                        const auto* samples = raw + slot * stride;
                        for (std::size_t luxel = 0; luxel < luxels; ++luxel)
                            for (std::size_t c = 0; c < 3; ++c)
                                values[luxel*3+c] = rgbexp_to_linear(samples[luxel*4+c],
                                    static_cast<std::int8_t>(samples[luxel*4+3])) / 255.0f;
                    }
                }
                for (std::size_t slot = 0; slot < styles; ++slot) {
                    const float weight = style_weight[face.styles[slot]];
                    if (weight <= 0.0f) {
                        continue;
                    }
                    const auto* samples = raw + slot * stride;
                    for (std::size_t luxel = 0; luxel < luxels; ++luxel) {
                        const auto exponent = static_cast<std::int8_t>(samples[luxel * 4 + 3]);
                        for (std::size_t channel = 0; channel < 3; ++channel) {
                            accumulated[luxel * 3 + channel] += weight
                                * rgbexp_to_linear(samples[luxel * 4 + channel], exponent) / 255.0f;
                        }
                    }
                }
                encoded.resize(luxels);
                for (std::size_t luxel = 0; luxel < luxels; ++luxel) {
                    const float red = accumulated[luxel * 3];
                    const float green = accumulated[luxel * 3 + 1];
                    const float blue = accumulated[luxel * 3 + 2];
                    encoded[luxel] = encode_rgb9e5(red, green, blue);
                    scratch.max = std::max({scratch.max, red, green, blue});
                    scratch.sum += (red + green + blue) / 3.0f;
                }
                scratch.luxels += encoded.size();
                for (int y = -1; y <= block.height; ++y) {
                    const int source_y = std::clamp(y, 0, block.height - 1);
                    for (int x = -1; x <= block.width; ++x) {
                        const int source_x = std::clamp(x, 0, block.width - 1);
                        lightmap_atlas_.texels[
                            static_cast<std::size_t>(block.y + y) * AtlasWidth + block.x + x] =
                            encoded[static_cast<std::size_t>(source_y) * block.width + source_x];
                    }
                }
                ++scratch.faces;
            };
            std::vector<char> done(blocks.size(), 0);
            std::vector<Scratch> scratches(1);
            for (const auto index : candidates) {
                if (!switchable(faces[index], face_style_count(faces[index]))) continue;
                decode_face(index, scratches.front(), true);
                done[index] = 1;
            }
            // One core stays with the triangles that are built while the atlas fills.
            const unsigned hardware = std::thread::hardware_concurrency();
            const unsigned workers = std::clamp(hardware > 2 ? hardware - 1 : hardware, 1u, 16u);
            scratches.resize(1 + workers);
            std::atomic<std::size_t> next_candidate{0};
            std::vector<std::thread> pool;
            for (unsigned worker = 0; worker < workers; ++worker) {
                pool.emplace_back([&, worker] {
                    auto& scratch = scratches[1 + worker];
                    for (std::size_t at = next_candidate++; at < candidates.size(); at = next_candidate++) {
                        const auto index = candidates[at];
                        if (!done[index]) decode_face(index, scratch, false);
                    }
                });
            }
            for (auto& thread : pool) thread.join();
            for (const auto& scratch : scratches) {
                lightmap_max = std::max(lightmap_max, scratch.max);
                lightmap_sum += scratch.sum;
                luxel_total += scratch.luxels;
                lightmap_faces += scratch.faces;
            }
            });
        }
    }
    lap("lightmap_fill");
    const float atlas_width_f = static_cast<float>(std::max(lightmap_atlas_.width, 1));
    const float atlas_height_f = static_cast<float>(std::max(lightmap_atlas_.height, 1));
    std::size_t displacement_count = 0;
    std::size_t displacement_triangles = 0;
    std::size_t displacement_failures = 0;

    entities_task.get();
    lap("entities");
    // Brush triangles are retained in local space for recorded entity poses.
    std::size_t finished_begin = 0;
    std::size_t finished_job = 0;
    auto finish_job = [&]() {
        const auto& transform = job_transforms[finished_job];
        if (finished_job != 0) {
            auto& brush = brush_models_[finished_job - 1];
            for (std::size_t index = finished_begin; index < world_triangles_.size(); ++index) {
                auto& triangle = world_triangles_[index];
                if (sky_floor_z_ != std::numeric_limits<float>::max()) {
                    const float z = transform.rotation[2][0] * triangle.a.x
                        + transform.rotation[2][1] * triangle.a.y
                        + transform.rotation[2][2] * triangle.a.z + transform.origin[2];
                    if (z >= sky_floor_z_) triangle.sky_3d = true;
                }
                brush.triangles.push_back(std::move(triangle));
            }
            world_triangles_.resize(finished_begin);
            entity_stats_.brush_triangles += brush.triangles.size();
        }
        finished_begin = world_triangles_.size();
    };
    // Overlays (signs, markings and stains the map lays over its walls and floors) name the
    // faces they cover, so each world face's triangles are kept to cut them out of.
    const auto overlay_bytes = read_lump(file, OverlayLump);
    std::unordered_map<int32_t, std::vector<std::size_t>> overlay_faces;
    for (std::size_t at = 0; at + OverlaySize <= overlay_bytes.size(); at += OverlaySize) {
        const int count = std::min(read_value<std::uint16_t>(overlay_bytes, at + 6) & 0x3FFF, 64);
        for (int index = 0; index < count; ++index)
            overlay_faces[read_value<int32_t>(overlay_bytes, at + 8 + index * 4)].push_back(at);
    }
    std::vector<Triangle> overlay_triangles;
    const auto add_overlays = [&](int32_t face_index, std::size_t first) {
        const auto found = overlay_faces.find(face_index);
        if (found == overlay_faces.end()) return;
        for (const std::size_t at : found->second) {
            const auto real = [&](std::size_t offset) { return read_value<float>(overlay_bytes, at + offset); };
            const int texinfo = read_value<std::int16_t>(overlay_bytes, at + 4);
            if (texinfo < 0 || static_cast<std::size_t>(texinfo) >= texinfo_texdata.size()) continue;
            const auto texdata = texinfo_texdata[texinfo];
            if (texdata < 0 || static_cast<std::size_t>(texdata) >= texdata_names.size()) continue;
            const auto name = texdata_names[texdata];
            if (name < 0 || static_cast<std::size_t>(name) >= texture_names.size()) continue;
            const Vec3 origin{real(328), real(332), real(336)};
            const Vec3 normal{real(340), real(344), real(348)};
            // The outline's unused third coordinates hold the overlay's own axes.
            const Vec3 u{real(288), real(300), real(312)};
            const float flip = real(324) == 1.0f ? -1.0f : 1.0f;
            const Vec3 v{(normal.y * u.z - normal.z * u.y) * flip, (normal.z * u.x - normal.x * u.z) * flip,
                         (normal.x * u.y - normal.y * u.x) * flip};
            Vec3 corner[4];
            for (int index = 0; index < 4; ++index) {
                const float x = real(280 + index * 12), y = real(284 + index * 12);
                corner[index] = {origin.x + u.x * x + v.x * y, origin.y + u.y * x + v.y * y,
                                 origin.z + u.z * x + v.z * y};
            }
            const float corner_uv[4][2]{{real(264), real(272)}, {real(264), real(276)},
                                        {real(268), real(276)}, {real(268), real(272)}};
            const float size[2]{static_cast<float>(std::max(texdata_widths[texdata], 1)),
                                static_cast<float>(std::max(texdata_heights[texdata], 1))};
            const int order = read_value<std::uint16_t>(overlay_bytes, at + 6) >> 14;
            for (std::size_t index = first; index < world_triangles_.size(); ++index)
                append_overlay(world_triangles_[index], corner, corner_uv, normal,
                               0.1f + 0.05f * static_cast<float>(order), texture_names[name], size,
                               overlay_triangles);
        }
    };
    int32_t overlay_face = -1;
    std::size_t overlay_first = 0;
    for (const auto& job : jobs) {
        if (overlay_face >= 0) add_overlays(overlay_face, overlay_first);
        overlay_face = job.job == 0 ? job.face : -1;
        overlay_first = world_triangles_.size();
        if (job.job != finished_job) {
            finish_job();
            finished_job = job.job;
        }
        const int32_t face_index = job.face;
        const auto face = faces[static_cast<std::size_t>(face_index)];
        if (face.first_edge < 0 || face.edge_count < 3
            || static_cast<std::size_t>(face.first_edge + face.edge_count) > surfedges.size()) {
            continue;
        }

        if (face.texinfo >= 0 && static_cast<std::size_t>(face.texinfo) < texinfo_flags.size()
            && (texinfo_flags[static_cast<std::size_t>(face.texinfo)] & HiddenSurfaceFlags) != 0) {
            ++hidden_faces;
            continue;
        }
        const bool sky_3d = sky_face[static_cast<std::size_t>(face_index)] != 0;
        sky_3d_faces += sky_3d ? 1 : 0;
        std::vector<Vec3> polygon;
        polygon.reserve(static_cast<std::size_t>(face.edge_count));
        for (int16_t edge_offset = 0; edge_offset < face.edge_count; ++edge_offset) {
            const auto surfedge = surfedges[
                static_cast<std::size_t>(face.first_edge + edge_offset)];
            const auto edge_index = static_cast<std::size_t>(
                surfedge < 0 ? -surfedge : surfedge);
            if (edge_index >= edges.size()) {
                polygon.clear();
                break;
            }
            const auto edge = edges[edge_index];
            const auto vertex_index = surfedge >= 0 ? edge.first : edge.second;
            if (vertex_index >= vertices.size()) {
                polygon.clear();
                break;
            }
            polygon.push_back(vertices[vertex_index]);
        }
        std::string material;
        TextureAxes axes{};
        float texture_width = 1.0f;
        float texture_height = 1.0f;
        if (face.texinfo >= 0
            && static_cast<std::size_t>(face.texinfo) < texinfo_texdata.size()) {
            const auto texdata_index = texinfo_texdata[face.texinfo];
            if (texdata_index >= 0
                && static_cast<std::size_t>(texdata_index) < texdata_names.size()) {
                const auto string_index = texdata_names[texdata_index];
                if (string_index >= 0
                    && static_cast<std::size_t>(string_index) < texture_names.size()) {
                    material = texture_names[string_index];
                }
                axes = texture_axes[face.texinfo];
                texture_width = static_cast<float>(
                    std::max(texdata_widths[texdata_index], 1));
                texture_height = static_cast<float>(
                    std::max(texdata_heights[texdata_index], 1));
            }
        }
        auto texture_Av = [&](const Vec3& point) {
            const float A = point.x * axes.A[0]
                + point.y * axes.A[1]
                + point.z * axes.A[2]
                + axes.A[3];
            const float v = point.x * axes.v[0]
                + point.y * axes.v[1]
                + point.z * axes.v[2]
                + axes.v[3];
            return std::array<float, 2>{A / texture_width, v / texture_height};
        };
        const auto& block = blocks[static_cast<std::size_t>(face_index)];
        const bool has_block = block.x >= 0;
        auto lightmap_coordinate = [&](const Vec3& point) {
            const float s = point.x * axes.lightmap_u[0]
                + point.y * axes.lightmap_u[1]
                + point.z * axes.lightmap_u[2]
                + axes.lightmap_u[3] - static_cast<float>(face.lightmap_mins[0]);
            const float t = point.x * axes.lightmap_v[0]
                + point.y * axes.lightmap_v[1]
                + point.z * axes.lightmap_v[2]
                + axes.lightmap_v[3] - static_cast<float>(face.lightmap_mins[1]);
            return std::array<float, 2>{
                (static_cast<float>(block.x) + 0.5f + s) / atlas_width_f,
                (static_cast<float>(block.y) + 0.5f + t) / atlas_height_f};
        };

        // Displacements replace their flat base face with the displaced grid
        // (same construction as gmod-replay/src/bsp/displacement.rs).
        if (face.dispinfo >= 0) {
            const auto disp_index = static_cast<std::size_t>(face.dispinfo);
            const bool valid_info = disp_index < dispinfos.size() && polygon.size() == 4;
            const auto& info = valid_info ? dispinfos[disp_index] : DispInfo{};
            const int side = valid_info && info.power >= 2 && info.power <= 4
                ? (1 << info.power) + 1 : 0;
            if (side == 0 || info.vert_start < 0
                || static_cast<std::size_t>(info.vert_start) + side * side
                    > dispverts.size()) {
                ++displacement_failures;
            } else {
                std::size_t start = 0;
                float best = std::numeric_limits<float>::max();
                for (std::size_t corner = 0; corner < 4; ++corner) {
                    const float dx = polygon[corner].x - info.start_position.x;
                    const float dy = polygon[corner].y - info.start_position.y;
                    const float dz = polygon[corner].z - info.start_position.z;
                    const float distance = dx * dx + dy * dy + dz * dz;
                    if (distance < best) {
                        best = distance;
                        start = corner;
                    }
                }
                const Vec3 corners[4]{
                    polygon[start],
                    polygon[(start + 3) % 4],
                    polygon[(start + 2) % 4],
                    polygon[(start + 1) % 4]};
                std::array<float, 2> corner_Av[4];
                for (int corner = 0; corner < 4; ++corner) {
                    corner_Av[corner] = texture_Av(corners[corner]);
                }
                struct GridVertex {
                    Vec3 position;
                    float uv[2];
                    float alpha;
                    float lightmap[2];
                };
                // Displacements reuse the base face's lightmap block; its
                // coordinates are interpolated across the grid like the texture UVs.
                const bool displacement_lightmap = has_block;
                std::array<float, 2> corner_lightmap[4]{};
                if (has_block) {
                    for (int corner = 0; corner < 4; ++corner) {
                        corner_lightmap[corner] = lightmap_coordinate(corners[corner]);
                    }
                }
                std::vector<GridVertex> grid(static_cast<std::size_t>(side * side));
                for (int y = 0; y < side; ++y) {
                    const float v = static_cast<float>(y) / (side - 1);
                    for (int x = 0; x < side; ++x) {
                        const float A = static_cast<float>(x) / (side - 1);
                        auto bilerp = [&](float p00, float p10, float p11, float p01) {
                            const float a = p00 * (1.0f - A) + p10 * A;
                            const float b = p01 * (1.0f - A) + p11 * A;
                            return a * (1.0f - v) + b * v;
                        };
                        const auto& disp = dispverts[
                            static_cast<std::size_t>(info.vert_start + y * side + x)];
                        auto& out = grid[static_cast<std::size_t>(y * side + x)];
                        out.position = {
                            bilerp(corners[0].x, corners[1].x, corners[2].x, corners[3].x)
                                + disp.vector.x * disp.distance,
                            bilerp(corners[0].y, corners[1].y, corners[2].y, corners[3].y)
                                + disp.vector.y * disp.distance,
                            bilerp(corners[0].z, corners[1].z, corners[2].z, corners[3].z)
                                + disp.vector.z * disp.distance};
                        out.uv[0] = bilerp(corner_Av[0][0], corner_Av[1][0],
                                           corner_Av[2][0], corner_Av[3][0]);
                        out.uv[1] = bilerp(corner_Av[0][1], corner_Av[1][1],
                                           corner_Av[2][1], corner_Av[3][1]);
                        out.alpha = disp.alpha;
                        // vrad lays displacement luxels out as a plain grid over the
                        // block, starting at the displacement's start corner.
                        out.lightmap[0] = (static_cast<float>(block.x) + 0.5f
                            + A * static_cast<float>(block.width - 1)) / atlas_width_f;
                        out.lightmap[1] = (static_cast<float>(block.y) + 0.5f
                            + v * static_cast<float>(block.height - 1)) / atlas_height_f;
                    }
                }
                auto emit = [&](int i0, int i1, int i2) {
                    const auto& a = grid[static_cast<std::size_t>(i0)];
                    const auto& b = grid[static_cast<std::size_t>(i1)];
                    const auto& c = grid[static_cast<std::size_t>(i2)];
                    Triangle triangle{a.position, b.position, c.position, material,
                        {{a.uv[0], a.uv[1]}, {b.uv[0], b.uv[1]}, {c.uv[0], c.uv[1]}},
                        {texture_width, texture_height},
                        {a.alpha, b.alpha, c.alpha}};
                    triangle.sky_3d = sky_3d;
                    if (displacement_lightmap) {
                        const GridVertex* corners_lm[3]{&a, &b, &c};
                        for (int corner = 0; corner < 3; ++corner) {
                            triangle.lightmap_uv[corner][0] = corners_lm[corner]->lightmap[0];
                            triangle.lightmap_uv[corner][1] = corners_lm[corner]->lightmap[1];
                        }
                    }
                    world_triangles_.push_back(std::move(triangle));
                    ++displacement_triangles;
                };
                for (int y = 0; y + 1 < side; ++y) {
                    for (int x = 0; x + 1 < side; ++x) {
                        const int i00 = y * side + x;
                        const int i10 = i00 + 1;
                        const int i01 = (y + 1) * side + x;
                        const int i11 = i01 + 1;
                        if ((x + y) % 2 == 0) {
                            emit(i00, i10, i11);
                            emit(i00, i11, i01);
                        } else {
                            emit(i00, i10, i01);
                            emit(i10, i11, i01);
                        }
                    }
                }
                ++displacement_count;
                continue;
            }
        }

        for (std::size_t index = 1; index + 1 < polygon.size(); ++index) {
            const auto Av_a = texture_Av(polygon[0]);
            const auto Av_b = texture_Av(polygon[index]);
            const auto Av_c = texture_Av(polygon[index + 1]);
            Triangle triangle{
                polygon[0], polygon[index], polygon[index + 1], material,
                {{Av_a[0], Av_a[1]}, {Av_b[0], Av_b[1]}, {Av_c[0], Av_c[1]}},
                {texture_width, texture_height}};
            triangle.sky_3d = sky_3d;
            if (has_block) {
                const Vec3* points[3]{&polygon[0], &polygon[index], &polygon[index + 1]};
                for (int corner = 0; corner < 3; ++corner) {
                    const auto coordinate = lightmap_coordinate(*points[corner]);
                    triangle.lightmap_uv[corner][0] = coordinate[0];
                    triangle.lightmap_uv[corner][1] = coordinate[1];
                }
            }
            world_triangles_.push_back(std::move(triangle));
        }
    }

    if (overlay_face >= 0) add_overlays(overlay_face, overlay_first);
    finish_job();
    std::cout << "MAP_OVERLAYS count=" << overlay_bytes.size() / OverlaySize
              << " triangles=" << overlay_triangles.size() << "\n";
    world_triangles_.insert(world_triangles_.end(), std::make_move_iterator(overlay_triangles.begin()),
                            std::make_move_iterator(overlay_triangles.end()));
    lap("triangles");
    if (lightmap_fill.valid()) lightmap_fill.get();
    lap("lightmap_join");

    std::size_t triangle_count = world_triangles_.size();
    std::set<std::string> materials;
    const std::string* last_material = nullptr;  // triangles come in runs of one material
    const auto note_material = [&](const std::string& material) {
        if (material.empty() || (last_material && *last_material == material)) return;
        materials.insert(material);
        last_material = &material;
    };
    for (const auto& triangle : world_triangles_) note_material(triangle.material);
    for (const auto& brush : brush_models_) {
        triangle_count += brush.triangles.size();
        for (const auto& triangle : brush.triangles) note_material(triangle.material);
    }
    lap("summary");
    std::cout << "BSP_PROFILE" << profile << "\n";
    return {
        version,
        vertices.size(),
        edges.size(),
        surfedges.size(),
        faces.size(),
        static_cast<std::size_t>(world_face_count),
        triangle_count,
        materials.size(),
        displacement_count,
        displacement_triangles,
        displacement_failures,
        lightmap_faces,
        lightmap_failures,
        lightmap_max,
        luxel_total > 0 ? static_cast<float>(lightmap_sum / static_cast<double>(luxel_total)) : 0.0f,
        sky_3d_faces,
        hidden_faces
    };
}

const std::optional<SkyCamera>& BspReader::sky_camera() const noexcept {
    return sky_camera_;
}

const std::optional<SkyPaint>& BspReader::sky_paint() const noexcept {
    return sky_paint_;
}

AudioScene BspReader::audio_scene() const {
    const auto bsp = BspFile::open(path_);
    const BspFile& file = *bsp;
    const auto& header = file.header();
    const auto entity_bytes = read_lump(file, EntityLump);
    const auto model_bytes = read_lump(file, ModelLump);
    const std::string text(
        reinterpret_cast<const char*>(entity_bytes.data()), entity_bytes.size());

    auto lower = [](std::string value) {
        std::transform(value.begin(), value.end(), value.begin(),
            [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
        return value;
    };
    auto parse_vector = [](const std::string& value, Vec3& output) {
        float parsed[3]{};
        read_vector3(value, parsed);
        output = {parsed[0], parsed[1], parsed[2]};
    };
    // Every key/value pair of an entity, keys lower-cased.
    std::vector<std::map<std::string, std::string>> entities;
    for (std::size_t cursor = 0; cursor < text.size();) {
        const auto begin = text.find('{', cursor);
        const auto end = begin == std::string::npos ? begin : text.find('}', begin + 1);
        if (end == std::string::npos) {
            break;
        }
        cursor = end + 1;
        std::map<std::string, std::string> pairs;
        std::size_t at = begin + 1;
        while (true) {
            const auto key_open = text.find('"', at);
            if (key_open == std::string::npos || key_open > end) break;
            const auto key_close = text.find('"', key_open + 1);
            const auto value_open = text.find('"', key_close + 1);
            const auto value_close = text.find('"', value_open + 1);
            if (value_close == std::string::npos || value_close > end) break;
            pairs[lower(text.substr(key_open + 1, key_close - key_open - 1))] =
                text.substr(value_open + 1, value_close - value_open - 1);
            at = value_close + 1;
        }
        entities.push_back(std::move(pairs));
    }
    auto get = [](const std::map<std::string, std::string>& pairs, const char* key) {
        const auto found = pairs.find(key);
        return found == pairs.end() ? std::string{} : found->second;
    };
    auto number = [](const std::string& value, float fallback) {
        return value.empty() ? fallback : static_cast<float>(std::atof(value.c_str()));
    };

    std::map<std::string, Vec3> named_origins;
    for (const auto& entity : entities) {
        const auto name = lower(get(entity, "targetname"));
        if (!name.empty() && entity.contains("origin")) {
            Vec3 origin{};
            parse_vector(get(entity, "origin"), origin);
            named_origins.emplace(name, origin);
        }
    }

    AudioScene scene;
    for (const auto& entity : entities) {
        const auto classname = get(entity, "classname");
        if (classname == "ambient_generic" && !get(entity, "message").empty()) {
            AmbientEmitter emitter;
            emitter.sound = get(entity, "message");
            parse_vector(get(entity, "origin"), emitter.origin);
            emitter.radius = number(get(entity, "radius"), 0.0f);
            emitter.flags = static_cast<int>(number(get(entity, "spawnflags"), 0.0f));
            emitter.volume = std::clamp(number(get(entity, "health"), 10.0f) / 10.0f, 0.0f, 1.0f);
            emitter.pitch = number(get(entity, "pitch"), 100.0f);
            scene.ambient.push_back(std::move(emitter));
        } else if (classname == "env_soundscape_triggerable"
                   && get(entity, "startdisabled") != "1") {
            SoundscapeEntity soundscape;
            soundscape.targetname = lower(get(entity, "targetname"));
            soundscape.soundscape = get(entity, "soundscape");
            parse_vector(get(entity, "origin"), soundscape.origin);
            for (int index = 0; index < 8; ++index) {
                const auto target = lower(get(entity, ("position" + std::to_string(index)).c_str()));
                const auto found = named_origins.find(target);
                if (!target.empty() && found != named_origins.end()) {
                    soundscape.positions.emplace_back(index, found->second);
                }
            }
            scene.soundscapes.push_back(std::move(soundscape));
        } else if (classname == "trigger_soundscape") {
            const auto model = get(entity, "model");
            if (model.size() < 2 || model[0] != '*') {
                continue;
            }
            const auto index = static_cast<std::size_t>(std::atoi(model.c_str() + 1));
            if ((index + 1) * 48 > model_bytes.size()) {
                continue;
            }
            SoundscapeVolume volume;
            volume.target = lower(get(entity, "soundscape"));
            // Brush models with an origin key are stored relative to it.
            Vec3 shift{};
            parse_vector(get(entity, "origin"), shift);
            volume.mins = {read_value<float>(model_bytes, index * 48) + shift.x,
                           read_value<float>(model_bytes, index * 48 + 4) + shift.y,
                           read_value<float>(model_bytes, index * 48 + 8) + shift.z};
            volume.maxs = {read_value<float>(model_bytes, index * 48 + 12) + shift.x,
                           read_value<float>(model_bytes, index * 48 + 16) + shift.y,
                           read_value<float>(model_bytes, index * 48 + 20) + shift.z};
            scene.volumes.push_back(std::move(volume));
        }
    }
    return scene;
}

const std::vector<EntityModel>& BspReader::entity_models() const noexcept {
    return entity_models_;
}

const std::vector<BrushModel>& BspReader::brush_models() const noexcept {
    return brush_models_;
}

const EntityStats& BspReader::entity_stats() const noexcept {
    return entity_stats_;
}

const std::optional<SunLight>& BspReader::sun_light() const noexcept {
    return sun_light_;
}

const LightmapAtlas& BspReader::lightmap_atlas() const noexcept {
    return lightmap_atlas_;
}

LightmapAtlas BspReader::release_lightmap_atlas() noexcept {
    return std::move(lightmap_atlas_);
}

std::vector<LightmapPatch> lightmap_patches(const StyledLightmaps& data,
    const LightStyleWeights& before, const LightStyleWeights& after) {
    std::vector<LightmapPatch> result;
    for (const auto& block : data.blocks) {
        if (std::none_of(block.styles.begin(),block.styles.end(),
            [&](int style) { return before[style] != after[style]; })) continue;
        LightmapPatch patch{block.x-1,block.y-1,block.width+2,block.height+2,{}};
        patch.texels.resize(static_cast<std::size_t>(patch.width)*patch.height);
        for (int y=0; y<patch.height; ++y) for (int x=0; x<patch.width; ++x) {
            const auto luxel = (std::clamp(y-1,0,block.height-1)*block.width
                + std::clamp(x-1,0,block.width-1))*3;
            float rgb[3]{};
            for (std::size_t slot=0; slot<block.styles.size(); ++slot)
                for (int c=0; c<3; ++c) rgb[c] += block.samples[slot][luxel+c]*after[block.styles[slot]];
            patch.texels[y*patch.width+x] = encode_rgb9e5(rgb[0],rgb[1],rgb[2]);
        }
        result.push_back(std::move(patch));
    }
    return result;
}

struct BspProbe::Impl {
    BspTree tree_;
    // The map's point and spot lights. The ambient samples hold only the light that bounces:
    // the game adds the light that falls straight from each lamp when it lights a model, and
    // so does a sample here.
    struct DirectLight {
        Vec3 origin{};
        float intensity[3]{};
        float normal[3]{};
        int type = 0, style = 0;
        float inner = 0, outer = 0, exponent = 0, constant = 0, linear = 0, quadratic = 0;
        float reach = 0;  // beyond this its light is too faint to count
    };
    struct DirectCube {
        float base[18]{};  // the lamps that are always on
        std::vector<std::pair<int, std::array<float, 18>>> styled;  // those that can be switched, by style
    };
    static constexpr float DirectCell = 512.0f;
    std::vector<DirectLight> direct_lights_;
    std::unordered_map<std::uint64_t, std::vector<std::uint32_t>> direct_grid_;  // lights by x, y cell
    mutable std::unordered_map<std::uint64_t, DirectCube> direct_cache_;        // by place, 16 units apart
    mutable std::mutex direct_mutex_;
    mutable LightStyleWeights light_styles_ = [] { LightStyleWeights all; all.fill(1.0f); return all; }();

    static std::uint64_t grid_key(float x, float y) {
        const auto cell = [](float value) {
            return static_cast<std::uint64_t>(static_cast<std::uint32_t>(static_cast<std::int32_t>(std::floor(value / DirectCell))));
        };
        return cell(x) << 32 | cell(y);
    }

    void load_direct(const std::vector<std::uint8_t>& lights) {
        constexpr float Least = 0.003f;
        for (std::size_t o = 0; o + WorldLightSize <= lights.size(); o += WorldLightSize) {
            const int type = read_value<int32_t>(lights, o + 40), style = read_value<int32_t>(lights, o + 44);
            if (type == 5 && style == 0) {
                // The sky's own light, which a look that ends on the sky brings back.
                for (int c = 0; c < 3; ++c) sky_ambient_[c] = read_value<float>(lights, o + 12 + c * 4);
                has_sky_ambient_ = true;
            }
            // Point lights and spotlights, whatever their style: a switched one is weighed by
            // how lit its style is when a sample is taken.
            if ((type != 1 && type != 2) || style < 0 || style > 255) continue;
            DirectLight light;
            light.origin = {read_value<float>(lights, o), read_value<float>(lights, o + 4), read_value<float>(lights, o + 8)};
            float peak = 0.0f;
            for (int c = 0; c < 3; ++c) {
                light.intensity[c] = read_value<float>(lights, o + 12 + c * 4);
                light.normal[c] = read_value<float>(lights, o + 24 + c * 4);
                peak = std::max(peak, light.intensity[c]);
            }
            if (!(peak > 0.0f)) continue;
            light.type = type;
            light.style = style;
            light.inner = read_value<float>(lights, o + 48);
            light.outer = read_value<float>(lights, o + 52);
            light.exponent = read_value<float>(lights, o + 56);
            const float radius = read_value<float>(lights, o + 60);
            light.constant = read_value<float>(lights, o + 64);
            light.linear = read_value<float>(lights, o + 68);
            light.quadratic = read_value<float>(lights, o + 72);
            const float want = peak / Least;
            float reach = 2048.0f;
            if (light.quadratic > 0.0f)
                reach = (-light.linear + std::sqrt(light.linear * light.linear
                    + 4.0f * light.quadratic * std::max(want - light.constant, 0.0f))) / (2.0f * light.quadratic);
            else if (light.linear > 0.0f) reach = (want - light.constant) / light.linear;
            reach = std::clamp(reach, 32.0f, 2048.0f);
            if (radius > 0.0f) reach = std::min(reach, radius);
            light.reach = reach;
            const auto index = static_cast<std::uint32_t>(direct_lights_.size());
            direct_lights_.push_back(light);
            for (float x = light.origin.x - reach; x < light.origin.x + reach + DirectCell; x += DirectCell)
                for (float y = light.origin.y - reach; y < light.origin.y + reach + DirectCell; y += DirectCell)
                    direct_grid_[grid_key(std::min(x, light.origin.x + reach), std::min(y, light.origin.y + reach))]
                        .push_back(index);
        }
        for (auto& [key, cell] : direct_grid_) {
            std::sort(cell.begin(), cell.end());
            cell.erase(std::unique(cell.begin(), cell.end()), cell.end());
        }
    }

    // The light every lamp in sight throws on a point, as a cube: on each of its six sides
    // by how squarely the side faces the lamp (the engine's AddWorldLightToAmbientCube).
    // `least`: no lamp is counted as nearer than this (a big prop lit at its middle has most
    // of itself further from a lamp that hangs just over that middle).
    DirectCube direct_at(const Vec3& at, float least = 0.0f) const {
        DirectCube cube;
        const auto cell = direct_grid_.find(grid_key(at.x, at.y));
        if (cell == direct_grid_.end()) return cube;
        for (const auto index : cell->second) {
            const auto& light = direct_lights_[index];
            float direction[3]{light.origin.x - at.x, light.origin.y - at.y, light.origin.z - at.z};
            const float squared = direction[0] * direction[0] + direction[1] * direction[1] + direction[2] * direction[2];
            if (squared < 0.01f || squared > light.reach * light.reach) continue;
            const float distance = std::sqrt(squared);
            for (auto& value : direction) value /= distance;
            const float away = std::max(distance, least);
            float ratio = 1.0f / std::max(0.0001f, light.constant + light.linear * away + light.quadratic * away * away);
            if (light.type == 2) {
                float dot = 0.0f;
                for (int c = 0; c < 3; ++c) dot -= direction[c] * light.normal[c];
                if (dot <= light.outer) continue;
                if (dot < light.inner && light.inner > light.outer) {
                    const float ramp = (dot - light.outer) / (light.inner - light.outer);
                    ratio *= light.exponent == 0.0f || light.exponent == 1.0f ? ramp : std::pow(ramp, light.exponent);
                }
            }
            if (ratio * std::max({light.intensity[0], light.intensity[1], light.intensity[2]}) < 0.002f
                || !tree_.clear_segment(at, light.origin)) continue;
            float* into = cube.base;
            if (light.style != 0) {
                auto entry = std::find_if(cube.styled.begin(), cube.styled.end(),
                                          [&](const auto& styled) { return styled.first == light.style; });
                if (entry == cube.styled.end()) {
                    cube.styled.push_back({light.style, {}});
                    entry = std::prev(cube.styled.end());
                }
                into = entry->second.data();
            }
            for (int face = 0; face < 6; ++face) {
                const float weight = std::max(0.0f, direction[face / 2] * (face % 2 ? -1.0f : 1.0f));
                for (int c = 0; c < 3; ++c) into[face * 3 + c] += weight * ratio * light.intensity[c];
            }
        }
        return cube;
    }

    // The lamps' light at a place, remembered for every 16 units.
    DirectCube direct_cached(const Vec3& at) const {
        const auto part = [](float value) {
            return static_cast<std::uint64_t>(static_cast<std::int64_t>(std::floor(value / 16.0f)) + (1 << 20)) & 0x1FFFFF;
        };
        const std::uint64_t key = part(at.x) << 42 | part(at.y) << 21 | part(at.z);
        {
            const std::lock_guard lock(direct_mutex_);
            if (const auto found = direct_cache_.find(key); found != direct_cache_.end()) return found->second;
        }
        DirectCube direct = direct_at(at);
        const std::lock_guard lock(direct_mutex_);
        direct_cache_.emplace(key, direct);
        return direct;
    }

    // Whether a lamp that can be switched or that flickers reaches a place, lit or not.
    bool switched_lamps_reach(const Vec3& at) const {
        return !direct_lights_.empty() && !direct_cached(at).styled.empty();
    }

    // Adds the lamps' own light. With `switched`, the lamps that have a style are left out of
    // the cube and handed back apart, each style at full brightness.
    void add_direct(Vec3 at, const Vec3& otherwise, AmbientCube& cube,
                    std::vector<SwitchedLight>* switched = nullptr, float least = 0.0f) const {
        if (direct_lights_.empty()) return;
        const auto solid = [&](const Vec3& point) {
            return (read_value<std::int32_t>(tree_.leaves, tree_.leaf_at(point) * tree_.leaf_size) & 1) != 0;
        };
        // A thing whose middle is in a wall is lit where its light was looked up.
        if (solid(at)) {
            at = otherwise;
            if (solid(at)) return;
        }
        const DirectCube direct = least > 0.0f ? direct_at(at, least) : direct_cached(at);
        for (int face = 0; face < 6; ++face)
            for (int c = 0; c < 3; ++c) cube.color[face][c] += direct.base[face * 3 + c];
        for (const auto& [style, light] : direct.styled) {
            if (switched) {
                SwitchedLight apart;
                apart.style = style;
                for (int face = 0; face < 6; ++face)
                    for (int c = 0; c < 3; ++c) apart.color[face][c] = light[static_cast<std::size_t>(face * 3 + c)];
                switched->push_back(apart);
                continue;
            }
            const float lit = light_styles_[static_cast<std::size_t>(style)];
            if (!(lit > 0.0f)) continue;
            for (int face = 0; face < 6; ++face)
                for (int c = 0; c < 3; ++c) cube.color[face][c] += lit * light[static_cast<std::size_t>(face * 3 + c)];
        }
    }

    std::vector<std::uint8_t> ambient_index_;
    std::vector<std::uint8_t> ambient_samples_;
    // Each leaf's first sample. The index lump keeps it in sixteen bits, and a large map has
    // more samples than that, so there the number has wrapped round and names some other
    // leaf's samples. The samples lie in leaf order: a leaf's first one is the count of those
    // before it.
    std::vector<std::uint32_t> ambient_first_;
    void number_ambient_samples(std::size_t sample_count) {
        const std::size_t leaves = ambient_index_.size() / 4;
        ambient_first_.assign(leaves, 0);
        std::uint32_t before = 0;
        bool in_order = true;
        for (std::size_t leaf = 0; leaf < leaves; ++leaf) {
            const auto count = read_value<std::uint16_t>(ambient_index_, leaf * 4);
            if (count == 0) continue;
            in_order = in_order && (before & 0xFFFFu) == read_value<std::uint16_t>(ambient_index_, leaf * 4 + 2);
            ambient_first_[leaf] = before;
            before += count;
        }
        if (in_order && before == sample_count) return;
        // Not laid out that way: the lump's own numbers are all there is.
        for (std::size_t leaf = 0; leaf < leaves; ++leaf)
            ambient_first_[leaf] = read_value<std::uint16_t>(ambient_index_, leaf * 4 + 2);
    }
    std::vector<std::uint8_t> visibility_;
    std::vector<bool> sky_clusters;
    float sky_floor_z = std::numeric_limits<float>::max();
    float visibility_radius = 0.0f;
    // Six numbers a cluster: the low and high corners of the box around its leaves.
    std::vector<float> cluster_bounds;

    // A static prop's bounced light. The game does not read the leaf's baked samples for a
    // prop that never moves: it looks 162 ways from the prop and takes, from the surface each
    // look ends on, that surface's own light times how much its material reflects
    // (r_radiosity 4). A leaf's nearest sample can sit far from the prop, in quite other light.
    struct BounceFace {
        float s[4]{}, t[4]{};      // lightmap axes, already less the face's lowest luxel
        float width = 0, height = 0;
        float color[3]{};
        bool lit = false;
        bool sky = false;          // a sky face, with the box around its corners
        float low[3]{}, high[3]{};
    };
    std::vector<BounceFace> bounce_faces_;
    bool bounce_lit_ = false;  // the lit faces were read too, not only the sky's
    float sky_ambient_[3]{};
    bool has_sky_ambient_ = false;
    float to_sun_[3]{};        // unit vector towards the sun
    bool has_sun_ = false;

    // Whether the sun's direct light reaches `at`: a look from it towards the sun ends on the
    // sky. Where the map's sun or sky faces are unknown, the leaf's own word is kept.
    bool sun_reaches(const Vec3& at) const {
        if (!has_sun_ || bounce_faces_.empty()) return true;
        constexpr float Reach = 60000.0f;  // further than a map is wide
        const float* color = nullptr;
        return bounce_ray(0, at, {at.x + to_sun_[0] * Reach, at.y + to_sun_[1] * Reach, at.z + to_sun_[2] * Reach},
                          color) == 3;
    }

    void load_bounce(const std::vector<std::uint8_t>& faces, const std::vector<std::uint8_t>& texinfo,
                     const std::vector<std::uint8_t>& texdata, const std::vector<std::uint8_t>& lighting,
                     const std::vector<std::array<float, 3>>& reflectivity,
                     const std::vector<std::uint8_t>& surfedges, const std::vector<std::uint8_t>& edges,
                     const std::vector<std::uint8_t>& vertices, bool with_light) {
        constexpr std::size_t FaceSize = 56, TexinfoSize = 72, TexdataSize = 32;
        bounce_lit_ = with_light;
        constexpr int Unlit = 0x2 | 0x4 | 0x10 | 0x80 | 0x100 | 0x200;  // sky, see-through, never drawn
        bounce_faces_.assign(faces.size() / FaceSize, {});
        for (std::size_t index = 0; index < bounce_faces_.size(); ++index) {
            const std::size_t face = index * FaceSize;
            const int info = read_value<std::int16_t>(faces, face + 10);
            const int offset = read_value<std::int32_t>(faces, face + 20);
            if (read_value<std::int16_t>(faces, face + 12) < 0 && info >= 0
                && (static_cast<std::size_t>(info) + 1) * TexinfoSize <= texinfo.size()
                && (read_value<std::int32_t>(texinfo, static_cast<std::size_t>(info) * TexinfoSize + 64) & (0x2 | 0x4))) {
                // Sky: remembered by the box around its corners.
                auto& sky = bounce_faces_[index];
                const int first = read_value<std::int32_t>(faces, face + 4);
                const int count = read_value<std::int16_t>(faces, face + 8);
                bool whole = count >= 3 && first >= 0;
                for (int corner = 0; whole && corner < count; ++corner) {
                    const std::size_t at = (static_cast<std::size_t>(first) + static_cast<std::size_t>(corner)) * 4;
                    if (at + 4 > surfedges.size()) { whole = false; break; }
                    const int edge = read_value<std::int32_t>(surfedges, at);
                    const std::size_t pair = static_cast<std::size_t>(edge < 0 ? -edge : edge) * 4 + (edge < 0 ? 2 : 0);
                    if (pair + 2 > edges.size()) { whole = false; break; }
                    const std::size_t vertex = static_cast<std::size_t>(read_value<std::uint16_t>(edges, pair)) * 12;
                    if (vertex + 12 > vertices.size()) { whole = false; break; }
                    for (std::size_t axis = 0; axis < 3; ++axis) {
                        const float value = read_value<float>(vertices, vertex + axis * 4);
                        sky.low[axis] = corner == 0 ? value : std::min(sky.low[axis], value);
                        sky.high[axis] = corner == 0 ? value : std::max(sky.high[axis], value);
                    }
                }
                sky.sky = whole;
                continue;
            }
            if (!with_light) continue;
            if (read_value<std::int16_t>(faces, face + 12) >= 0 || info < 0 || offset < 0
                || (static_cast<std::size_t>(info) + 1) * TexinfoSize > texinfo.size()) continue;
            const std::size_t tex = static_cast<std::size_t>(info) * TexinfoSize;
            if (read_value<std::int32_t>(texinfo, tex + 64) & Unlit) continue;
            const int data = read_value<std::int32_t>(texinfo, tex + 68);
            if (data < 0 || (static_cast<std::size_t>(data) + 1) * TexdataSize > texdata.size()) continue;
            // The face's average colours sit just before its luxels, one for each of its styles;
            // only the light that is always on counts.
            int slot = -1;
            for (int map = 0; map < 4 && faces[face + 16 + map] != 255; ++map)
                if (faces[face + 16 + map] == 0) { slot = map; break; }
            auto& out = bounce_faces_[index];
            if (slot >= 0 && offset >= (slot + 1) * 4
                && static_cast<std::size_t>(offset) <= lighting.size()) {
                const std::size_t average = static_cast<std::size_t>(offset) - static_cast<std::size_t>(slot + 1) * 4;
                const float scale = std::ldexp(1.0f, static_cast<std::int8_t>(lighting[average + 3])) / 255.0f;
                const bool known = static_cast<std::size_t>(data) < reflectivity.size()
                    && reflectivity[static_cast<std::size_t>(data)][0] >= 0.0f;
                for (std::size_t c = 0; c < 3; ++c)
                    out.color[c] = lighting[average + c] * scale
                        * (known ? reflectivity[static_cast<std::size_t>(data)][c]
                            : read_value<float>(texdata, static_cast<std::size_t>(data) * TexdataSize + c * 4));
            }
            for (std::size_t axis = 0; axis < 4; ++axis) {
                out.s[axis] = read_value<float>(texinfo, tex + 32 + axis * 4);
                out.t[axis] = read_value<float>(texinfo, tex + 48 + axis * 4);
            }
            out.s[3] -= static_cast<float>(read_value<std::int32_t>(faces, face + 28));
            out.t[3] -= static_cast<float>(read_value<std::int32_t>(faces, face + 32));
            out.width = static_cast<float>(read_value<std::int32_t>(faces, face + 36));
            out.height = static_cast<float>(read_value<std::int32_t>(faces, face + 40));
            out.lit = true;
        }
    }

    // Follows a ray to the first lit face: 1 with its colour, 3 when it reaches the sky, 2 when
    // it ends in solid without either (terrain, an unlit face), 0 when it runs its length in
    // the open.
    int bounce_ray(int child, Vec3 a, const Vec3& b, const float*& color, std::size_t depth = 0) const {
        while (child >= 0) {
            if (++depth > 512) return 2;
            const auto node = static_cast<std::size_t>(child) * BspTree::NodeSize;
            if (node + BspTree::NodeSize > tree_.nodes.size()) return 2;
            const auto plane = static_cast<std::size_t>(read_value<std::int32_t>(tree_.nodes, node)) * BspTree::PlaneSize;
            if (plane + BspTree::PlaneSize > tree_.planes.size()) return 2;
            const auto distance = [&](const Vec3& p) {
                return p.x * read_value<float>(tree_.planes, plane) + p.y * read_value<float>(tree_.planes, plane + 4)
                    + p.z * read_value<float>(tree_.planes, plane + 8) - read_value<float>(tree_.planes, plane + 12);
            };
            const float da = distance(a), db = distance(b);
            const std::size_t near_side = da < 0 ? 8 : 4, far_side = da < 0 ? 4 : 8;
            if ((da < 0) == (db < 0)) {
                child = read_value<std::int32_t>(tree_.nodes, node + near_side);
                continue;
            }
            const float f = std::clamp(da / (da - db), 0.0f, 1.0f);
            const Vec3 mid{a.x + (b.x - a.x) * f, a.y + (b.y - a.y) * f, a.z + (b.z - a.z) * f};
            if (const int ended = bounce_ray(read_value<std::int32_t>(tree_.nodes, node + near_side), a, mid, color, depth))
                return ended;
            const std::size_t first = read_value<std::uint16_t>(tree_.nodes, node + 24);
            const std::size_t count = read_value<std::uint16_t>(tree_.nodes, node + 26);
            for (std::size_t face = first; face < first + count && face < bounce_faces_.size(); ++face) {
                const auto& lit = bounce_faces_[face];
                if (lit.sky) {
                    constexpr float Slack = 1.0f;
                    if (mid.x >= lit.low[0] - Slack && mid.x <= lit.high[0] + Slack
                        && mid.y >= lit.low[1] - Slack && mid.y <= lit.high[1] + Slack
                        && mid.z >= lit.low[2] - Slack && mid.z <= lit.high[2] + Slack) return 3;
                    continue;
                }
                if (!lit.lit) continue;
                const float s = mid.x * lit.s[0] + mid.y * lit.s[1] + mid.z * lit.s[2] + lit.s[3];
                const float t = mid.x * lit.t[0] + mid.y * lit.t[1] + mid.z * lit.t[2] + lit.t[3];
                if (s < 0 || t < 0 || s > lit.width || t > lit.height) continue;
                color = lit.color;
                return 1;
            }
            child = read_value<std::int32_t>(tree_.nodes, node + far_side);
            a = mid;
        }
        const auto leaf = static_cast<std::size_t>(-1 - child);
        return leaf < tree_.leaf_count() && (read_value<std::int32_t>(tree_.leaves, leaf * tree_.leaf_size) & 1) == 0 ? 0 : 2;
    }

    // Replaces the cube's baked colours with what the surfaces around `at` send back, and the
    // sky's own light where a look ends on the sky, as the game does. A look that finds
    // neither (terrain) keeps the baked colour for its share.
    void bounce_cube(const Vec3& at, AmbientCube& cube) const {
        constexpr int Looks = 162;
        constexpr float Reach = 8000.0f;
        static const std::array<std::array<float, 3>, Looks> directions = [] {
            std::array<std::array<float, 3>, Looks> all{};
            for (int index = 0; index < Looks; ++index) {
                const float z = 1.0f - 2.0f * (static_cast<float>(index) + 0.5f) / Looks;
                const float ring = std::sqrt(std::max(0.0f, 1.0f - z * z));
                const float turn = static_cast<float>(index) * 2.39996323f;
                all[static_cast<std::size_t>(index)] = {ring * std::cos(turn), ring * std::sin(turn), z};
            }
            return all;
        }();
        if ((read_value<std::int32_t>(tree_.leaves, tree_.leaf_at(at) * tree_.leaf_size) & 1) != 0) return;
        float gathered[6][3]{}, baked_share[6]{}, total[6]{};
        for (const auto& look : directions) {
            const float* color = nullptr;
            const int found = bounce_ray(0, at, {at.x + look[0] * Reach, at.y + look[1] * Reach, at.z + look[2] * Reach},
                                         color);
            if (found == 3 && has_sky_ambient_) color = sky_ambient_;
            const bool hit = found == 1 || (found == 3 && has_sky_ambient_);
            for (std::size_t face = 0; face < 6; ++face) {
                const float weight = look[face / 2] * (face % 2 ? -1.0f : 1.0f);
                if (weight <= 0.0f) continue;
                total[face] += weight;
                if (hit) for (std::size_t c = 0; c < 3; ++c) gathered[face][c] += weight * color[c];
                else baked_share[face] += weight;
            }
        }
        for (std::size_t face = 0; face < 6; ++face)
            for (std::size_t c = 0; c < 3; ++c)
                cube.color[face][c] = (gathered[face][c] + baked_share[face] * cube.color[face][c]) / total[face];
    }

    AmbientCube sample(const Vec3& point, const Vec3* lit_at=nullptr, bool surface_bounce=false,
                       std::vector<SwitchedLight>* switched=nullptr, float radius=0.0f) const {
        constexpr std::size_t SampleSize = 28;
        const std::size_t sample_count = ambient_samples_.size() / SampleSize;
        // Props whose origin sits inside solid or an unsampled leaf are probed a
        // little around the origin (favouring up) for the nearest sampled leaf.
        // The later, wider ones are only reached by what the first ones miss: a door raised
        // into its housing has the room it belongs to below it and to either side.
        constexpr float Probes[][3]{
            {0, 0, 0}, {0, 0, 16}, {0, 0, 48}, {32, 0, 16}, {-32, 0, 16}, {0, 32, 16},
            {0, -32, 16}, {0, 0, 96}, {64, 0, 32}, {-64, 0, 32}, {0, 64, 32}, {0, -64, 32},
            {0, 0, -16}, {0, 0, 160},
            {0, 0, -48}, {0, 0, -96}, {48, 0, -48}, {-48, 0, -48}, {0, 48, -48}, {0, -48, -48},
            {48, 0, -112}, {-48, 0, -112}, {0, 48, -112}, {0, -48, -112}, {0, 0, -160},
            {128, 0, 32}, {-128, 0, 32}, {0, 128, 32}, {0, -128, 32}};
        AmbientCube cube;
        {
            const auto origin_leaf = tree_.leaf_at(point);
            const int origin_cluster = tree_.cluster(origin_leaf);
            cube.in_sky_3d = point.z >= sky_floor_z
                || (origin_cluster >= 0
                    && static_cast<std::size_t>(origin_cluster) < sky_clusters.size()
                    && sky_clusters[static_cast<std::size_t>(origin_cluster)]);
        }
        // Samples placed inside geometry are black; prefer a real one nearby and
        // only fall back to a black sample when nothing else exists.
        for (const bool allow_black : {false, true})
        for (const auto& probe : Probes) {
            if (cube.found) {
                break;
            }
            const Vec3 probed{point.x + probe[0], point.y + probe[1], point.z + probe[2]};
            const auto leaf_number = tree_.leaf_at(probed);
            const auto leaf = leaf_number * tree_.leaf_size;
            const auto sample_total = read_value<std::uint16_t>(ambient_index_, leaf_number * 4);
            const std::size_t first_sample = ambient_first_[leaf_number];
            if (sample_total == 0 || static_cast<std::size_t>(first_sample) + sample_total > sample_count) {
                continue;
            }
            float low[3];
            float high[3];
            for (int axis = 0; axis < 3; ++axis) {
                low[axis] = read_value<int16_t>(tree_.leaves, leaf + 8 + axis * 2);
                high[axis] = read_value<int16_t>(tree_.leaves, leaf + 14 + axis * 2);
            }
            const float position[3]{probed.x, probed.y, probed.z};
            float best = std::numeric_limits<float>::max();
            std::size_t best_sample = first_sample;
            bool usable = false;
            const bool leaf_sees_sky =
                (read_value<std::uint16_t>(tree_.leaves, leaf + 6) >> 9 & LeafFlagSky) != 0;
            for (std::size_t sample = first_sample; sample < first_sample + sample_total; ++sample) {
                if (!allow_black) {
                    float peak = 0.0f;
                    for (std::size_t face = 0; face < 6; ++face) {
                        const auto color = sample * SampleSize + face * 4;
                        const auto exponent = static_cast<std::int8_t>(ambient_samples_[color + 3]);
                        for (std::size_t channel = 0; channel < 3; ++channel) {
                            peak = std::max(peak, rgbexp_to_linear(ambient_samples_[color + channel], exponent));
                        }
                    }
                    // A sky-visible leaf cannot really be near black, so such a
                    // sample is a placement artefact like a black one. A room lit only by
                    // lamps the server can switch is black here and still a real place.
                    if (peak < (leaf_sees_sky ? 0.05f : 0.01f)) {
                        float place[3];
                        for (int axis = 0; axis < 3; ++axis)
                            place[axis] = low[axis] + (high[axis] - low[axis])
                                * ambient_samples_[sample * SampleSize + 24 + axis] / 255.0f;
                        if (!switched_lamps_reach({place[0], place[1], place[2]})) continue;
                    }
                }
                usable = true;
                float squared = 0.0f;
                for (int axis = 0; axis < 3; ++axis) {
                    const float fraction = ambient_samples_[sample * SampleSize + 24 + axis] / 255.0f;
                    const float delta = low[axis] + (high[axis] - low[axis]) * fraction - position[axis];
                    squared += delta * delta;
                }
                if (squared < best) {
                    best = squared;
                    best_sample = sample;
                }
            }
            if (!usable) {
                continue;
            }
            cube.found = true;
            cube.sun_visible = (read_value<std::uint16_t>(tree_.leaves, leaf + 6) >> 9 & LeafFlagSky) != 0;
            if (cube.sun_visible) {
                // From the thing itself, or from where its light was found when its middle
                // is in a wall.
                const Vec3 from = lit_at ? *lit_at : point;
                cube.sunlit = sun_reaches(
                    (read_value<std::int32_t>(tree_.leaves, tree_.leaf_at(from) * tree_.leaf_size) & 1) != 0 ? probed : from);
            }
            for (std::size_t face = 0; face < 6; ++face) {
                const auto color = best_sample * SampleSize + face * 4;
                const auto exponent = static_cast<std::int8_t>(ambient_samples_[color + 3]);
                for (std::size_t channel = 0; channel < 3; ++channel) {
                    cube.color[face][channel] =
                        rgbexp_to_linear(ambient_samples_[color + channel], exponent);
                }
            }
            break;
        }
        if (cube.found && surface_bounce && bounce_lit_) bounce_cube(lit_at ? *lit_at : point, cube);
        if (cube.found) add_direct(lit_at ? *lit_at : point, point, cube, switched, radius * 0.5f);
        return cube;
    }
};

BspProbe::BspProbe(std::shared_ptr<const Impl> impl) : impl_(std::move(impl)) {}

AmbientCube BspProbe::sample(const Vec3& point) const {
    return impl_->sample(point);
}

AmbientCube BspProbe::sample(const Vec3& point, const Vec3& lit_at) const {
    return impl_->sample(point, &lit_at);
}

AmbientCube BspProbe::sample_static(const Vec3& point, const Vec3& lit_at,
                                    std::vector<SwitchedLight>* switched, float radius) const {
    return impl_->sample(point, &lit_at, true, switched, radius);
}

void BspProbe::set_light_styles(const LightStyleWeights& weights) const {
    impl_->light_styles_ = weights;
}

LightStyleWeights BspProbe::light_styles() const {
    return impl_->light_styles_;
}

int BspProbe::cluster_at(const Vec3& point) const {
    return impl_->tree_.cluster(impl_->tree_.leaf_at(point));
}

bool BspProbe::sky_cluster(int cluster) const {
    return cluster >= 0 && static_cast<std::size_t>(cluster) < impl_->sky_clusters.size()
        && impl_->sky_clusters[static_cast<std::size_t>(cluster)];
}

bool BspProbe::in_sky_3d(const Vec3& point) const {
    return point.z >= impl_->sky_floor_z || sky_cluster(cluster_at(point));
}

bool BspProbe::visible_clusters(int cluster, std::vector<std::uint8_t>& visible) const {
    const auto& data = impl_->visibility_;
    if (cluster < 0 || data.size() < 4) return false;
    const auto count = static_cast<std::size_t>(std::max(read_value<int32_t>(data, 0), 0));
    if (static_cast<std::size_t>(cluster) >= count || 4 + count * 8 > data.size()) return false;
    visible.assign(count, 0);
    auto at = static_cast<std::size_t>(read_value<int32_t>(data, 4 + static_cast<std::size_t>(cluster) * 8));
    // Run-length packed bits: a zero byte is followed by how many zero bytes it stands for.
    for (std::size_t first = 0; first < count;) {
        if (at >= data.size()) return false;
        const auto packed = data[at++];
        if (packed == 0) {
            if (at >= data.size()) return false;
            first += 8 * static_cast<std::size_t>(data[at++]);
            continue;
        }
        for (std::size_t bit = 0; bit < 8 && first + bit < count; ++bit)
            if ((packed >> bit) & 1) visible[first + bit] = 1;
        first += 8;
    }
    return true;
}

float BspProbe::visibility_radius() const {
    return impl_->visibility_radius;
}

float BspProbe::visible_reach(const Vec3& point, const std::vector<std::uint8_t>& visible) const {
    const auto& bounds = impl_->cluster_bounds;
    const float at[3]{point.x, point.y, point.z};
    float reach2 = 0.0f;
    for (std::size_t cluster = 0; cluster < visible.size() && cluster * 6 + 6 <= bounds.size(); ++cluster) {
        if (!visible[cluster] || bounds[cluster * 6] > bounds[cluster * 6 + 3]) continue;
        float distance2 = 0.0f;
        for (std::size_t axis = 0; axis < 3; ++axis) {
            const float far_side = std::max(std::abs(at[axis] - bounds[cluster * 6 + axis]),
                                            std::abs(at[axis] - bounds[cluster * 6 + 3 + axis]));
            distance2 += far_side * far_side;
        }
        reach2 = std::max(reach2, distance2);
    }
    return std::sqrt(reach2);
}

bool BspProbe::clusters_in_sphere(const Vec3& center, float radius, std::size_t limit,
                                  std::vector<int>& clusters) const {
    const auto& tree = impl_->tree_;
    const std::size_t node_count = tree.nodes.size() / BspTree::NodeSize;
    const std::size_t plane_count = tree.planes.size() / BspTree::PlaneSize;
    clusters.clear();
    std::vector<int32_t> pending{0};
    while (!pending.empty()) {
        const int32_t child = pending.back();
        pending.pop_back();
        if (child < 0) {
            const auto leaf = static_cast<std::size_t>(-1 - child);
            if (leaf >= tree.leaf_count()) continue;
            const int cluster = tree.cluster(leaf);
            if (cluster < 0 || std::find(clusters.begin(), clusters.end(), cluster) != clusters.end()) continue;
            if (clusters.size() >= limit) return false;
            clusters.push_back(cluster);
            continue;
        }
        if (static_cast<std::size_t>(child) >= node_count || pending.size() > node_count) return false;
        const auto node = static_cast<std::size_t>(child) * BspTree::NodeSize;
        const auto plane_number = read_value<int32_t>(tree.nodes, node);
        if (plane_number < 0 || static_cast<std::size_t>(plane_number) >= plane_count) return false;
        const auto plane = static_cast<std::size_t>(plane_number) * BspTree::PlaneSize;
        const float distance = center.x * read_value<float>(tree.planes, plane)
            + center.y * read_value<float>(tree.planes, plane + 4)
            + center.z * read_value<float>(tree.planes, plane + 8)
            - read_value<float>(tree.planes, plane + 12);
        if (distance > -radius) pending.push_back(read_value<int32_t>(tree.nodes, node + 4));
        if (distance < radius) pending.push_back(read_value<int32_t>(tree.nodes, node + 8));
    }
    return true;
}

bool BspProbe::is_solid(const Vec3& point) const {
    const auto leaf = impl_->tree_.leaf_at(point);
    return (read_value<std::int32_t>(impl_->tree_.leaves, leaf * impl_->tree_.leaf_size) & 1) != 0;
}

bool BspProbe::clear_path(const Vec3& from, const Vec3& to) const {
    return impl_->tree_.clear_segment(from, to);
}

bool BspProbe::is_water(const Vec3& point) const {
    const auto leaf = impl_->tree_.leaf_at(point);
    const auto contents = read_value<std::int32_t>(impl_->tree_.leaves, leaf * impl_->tree_.leaf_size);
    return (contents & 0x30) != 0; // Source CONTENTS_WATER | CONTENTS_SLIME
}

BspProbe BspReader::make_probe(bool surface_bounce) const {
    const auto bsp = BspFile::open(path_);
    const BspFile& file = *bsp;
    const auto& header = file.header();
    auto impl = std::make_shared<BspProbe::Impl>();
    impl->tree_ = load_tree(file, header);
    // Both ambient lumps come from the same lighting, or the indices would not line up.
    const bool hdr = prefer_hdr_ && has_hdr_lighting(file)
        && file.lump_location(AmbientIndexHdrLump).second > 0
        && file.lump_location(AmbientLightingHdrLump).second > 0;
    impl->ambient_index_ = read_lump(file, hdr ? AmbientIndexHdrLump : AmbientIndexLump);
    impl->ambient_samples_ = read_lump(file, hdr ? AmbientLightingHdrLump : AmbientLightingLump);
    constexpr std::size_t SampleSize = 28;
    if (impl->ambient_index_.size() % 4 != 0
        || impl->ambient_index_.size() / 4 != impl->tree_.leaf_count()
        || impl->ambient_samples_.size() % SampleSize != 0) {
        throw std::runtime_error("BSP ambient lighting lumps have unexpected sizes.");
    }
    impl->number_ambient_samples(impl->ambient_samples_.size() / SampleSize);
    impl->load_direct(read_lump(file, lit_lump(file, prefer_hdr_ && has_hdr_lighting(file),
        WorldLightHdrLump, WorldLightLump)));
    {
        // The sky's faces are always read, for the sun; the lit ones only for a probe that
        // gathers bounced light.
        const bool lit_hdr = prefer_hdr_ && has_hdr_lighting(file);
        impl->load_bounce(read_lump(file, lit_hdr ? FaceHdrLump : FaceLump), read_lump(file, TexinfoLump),
                          read_lump(file, TexdataLump),
                          surface_bounce ? read_lump(file, lit_hdr ? LightingHdrLump : LightingLump)
                                         : std::vector<std::uint8_t>{},
                          reflectivity_, read_lump(file, SurfedgeLump), read_lump(file, EdgeLump),
                          read_lump(file, VertexLump), surface_bounce);
    }
    if (sun_light_) {
        const float* travels = sun_light_->direction;
        const float length = std::sqrt(travels[0] * travels[0] + travels[1] * travels[1] + travels[2] * travels[2]);
        if (length > 0.0f) {
            for (int axis = 0; axis < 3; ++axis) impl->to_sun_[axis] = -travels[axis] / length;
            impl->has_sun_ = true;
        }
    }
    // The switchable styles start as the map has them.
    if (lightmap_atlas_.styled)
        for (std::size_t style = 32; style < 64; ++style)
            impl->light_styles_[style] = lightmap_atlas_.styled->initial[style];
    impl->visibility_ = read_lump(file, VisibilityLump);
    impl->sky_clusters = sky_clusters_;
    impl->sky_floor_z = sky_floor_z_;
    {
        // Each leaf: contents, cluster, area and flags, then its box as six whole numbers.
        const auto& tree = impl->tree_;
        constexpr int RadialFlag = 4; // compiled with a distance limit on what is seen
        bool radial = false;
        for (std::size_t leaf = 0; leaf < tree.leaf_count(); ++leaf) {
            const auto at = leaf * tree.leaf_size;
            const int cluster = tree.cluster(leaf);
            if (cluster < 0) continue;
            radial = radial || (((read_value<std::uint16_t>(tree.leaves, at + 6) >> 9) & RadialFlag) != 0);
            const auto first = static_cast<std::size_t>(cluster) * 6;
            if (impl->cluster_bounds.size() < first + 6) {
                const auto had = impl->cluster_bounds.size() / 6;
                impl->cluster_bounds.resize(first + 6);
                for (auto fresh = had; fresh * 6 < impl->cluster_bounds.size(); ++fresh) {
                    for (std::size_t axis = 0; axis < 3; ++axis) {
                        impl->cluster_bounds[fresh * 6 + axis] = std::numeric_limits<float>::max();
                        impl->cluster_bounds[fresh * 6 + 3 + axis] = std::numeric_limits<float>::lowest();
                    }
                }
            }
            for (std::size_t axis = 0; axis < 3; ++axis) {
                const auto low = static_cast<float>(read_value<std::int16_t>(tree.leaves, at + 8 + axis * 2));
                const auto high = static_cast<float>(read_value<std::int16_t>(tree.leaves, at + 14 + axis * 2));
                impl->cluster_bounds[first + axis] = std::min(impl->cluster_bounds[first + axis], low);
                impl->cluster_bounds[first + 3 + axis] = std::max(impl->cluster_bounds[first + 3 + axis], high);
            }
        }
        impl->visibility_radius = visibility_radius_ > 0.0f ? visibility_radius_ : radial ? -1.0f : 0.0f;
    }
    return BspProbe(std::move(impl));
}

std::vector<AmbientCube> BspReader::ambient_cubes(const std::vector<Vec3>& points, const std::vector<Vec3>* lit_at,
                                                  std::vector<std::vector<SwitchedLight>>* switched,
                                                  const std::vector<float>* radii) const {
    const auto probe = make_probe(lit_at != nullptr);
    if (switched) switched->assign(points.size(), {});
    // Each prop looks 162 ways for its bounced light, so the props are shared out between
    // a few threads; half the machine's, to leave the rest of it alone.
    std::vector<AmbientCube> result(points.size());
    std::atomic<std::size_t> next{0};
    const auto work = [&] {
        constexpr std::size_t Batch = 64;
        for (;;) {
            const std::size_t begin = next.fetch_add(Batch);
            if (begin >= points.size()) return;
            for (std::size_t index = begin; index < std::min(begin + Batch, points.size()); ++index) {
                result[index] = lit_at && index < lit_at->size() ? probe.sample_static(points[index], (*lit_at)[index], switched ? &(*switched)[index] : nullptr,
                                                                         radii && index < radii->size() ? (*radii)[index] : 0.0f)
                                                                 : probe.sample(points[index]);
            }
        }
    };
    std::vector<std::thread> pool;
    const unsigned helpers = lit_at ? std::clamp(std::thread::hardware_concurrency() / 2, 1u, 6u) - 1 : 0;
    for (unsigned index = 0; index < helpers; ++index) pool.emplace_back(work);
    work();
    for (auto& thread : pool) thread.join();
    return result;
}

const std::vector<Triangle>& BspReader::world_triangles() const noexcept {
    return world_triangles_;
}

std::vector<Triangle> BspReader::release_world_triangles() noexcept {
    return std::move(world_triangles_);
}

std::optional<PlayerSpawnPoint> BspReader::first_player_spawn() const {
    const auto bsp = BspFile::open(path_);
    const BspFile& file = *bsp;
    const auto& header = file.header();
    const auto entities = read_lump(file, EntityLump);
    const std::string text(
        reinterpret_cast<const char*>(entities.data()), entities.size());
    std::optional<PlayerSpawnPoint> fallback;
    std::size_t cursor = 0;
    while (cursor < text.size()) {
        const auto begin = text.find('{', cursor);
        if (begin == std::string::npos) {
            break;
        }
        const auto end = text.find('}', begin + 1);
        if (end == std::string::npos) {
            throw std::runtime_error("BSP entity lump has an unterminated entity.");
        }
        cursor = end + 1;
        const auto entity = text.substr(begin + 1, end - begin - 1);
        const auto classname = entity_value(entity, "classname");
        const bool primary = classname == "info_player_start";
        const bool supported = primary
            || classname == "info_player_deathmatch"
            || classname == "info_player_counterterrorist"
            || classname == "info_player_terrorist"
            || classname == "info_player_combine"
            || classname == "info_player_rebel";
        if (!supported) {
            continue;
        }
        std::istringstream origin_stream(entity_value(entity, "origin"));
        PlayerSpawnPoint spawn{};
        if (!(origin_stream >> spawn.origin.x >> spawn.origin.y >> spawn.origin.z)) {
            continue;
        }
        std::istringstream angles_stream(entity_value(entity, "angles"));
        float pitch = 0.0f;
        float roll = 0.0f;
        if (angles_stream >> pitch >> spawn.yaw_degrees >> roll) {
            (void)pitch;
            (void)roll;
        } else {
            const auto angle = entity_value(entity, "angle");
            if (!angle.empty()) {
                std::istringstream angle_stream(angle);
                angle_stream >> spawn.yaw_degrees;
            }
        }
        if (primary) {
            return spawn;
        }
        if (!fallback) {
            fallback = spawn;
        }
    }
    return fallback;
}

} // namespace gmod::source::bsp
