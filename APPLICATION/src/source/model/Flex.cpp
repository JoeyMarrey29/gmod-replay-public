#include "source/model/Flex.h"

#include <algorithm>
#include <cctype>
#include <cmath>
#include <cstring>
#include <stdexcept>

namespace gmod::source::model {
namespace {

template <typename T>
T value(const std::vector<std::uint8_t>& bytes, std::size_t offset) {
    if (offset > bytes.size() || sizeof(T) > bytes.size() - offset)
        throw std::runtime_error("MDL flex data exceeds file.");
    T result;
    std::memcpy(&result, bytes.data() + offset, sizeof(T));
    return result;
}

std::size_t relative(std::size_t base, std::int32_t offset, std::size_t size) {
    const auto at = static_cast<std::int64_t>(base) + offset;
    if (at < 0 || static_cast<std::uint64_t>(at) > size) throw std::runtime_error("MDL flex offset exceeds file.");
    return static_cast<std::size_t>(at);
}

std::size_t count(std::int32_t value, std::int32_t limit) {
    if (value < 0 || value > limit) throw std::runtime_error("MDL flex count is invalid.");
    return static_cast<std::size_t>(value);
}

std::string lower_string(const std::vector<std::uint8_t>& bytes, std::size_t offset) {
    std::string text;
    while (offset < bytes.size() && bytes[offset] != 0)
        text.push_back(static_cast<char>(std::tolower(bytes[offset++])));
    return text;
}

float half(std::uint16_t bits) {
    const std::uint32_t exponent = (bits >> 10) & 31u;
    const std::uint32_t mantissa = bits & 1023u;
    float result;
    if (exponent == 0) result = std::ldexp(static_cast<float>(mantissa), -24);
    else if (exponent == 31) result = 0.0f;
    else result = std::ldexp(static_cast<float>(mantissa | 1024u), static_cast<int>(exponent) - 25);
    return (bits & 0x8000u) ? -result : result;
}

// studiorender's RampFlexWeight: full inside [target1, target2], easing to nothing at
// target0 and target3.
float ramp(const ModelFlexes::Flex& flex, float w) {
    const float* t = flex.target;
    if (w <= t[0] || w >= t[3]) return 0.0f;
    if (w < t[1]) return (w - t[0]) / (t[1] - t[0]);
    if (w > t[2]) return (t[3] - w) / (t[3] - t[2]);
    return 1.0f;
}

} // namespace

ModelFlexes ModelFlexes::read(const std::vector<std::uint8_t>& mdl) {
    ModelFlexes result;
    const auto size = mdl.size();
    const auto desc_count = count(value<std::int32_t>(mdl, 260), 4096);
    const auto controller_count = count(value<std::int32_t>(mdl, 268), 4096);
    const auto rule_count = count(value<std::int32_t>(mdl, 276), 4096);
    if (desc_count == 0 || controller_count == 0) return result;
    result.desc_count_ = desc_count;

    const auto controllers = relative(0, value<std::int32_t>(mdl, 272), size);
    for (std::size_t index = 0; index < controller_count; ++index) {
        const auto at = controllers + index * 20;
        Controller controller;
        controller.name = lower_string(mdl, relative(at, value<std::int32_t>(mdl, at + 4), size));
        controller.min = value<float>(mdl, at + 12);
        controller.max = value<float>(mdl, at + 16);
        if (!(controller.max >= controller.min)) controller.max = controller.min;
        result.controllers_.push_back(std::move(controller));
    }

    const auto rules = relative(0, value<std::int32_t>(mdl, 280), size);
    for (std::size_t index = 0; index < rule_count; ++index) {
        const auto at = rules + index * 12;
        Rule rule;
        rule.desc = value<std::int32_t>(mdl, at);
        const auto op_count = count(value<std::int32_t>(mdl, at + 4), 65536);
        const auto ops = relative(at, value<std::int32_t>(mdl, at + 8), size);
        for (std::size_t op = 0; op < op_count; ++op) {
            Op entry;
            entry.op = value<std::int32_t>(mdl, ops + op * 8);
            entry.index = value<std::int32_t>(mdl, ops + op * 8 + 4);
            entry.value = value<float>(mdl, ops + op * 8 + 4);
            rule.ops.push_back(entry);
        }
        if (rule.desc >= 0 && static_cast<std::size_t>(rule.desc) < desc_count) result.rules_.push_back(std::move(rule));
    }

    // Every mesh of every model of every bodypart, so a slot does not depend on which
    // bodygroup a player shows.
    const auto bodies = count(value<std::int32_t>(mdl, 232), 4096);
    const auto body_array = relative(0, value<std::int32_t>(mdl, 236), size);
    for (std::size_t body = 0; body < bodies; ++body) {
        const auto part = body_array + body * 16;
        const auto models = count(value<std::int32_t>(mdl, part + 4), 4096);
        const auto model_array = relative(part, value<std::int32_t>(mdl, part + 12), size);
        for (std::size_t model = 0; model < models; ++model) {
            const auto at = model_array + model * 148;
            const auto eyeballs = count(value<std::int32_t>(mdl, at + 100), 64);
            const auto eyeball_array = eyeballs ? relative(at, value<std::int32_t>(mdl, at + 104), size) : 0;
            for (std::size_t eye = 0; eye < eyeballs; ++eye) {
                const auto ball = eyeball_array + eye * 172;
                if (value<std::uint8_t>(mdl, ball + 140) != 0) continue;  // m_bNonFACS
                Eyelid lid;
                const auto valid = [&](int desc) { return desc >= 0 && static_cast<std::size_t>(desc) < desc_count; };
                bool usable = true;
                for (int k = 0; k < 3; ++k) {
                    lid.upper[k] = value<std::int32_t>(mdl, ball + 68 + k * 4);
                    lid.lower[k] = value<std::int32_t>(mdl, ball + 80 + k * 4);
                    lid.upper_target[k] = value<float>(mdl, ball + 92 + k * 4);
                    lid.lower_target[k] = value<float>(mdl, ball + 104 + k * 4);
                    usable = usable && valid(lid.upper[k]) && valid(lid.lower[k]);
                }
                lid.upper_lid = value<std::int32_t>(mdl, ball + 116);
                lid.lower_lid = value<std::int32_t>(mdl, ball + 120);
                if (usable && valid(lid.upper_lid) && valid(lid.lower_lid)) result.eyelids_.push_back(lid);
            }
            const auto meshes = count(value<std::int32_t>(mdl, at + 72), 4096);
            const auto mesh_array = relative(at, value<std::int32_t>(mdl, at + 76), size);
            for (std::size_t mesh = 0; mesh < meshes; ++mesh) {
                const auto md = mesh_array + mesh * 116;
                const auto flex_count = count(value<std::int32_t>(mdl, md + 16), 4096);
                if (flex_count == 0) continue;
                const auto flex_array = relative(md, value<std::int32_t>(mdl, md + 20), size);
                result.first_slot_.emplace(md, static_cast<int>(result.flexes_.size()));
                for (std::size_t index = 0; index < flex_count; ++index) {
                    const auto fb = flex_array + index * 60;
                    Flex flex;
                    flex.desc = value<std::int32_t>(mdl, fb);
                    for (int target = 0; target < 4; ++target)
                        flex.target[target] = value<float>(mdl, fb + 4 + target * 4);
                    flex.vertex_count = static_cast<int>(count(value<std::int32_t>(mdl, fb + 20), 1 << 20));
                    flex.vertices = relative(fb, value<std::int32_t>(mdl, fb + 24), size);
                    flex.pair = value<std::int32_t>(mdl, fb + 28);
                    flex.animation_type = value<std::uint8_t>(mdl, fb + 32);
                    flex.mesh = md;
                    if (flex.desc < 0 || static_cast<std::size_t>(flex.desc) >= desc_count) flex.desc = -1;
                    if (flex.pair < 0 || static_cast<std::size_t>(flex.pair) >= desc_count) flex.pair = 0;
                    result.flexes_.push_back(flex);
                }
            }
        }
    }
    return result;
}

int ModelFlexes::controller(std::string_view name) const {
    for (std::size_t index = 0; index < controllers_.size(); ++index)
        if (controllers_[index].name == name) return static_cast<int>(index);
    return -1;
}

int ModelFlexes::first_slot(std::size_t mesh_offset) const {
    const auto found = first_slot_.find(mesh_offset);
    return found == first_slot_.end() ? -1 : found->second;
}

void ModelFlexes::weights(const std::vector<float>& controller_values, std::vector<float>& slot_weights) const {
    std::vector<float> source(controllers_.size(), 0.0f);
    for (std::size_t index = 0; index < source.size() && index < controller_values.size(); ++index)
        source[index] = std::clamp(controller_values[index], controllers_[index].min, controllers_[index].max);
    const auto fetch = [&](int index) {
        return index >= 0 && static_cast<std::size_t>(index) < source.size() ? source[static_cast<std::size_t>(index)] : 0.0f;
    };
    // CStudioHdr::RunFlexRules: each rule is a little stack program over the controllers
    // and the descriptor weights written before it.
    std::vector<float> desc(desc_count_, 0.0f);
    std::vector<float> stack;
    for (const auto& rule : rules_) {
        stack.clear();
        bool valid = true;
        const auto need = [&](std::size_t n) { if (stack.size() < n) valid = false; return valid; };
        for (const auto& op : rule.ops) {
            switch (op.op) {
            case 1: stack.push_back(op.value); break;  // CONST
            case 2: stack.push_back(fetch(op.index)); break;  // FETCH1: a controller
            case 3:  // FETCH2: an earlier descriptor
                stack.push_back(op.index >= 0 && static_cast<std::size_t>(op.index) < desc.size()
                    ? desc[static_cast<std::size_t>(op.index)] : 0.0f);
                break;
            case 4: case 5: case 6: case 7: case 13: case 14: {
                if (!need(2)) break;
                const float b = stack.back(); stack.pop_back();
                float& a = stack.back();
                if (op.op == 4) a += b;
                else if (op.op == 5) a -= b;
                else if (op.op == 6) a *= b;
                else if (op.op == 7) a = b > 0.0001f ? a / b : 0.0f;
                else if (op.op == 13) a = std::max(a, b);
                else a = std::min(a, b);
                break;
            }
            case 8: if (need(1)) stack.back() = -stack.back(); break;  // NEG
            case 9: if (need(1)) stack.back() = std::exp(stack.back()); break;  // EXP
            case 12: if (need(1)) stack.pop_back(); break;  // COMMA
            case 15: stack.push_back(1.0f - std::clamp(fetch(op.index) + 1.0f, 0.0f, 1.0f)); break;  // 2WAY_0
            case 16: stack.push_back(std::clamp(fetch(op.index), 0.0f, 1.0f)); break;  // 2WAY_1
            case 17: {  // NWAY: a value controller filtered by a ramp of four controllers
                if (!need(1)) break;
                float v = fetch(static_cast<int>(stack.back()));
                const float x = fetch(op.index), y = fetch(op.index + 1), z = fetch(op.index + 2), w = fetch(op.index + 3);
                if (v <= x || v >= w) v = 0.0f;
                else if (v < y) v = y > x ? (v - x) / (y - x) : 1.0f;
                else if (v > z) v = w > z ? (w - v) / (w - z) : 1.0f;
                else v = 1.0f;
                stack.back() = v;
                break;
            }
            case 18: {  // COMBO: the product of the top n
                const auto n = static_cast<std::size_t>(std::max(op.index, 0));
                if (n == 0 || !need(n)) break;
                float product = 1.0f;
                for (std::size_t i = stack.size() - n; i < stack.size(); ++i) product *= stack[i];
                stack.resize(stack.size() - n);
                stack.push_back(product);
                break;
            }
            case 19: {  // DOMINATE: the value below the top n, suppressed by their product
                const auto n = static_cast<std::size_t>(std::max(op.index, 0));
                if (!need(n + 1)) break;
                float product = 1.0f;
                for (std::size_t i = stack.size() - n; i < stack.size(); ++i) product *= stack[i];
                stack.resize(stack.size() - n);
                stack.back() *= 1.0f - product;
                break;
            }
            default: valid = false; break;  // eyelid rules of newer compilers: leave the descriptor at rest
            }
            if (!valid) break;
        }
        if (valid && !stack.empty()) desc[static_cast<std::size_t>(rule.desc)] = stack.back();
    }
    // The lids, looking straight ahead (the eyes are not aimed).
    for (const auto& lid : eyelids_) {
        float upper = 0.0f, lower = 0.0f;
        for (int k = 0; k < 3; ++k) {
            upper += desc[static_cast<std::size_t>(lid.upper[k])] * lid.upper_target[k];
            lower += desc[static_cast<std::size_t>(lid.lower[k])] * lid.lower_target[k];
        }
        desc[static_cast<std::size_t>(lid.upper_lid)] = upper;
        desc[static_cast<std::size_t>(lid.lower_lid)] = lower;
    }
    slot_weights.assign(flexes_.size() * 2, 0.0f);
    for (std::size_t slot = 0; slot < flexes_.size(); ++slot) {
        const auto& flex = flexes_[slot];
        if (flex.desc < 0) continue;
        const float own = ramp(flex, desc[static_cast<std::size_t>(flex.desc)]);
        slot_weights[slot * 2] = own;
        slot_weights[slot * 2 + 1] = flex.pair != 0 ? ramp(flex, desc[static_cast<std::size_t>(flex.pair)]) : own;
    }
}

std::vector<std::vector<FlexVertexDelta>> ModelFlexes::mesh_deltas(
    const std::vector<std::uint8_t>& mdl, std::size_t mesh_offset, std::size_t mesh_vertices) const {
    std::vector<std::vector<FlexVertexDelta>> result;
    const int first = first_slot(mesh_offset);
    if (first < 0) return result;
    result.resize(mesh_vertices);
    for (std::size_t slot = static_cast<std::size_t>(first); slot < flexes_.size() && flexes_[slot].mesh == mesh_offset; ++slot) {
        const auto& flex = flexes_[slot];
        if (flex.desc < 0 || slot > 0xFFFF) continue;
        const std::size_t stride = flex.animation_type == 1 ? 18 : 16;
        for (int index = 0; index < flex.vertex_count; ++index) {
            const auto at = flex.vertices + static_cast<std::size_t>(index) * stride;
            const auto vertex = value<std::uint16_t>(mdl, at);
            if (vertex >= mesh_vertices) continue;
            FlexVertexDelta delta;
            delta.slot = static_cast<std::uint16_t>(slot);
            delta.side = value<std::uint8_t>(mdl, at + 3);
            for (int axis = 0; axis < 3; ++axis) {
                delta.position[axis] = half(value<std::uint16_t>(mdl, at + 4 + axis * 2));
                delta.normal[axis] = half(value<std::uint16_t>(mdl, at + 10 + axis * 2));
            }
            result[vertex].push_back(delta);
        }
    }
    return result;
}

} // namespace gmod::source::model
