#pragma once

#include <cstdint>
#include <filesystem>
#include <vector>

namespace gmod::source::model {

struct ModelVertex {
    float position[3]{};
    float normal[3]{};
    float uv[2]{};
    // Skinning: up to three bones in this model's bone order.
    float bone_weight[3]{};
    std::uint8_t bone_id[3]{};
    std::uint8_t bone_count = 0;
};

// The LOD 0 vertex pool, as stored (48 bytes per vertex, fixups applied). Vertices are
// decoded as a mesh references them; most of a model's pool is referenced once.
struct VvdSummary {
    int version = 0;
    int checksum = 0;
    int lod0_vertex_count = 0;
    std::vector<std::uint8_t> pool;

    std::size_t vertex_count() const { return pool.size() / 48; }
    ModelVertex vertex(std::size_t index) const;
};

class VvdReader {
public:
    explicit VvdReader(std::filesystem::path path);
    VvdSummary read() const;

private:
    std::filesystem::path path_;
};

} // namespace gmod::source::model
