#pragma once

#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>
#include <unordered_map>
#include <vector>

namespace gmod::source::model {

// One vertex's share of one flex: how far the vertex moves (bind space) at full weight.
struct FlexVertexDelta {
    std::uint16_t slot = 0;  // the model's flex slot (ModelFlexes::flexes order)
    std::uint8_t side = 0;   // 0 = all the flex's own weight, 255 = all its pair's (stereo flexes)
    float position[3]{};
    float normal[3]{};
};

// A model's facial flexes (studiohdr flex controllers, flex rules and the meshes' vertex
// animations), as the engine drives them: controller values run through the flex rules
// into flex descriptor weights, and each mesh flex ramps its descriptor's weight by its
// four targets (studiorender's RampFlexWeight).
class ModelFlexes {
public:
    struct Controller {
        std::string name;  // lower-case
        float min = 0.0f;
        float max = 1.0f;
    };
    struct Flex {
        int desc = 0;
        int pair = 0;          // 0 = not stereo
        float target[4]{};
        std::size_t mesh = 0;  // offset of the mstudiomesh_t that owns it
        int vertex_count = 0;
        std::size_t vertices = 0;  // offset of its first mstudiovertanim_t
        int animation_type = 0;    // 1 = with wrinkle data (18 bytes a vertex, else 16)
    };

    // Reads the flexes of an MDL already in memory; a model without any reads empty.
    static ModelFlexes read(const std::vector<std::uint8_t>& mdl);

    bool empty() const noexcept { return flexes_.empty(); }
    const std::vector<Controller>& controllers() const noexcept { return controllers_; }
    // Every mesh flex in file order (bodypart, model, mesh): its index is its slot.
    const std::vector<Flex>& flexes() const noexcept { return flexes_; }
    int controller(std::string_view name) const;
    // The first slot of the mesh at `mesh_offset`, -1 when the mesh has no flexes.
    int first_slot(std::size_t mesh_offset) const;

    // Turns controller values (in each controller's own range, clamped to it) into two
    // weights per slot: the ramped weight of the flex's descriptor and of its pair's.
    void weights(const std::vector<float>& controller_values, std::vector<float>& slot_weights) const;

    // The vertex animations of the flexes of the mesh at `mesh_offset`, by the mesh's own
    // vertex index (as the VTX file numbers them).
    std::vector<std::vector<FlexVertexDelta>> mesh_deltas(
        const std::vector<std::uint8_t>& mdl, std::size_t mesh_offset, std::size_t mesh_vertices) const;

private:
    struct Op {
        int op = 0;
        int index = 0;
        float value = 0.0f;
    };
    struct Rule {
        int desc = 0;
        std::vector<Op> ops;
    };
    // A FACS eyeball's lids (studiorender's R_StudioEyelidFACS): each lid's descriptor is
    // set to its lowerer/neutral/raiser rule weights times their targets, so a face at rest
    // sits at the neutral target, where the lid flexes do nothing.
    struct Eyelid {
        int upper[3]{-1, -1, -1};
        float upper_target[3]{};
        int lower[3]{-1, -1, -1};
        float lower_target[3]{};
        int upper_lid = -1;
        int lower_lid = -1;
    };
    std::vector<Eyelid> eyelids_;
    std::vector<Controller> controllers_;
    std::vector<Rule> rules_;
    std::size_t desc_count_ = 0;
    std::vector<Flex> flexes_;
    std::unordered_map<std::size_t, int> first_slot_;
};

} // namespace gmod::source::model
