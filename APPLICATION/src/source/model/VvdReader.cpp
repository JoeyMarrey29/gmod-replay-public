#include "source/model/VvdReader.h"

#include "source/Vfs.h"

#include <cstring>
#include <fstream>
#include <stdexcept>

namespace gmod::source::model {
namespace {

template <typename T>
T read_value(const std::vector<std::uint8_t>& bytes, std::size_t offset) {
    if (offset + sizeof(T) > bytes.size()) {
        throw std::runtime_error("VVD is truncated.");
    }
    T value{};
    std::memcpy(&value, bytes.data() + offset, sizeof(T));
    return value;
}

} // namespace

VvdReader::VvdReader(std::filesystem::path path)
    : path_(std::move(path)) {}

ModelVertex VvdSummary::vertex(std::size_t index) const {
    // Weights, bone ids and count, position, normal, texture coordinates.
    const std::uint8_t* source = pool.data() + index * 48;
    ModelVertex vertex;
    std::memcpy(vertex.bone_weight, source, sizeof(vertex.bone_weight));
    std::memcpy(vertex.bone_id, source + 12, sizeof(vertex.bone_id));
    vertex.bone_count = source[15];
    std::memcpy(vertex.position, source + 16, sizeof(vertex.position));
    std::memcpy(vertex.normal, source + 28, sizeof(vertex.normal));
    std::memcpy(vertex.uv, source + 40, sizeof(vertex.uv));
    return vertex;
}

// Only the header, the fixup table and the LOD 0 vertices are read; the other LODs and the
// tangents, often most of the file, are not.
VvdSummary VvdReader::read() const {
    const auto file_size = vfs::file_size(path_);
    if (!file_size) {
        throw std::runtime_error("Could not open VVD: " + path_.string());
    }
    if (*file_size < 64) {
        throw std::runtime_error("VVD header is incomplete.");
    }
    const auto header = vfs::read_range(path_, 0, 64);

    VvdSummary summary{};
    summary.version = read_value<int32_t>(header, 4);
    summary.checksum = read_value<int32_t>(header, 8);
    summary.lod0_vertex_count = read_value<int32_t>(header, 16);
    const auto vertex_offset = read_value<int32_t>(header, 56);
    constexpr std::size_t vertex_size = 48;
    if (summary.lod0_vertex_count < 0 || vertex_offset < 0) {
        throw std::runtime_error("VVD vertex metadata is invalid.");
    }
    const auto count = static_cast<std::size_t>(summary.lod0_vertex_count);
    if (static_cast<std::uint64_t>(vertex_offset) + count * vertex_size > *file_size) {
        throw std::runtime_error("VVD vertex pool exceeds file.");
    }
    summary.pool = vfs::read_range(path_, static_cast<std::uint64_t>(vertex_offset), count * vertex_size);
    const auto fixup_count = read_value<int32_t>(header, 48);
    const auto fixup_offset = read_value<int32_t>(header, 52);
    if (fixup_count < 0 || fixup_offset < 0
        || static_cast<std::uint64_t>(fixup_offset) + static_cast<std::uint64_t>(fixup_count) * 12 > *file_size) {
        throw std::runtime_error("VVD fixup metadata is invalid.");
    }
    if (fixup_count > 0) {
        const auto fixups = vfs::read_range(path_, static_cast<std::uint64_t>(fixup_offset),
                                            static_cast<std::size_t>(fixup_count) * 12);
        std::vector<std::uint8_t> fixed;
        fixed.reserve(summary.pool.size());
        for (int32_t index = 0; index < fixup_count; ++index) {
            const auto base = static_cast<std::size_t>(index) * 12;
            const auto lod = read_value<int32_t>(fixups, base);
            const auto source = read_value<int32_t>(fixups, base + 4);
            const auto length = read_value<int32_t>(fixups, base + 8);
            if (lod < 0 || source < 0 || length < 0 ||
                static_cast<std::size_t>(source) + static_cast<std::size_t>(length) > count) {
                throw std::runtime_error("VVD fixup range is invalid.");
            }
            fixed.insert(fixed.end(), summary.pool.begin() + static_cast<std::ptrdiff_t>(source * vertex_size),
                         summary.pool.begin() + static_cast<std::ptrdiff_t>((source + length) * vertex_size));
        }
        if (fixed.size() != summary.pool.size()) {
            throw std::runtime_error("VVD fixups did not reconstruct LOD 0.");
        }
        summary.pool = std::move(fixed);
    }
    return summary;
}

} // namespace gmod::source::model
