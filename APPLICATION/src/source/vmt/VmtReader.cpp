#include "source/vmt/VmtReader.h"

#include "source/Vfs.h"

#include <algorithm>
#include <cctype>
#include <cmath>
#include <fstream>
#include <map>
#include <sstream>
#include <stdexcept>
#include <vector>

namespace gmod::source::vmt {
namespace {

std::string lower(std::string value) {
    std::transform(value.begin(), value.end(), value.begin(), [](unsigned char c) {
        return static_cast<char>(std::tolower(c));
    });
    return value;
}

struct Token {
    std::string text;
    bool quoted = false;
};

// Splits KeyValues text into tokens: quoted strings, bare words and braces.
// Handles // comments and keeps quoted braces as plain strings.
std::vector<Token> tokenize(const std::string& text) {
    std::vector<Token> tokens;
    std::size_t i = 0;
    while (i < text.size()) {
        const char c = text[i];
        if (std::isspace(static_cast<unsigned char>(c))) {
            ++i;
        } else if (c == '/' && i + 1 < text.size() && text[i + 1] == '/') {
            while (i < text.size() && text[i] != '\n') {
                ++i;
            }
        } else if (c == '"') {
            const auto end = text.find('"', i + 1);
            const auto stop = end == std::string::npos ? text.size() : end;
            tokens.push_back({text.substr(i + 1, stop - i - 1), true});
            i = stop + 1;
        } else if (c == '{' || c == '}') {
            tokens.push_back({std::string(1, c), false});
            ++i;
        } else {
            const auto start = i;
            while (i < text.size() && !std::isspace(static_cast<unsigned char>(text[i]))
                && text[i] != '{' && text[i] != '}' && text[i] != '"') {
                ++i;
            }
            tokens.push_back({text.substr(start, i - start), false});
        }
    }
    return tokens;
}

struct Block {
    std::map<std::string, std::string> values;
    std::map<std::string, Block> children;
};

bool is_open(const Token& token) { return !token.quoted && token.text == "{"; }
bool is_close(const Token& token) { return !token.quoted && token.text == "}"; }

// Parses key/value pairs and nested blocks until the matching '}' or end.
Block parse_block(const std::vector<Token>& tokens, std::size_t& pos) {
    Block block;
    while (pos < tokens.size() && !is_close(tokens[pos])) {
        const auto key = lower(tokens[pos].text);
        ++pos;
        if (pos >= tokens.size()) {
            break;
        }
        if (is_open(tokens[pos])) {
            ++pos;
            block.children[key] = parse_block(tokens, pos);
            if (pos < tokens.size() && is_close(tokens[pos])) {
                ++pos;
            }
        } else if (!is_close(tokens[pos])) {
            block.values[key] = tokens[pos].text;
            ++pos;
        }
    }
    return block;
}

std::string value_of(const Block& block, const char* key) {
    const auto found = block.values.find(key);
    return found == block.values.end() ? "" : lower(found->second);
}

bool flag_of(const Block& block, const char* key) {
    const auto value = value_of(block, key);
    return value == "1" || value == "true";
}

// A colour value: "{r g b}" in 0..255 or "[r g b]" in 0..1. False when it is not one.
bool parse_color(const std::string& text, float color[3]) {
    const bool bytes = text.find('{') != std::string::npos;
    std::string numbers;
    for (const char c : text) numbers.push_back(c == '{' || c == '}' || c == '[' || c == ']' ? ' ' : c);
    float parsed[3]{};
    std::size_t pos = 0;
    for (float& value : parsed) {
        try {
            std::size_t used = 0;
            value = std::stof(numbers.substr(pos), &used);
            pos += used;
        } catch (const std::exception&) {
            return false;
        }
    }
    for (int channel = 0; channel < 3; ++channel)
        color[channel] = std::clamp(bytes ? parsed[channel] / 255.0f : parsed[channel], 0.0f, 1.0f);
    return true;
}

// A texture transform, "center .5 .5 scale 1 1 rotate 0 translate 0 0": the texture is scaled
// and turned about its centre, then moved. False when the text names none of the four.
bool parse_transform(const std::string& text, float rows[6]) {
    float center[2]{0.5f, 0.5f}, scale[2]{1.0f, 1.0f}, translate[2]{0.0f, 0.0f}, rotate = 0.0f;
    std::istringstream words(text);
    std::string word;
    bool any = false;
    while (words >> word) {
        float* target = word == "center" ? center : word == "scale" ? scale
            : word == "translate" ? translate : word == "rotate" ? &rotate : nullptr;
        if (!target) continue;
        const int count = word == "rotate" ? 1 : 2;
        for (int index = 0; index < count; ++index) {
            if (!(words >> target[index])) return false;
        }
        any = true;
    }
    if (!any) return false;
    const float angle = rotate * 3.14159265358979f / 180.0f;
    const float c = std::cos(angle), s = std::sin(angle);
    rows[0] = c * scale[0];
    rows[1] = -s * scale[1];
    rows[3] = s * scale[0];
    rows[4] = c * scale[1];
    rows[2] = center[0] + translate[0] - (rows[0] * center[0] + rows[1] * center[1]);
    rows[5] = center[1] + translate[1] - (rows[3] * center[0] + rows[4] * center[1]);
    return true;
}

// Patch "insert"/"replace" blocks override values from the included VMT.
void overlay(Block& target, const Block& source) {
    for (const auto& [key, value] : source.values) {
        target.values[key] = value;
    }
}

} // namespace

VmtReader::VmtReader(std::filesystem::path path)
    : path_(std::move(path)) {}

Material VmtReader::read() const {
    if (!vfs::exists(path_)) {
        throw std::runtime_error("Could not open VMT: " + path_.string());
    }
    const auto bytes = vfs::read(path_);
    const std::string text(bytes.begin(), bytes.end());
    const auto tokens = tokenize(text);
    Material material{};
    if (tokens.size() < 2) {
        return material;
    }
    material.shader = lower(tokens[0].text);
    std::size_t pos = 1;
    if (!is_open(tokens[pos])) {
        return material;
    }
    ++pos;
    auto body = parse_block(tokens, pos);
    if (material.shader == "patch") {
        material.include_path = value_of(body, "include");
        for (const char* section : {"insert", "replace"}) {
            const auto found = body.children.find(section);
            if (found != body.children.end()) {
                overlay(body, found->second);
            }
        }
    }
    // The cubemaps drawn are the high-range ones, so what a file says of reflections for the
    // high-range shader ("LightmappedGeneric_hdr_dx9" { $envmaptint ... }) is what holds.
    for (const char* ending : {"_hdr", "_hdr_dx9"}) {
        const auto found = body.children.find(material.shader + ending);
        if (found == body.children.end()) continue;
        for (const auto& [key, value] : found->second.values) {
            if (key.starts_with("$envmap") || key == "$fresnelreflection") body.values[key] = value;
        }
    }
    material.base_texture = value_of(body, "$basetexture");
    material.model_material = value_of(body, "$modelmaterial");
    const auto decal_scale = value_of(body, "$decalscale");
    if (!decal_scale.empty()) material.decal_scale = std::stof(decal_scale);
    material.base_texture2 = value_of(body, "$basetexture2");
    material.iris = value_of(body, "$iris");
    material.blend_modulate_texture = value_of(body, "$blendmodulatetexture");
    material.normal_map = value_of(body, "$normalmap");
    material.dudv_map = value_of(body, "$dudvmap");
    material.water_above = value_of(body, "$abovewater") != "0";
    material.translucent = flag_of(body, "$translucent");
    material.alpha_test = flag_of(body, "$alphatest");
    const auto reference = value_of(body, "$alphatestreference");
    if (!reference.empty()) {
        try {
            material.alpha_test_reference = std::stof(reference);
        } catch (const std::exception&) {
            material.alpha_test_reference = 0.0f;
        }
    }
    material.additive = flag_of(body, "$additive");
    material.no_cull = flag_of(body, "$nocull");
    material.vehicle_lights = flag_of(body, "$vehiclelights");
    material.surface_prop = value_of(body, "$surfaceprop");
    material.blend_tint_by_base_alpha = flag_of(body, "$blendtintbybasealpha");
    if (const auto proxies = body.children.find("proxies"); proxies != body.children.end()) {
        for (const auto& [name, proxy] : proxies->second.children)
            if (value_of(proxy, "resultvar") == "$color") material.fixed_color = true;
    }
    material.states_translucent = body.values.contains("$translucent");
    material.states_alpha_test = body.values.contains("$alphatest");
    material.states_additive = body.values.contains("$additive");
    material.states_no_cull = body.values.contains("$nocull");
    material.states_blend_tint_by_base_alpha = body.values.contains("$blendtintbybasealpha");
    material.states_color2 = parse_color(value_of(body, "$color2"), material.color2);
    material.states_reflect_tint = parse_color(value_of(body, "$reflecttint"), material.reflect_tint);
    material.states_base_transform =
        parse_transform(value_of(body, "$basetexturetransform"), material.base_transform);
    material.envmap = value_of(body, "$envmap");
    material.envmap_mask = value_of(body, "$envmapmask");
    material.bump_map = value_of(body, "$bumpmap");
    {
        // "[r g b]", "{r g b}" in 0..255, or one number for all three.
        const std::string text = value_of(body, "$envmaptint");
        const bool bytes = text.find('{') != std::string::npos;
        std::string numbers;
        for (const char c : text) numbers.push_back(c == '{' || c == '}' || c == '[' || c == ']' ? ' ' : c);
        float parsed[3]{};
        int count = 0;
        std::size_t pos = 0;
        for (; count < 3; ++count) {
            try {
                std::size_t used = 0;
                parsed[count] = std::stof(numbers.substr(pos), &used);
                pos += used;
            } catch (const std::exception&) {
                break;
            }
        }
        if (count == 1) parsed[1] = parsed[2] = parsed[0];
        if (count == 1 || count == 3) {
            for (int channel = 0; channel < 3; ++channel)
                material.envmap_tint[channel] = std::clamp(bytes ? parsed[channel] / 255.0f : parsed[channel], 0.0f, 4.0f);
            material.states_envmap |= 1u;
        }
    }
    const auto number = [&](const char* key, float& into, unsigned bit) {
        const auto text = value_of(body, key);
        if (text.empty()) return;
        try {
            into = std::stof(text);
            material.states_envmap |= bit;
        } catch (const std::exception&) {
        }
    };
    number("$envmapcontrast", material.envmap_contrast, 2u);
    number("$envmapsaturation", material.envmap_saturation, 4u);
    number("$fresnelreflection", material.fresnel_reflection, 8u);
    if (body.values.contains("$basealphaenvmapmask")) {
        material.base_alpha_envmap_mask = flag_of(body, "$basealphaenvmapmask");
        material.states_envmap |= 16u;
    }
    if (body.values.contains("$normalmapalphaenvmapmask")) {
        material.normal_alpha_envmap_mask = flag_of(body, "$normalmapalphaenvmapmask");
        material.states_envmap |= 32u;
    }
    material.phong = flag_of(body, "$phong");
    {
        const auto numbers = [&](const char* key, float* into, int most) {
            std::string text = value_of(body, key);
            for (char& c : text) if (c == '[' || c == ']' || c == '{' || c == '}') c = ' ';
            float parsed[3]{};
            int count = 0;
            std::size_t pos = 0;
            for (; count < most; ++count) {
                try {
                    std::size_t used = 0;
                    parsed[count] = std::stof(text.substr(pos), &used);
                    pos += used;
                } catch (const std::exception&) {
                    break;
                }
            }
            if (count == 1 && most == 3) parsed[1] = parsed[2] = parsed[0];
            if (count == most || (count == 1 && most == 3)) std::copy(parsed, parsed + most, into);
        };
        numbers("$phongexponent", &material.phong_exponent, 1);
        numbers("$phongboost", &material.phong_boost, 1);
        numbers("$phongfresnelranges", material.phong_ranges, 3);
        numbers("$phongtint", material.phong_tint, 3);
        numbers("$envmapfresnel", &material.envmap_fresnel, 1);
        numbers("$envfix", &material.paint_fix[0], 1);
        numbers("$envbase", &material.paint_fix[1], 1);
        numbers("$phongfix", &material.paint_fix[2], 1);
        material.base_alpha_phong_mask = flag_of(body, "$basemapalphaphongmask");
        material.phong_albedo_tint = flag_of(body, "$phongalbedotint");
        material.phong_exponent_texture = value_of(body, "$phongexponenttexture");
    }
    material.detail = value_of(body, "$detail");
    material.crack_material = value_of(body, "$crackmaterial");
    {
        const auto count = [&](const char* key, float& into) {
            std::string text = value_of(body, key);
            for (char& c : text) if (c == '[' || c == ']') c = ' ';
            try {
                into = std::stof(text);
            } catch (const std::exception&) {
            }
        };
        float mode = 0.0f;
        count("$detailblendmode", mode);
        material.detail_blend_mode = static_cast<int>(mode);
        count("$detailblendfactor", material.detail_blend_factor);
        count("$detailscale", material.detail_scale);
    }
    if (body.values.contains("$ssbump")) {
        material.self_shadowed_bump = flag_of(body, "$ssbump");
        material.states_envmap |= 64u;
    }
    return material;
}

} // namespace gmod::source::vmt
