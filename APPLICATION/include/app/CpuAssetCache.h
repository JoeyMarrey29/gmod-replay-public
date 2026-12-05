#pragma once

#include "dx12/GpuAssetCache.h"
#include "source/bsp/BspReader.h"
#include "source/bsp/StaticPropsReader.h"
#include "source/model/StaticPropMeshImporter.h"
#include "source/WorldTrace.h"
#include "source/vmt/VmtReader.h"
#include "source/vtf/VtfReader.h"

#include <array>
#include <map>
#include <mutex>
#include <optional>
#include <unordered_map>

namespace gmod::app {

// Loader-thread ownership; snapshots are taken before demo-specific bindings are applied.
struct CpuAssetCache {
    struct Map {
        source::bsp::BspReader bsp;
        source::bsp::BspSummary summary;
        source::bsp::StaticPropsReader props;
        source::bsp::StaticPropsSummary prop_summary;
    };
    std::map<std::string, Map> maps;
    std::map<std::string, source::model::StaticPropMeshResult> meshes;
    std::map<std::string, std::shared_ptr<source::WorldTrace>> model_traces;
    std::map<std::string, source::vmt::Material> materials;
    std::map<std::string, source::vtf::Texture> texture_headers;
    std::size_t map_hits = 0;
    std::size_t mesh_hits = 0;
    std::size_t material_hits = 0;
    std::size_t texture_header_hits = 0;

    void begin_load() {
        source_versions_.clear();
        dx12::GpuAssetCache::forget_container_stamps();
    }

    // Drops everything, as a freshly constructed cache.
    void clear() {
        maps.clear();
        meshes.clear();
        model_traces.clear();
        materials.clear();
        texture_headers.clear();
        map_hits = mesh_hits = material_hits = texture_header_hits = 0;
        source_versions_.clear();
        physical_versions_.clear();
    }

    bool sources_current() const {
        for (const auto& [path, version] : physical_versions_) {
            if (!std::filesystem::is_regular_file(path)
                || dx12::GpuAssetCache::texture_source_key(path, false) != version) return false;
        }
        return true;
    }

    // The version of a source file: its own size and write time, or the archive's for a file
    // inside a mounted archive. Safe to call from several threads; the memo is keyed by the
    // normalised path text, which hashes and compares far faster than a path.
    std::string source_key(const std::filesystem::path& path) {
        const auto normalized = path.lexically_normal();
        const std::wstring& text = normalized.native();
        {
            std::lock_guard lock(sources_mutex_);
            const auto found = source_versions_.find(text);
            if (found != source_versions_.end()) return found->second;
        }
        std::string version;
        bool physical = false;
        const auto archive = source::vfs::archive_file(normalized);
        if (archive && archive->lexically_normal().native() != text) {
            version = normalized.string() + ":" + source_key(*archive);
        } else {
            std::error_code error;
            if (std::filesystem::is_regular_file(normalized, error)) {
                version = dx12::GpuAssetCache::texture_source_key(normalized, false);
                physical = true;
            } else {
                const auto parent = normalized.parent_path();
                if (parent.empty() || parent == normalized)
                    throw std::runtime_error("Asset cache source is unavailable: " + path.string());
                version = normalized.string() + ":" + source_key(parent);
            }
        }
        std::lock_guard lock(sources_mutex_);
        if (physical) physical_versions_.insert_or_assign(text, version);
        source_versions_.emplace(text, version);
        return version;
    }

    // Materials and texture headers are looked up from the threads resolving materials.
    std::optional<source::vmt::Material> find_material(const std::string& key) {
        std::lock_guard lock(materials_mutex_);
        const auto found = materials.find(key);
        if (found == materials.end()) return std::nullopt;
        ++material_hits;
        return found->second;
    }

    void store_material(const std::string& key, const source::vmt::Material& material) {
        std::lock_guard lock(materials_mutex_);
        materials.emplace(key, material);
    }

    std::optional<source::vtf::Texture> find_texture_header(const std::string& key) {
        std::lock_guard lock(headers_mutex_);
        const auto found = texture_headers.find(key);
        if (found == texture_headers.end()) return std::nullopt;
        ++texture_header_hits;
        return found->second;
    }

    void store_texture_header(const std::string& key, const source::vtf::Texture& header) {
        std::lock_guard lock(headers_mutex_);
        texture_headers.emplace(key, header);
    }

    static std::string mesh_key(const std::string& model, const std::filesystem::path& mdl,
        const std::filesystem::path& vvd, const std::filesystem::path& vtx, int skin,
        const source::model::BodySelection& selection, CpuAssetCache* cache = nullptr) {
        return mesh_key(model, mesh_sources(mdl, vvd, vtx, cache), skin, selection);
    }

    // The versions of a model's three files. Resolving them touches this cache, so a caller
    // that builds keys on other threads resolves them first.
    static std::array<std::string, 3> mesh_sources(const std::filesystem::path& mdl,
        const std::filesystem::path& vvd, const std::filesystem::path& vtx, CpuAssetCache* cache) {
        std::array<std::string, 3> sources;
        const std::filesystem::path* files[]{&mdl, &vvd, &vtx};
        for (std::size_t index = 0; index < 3; ++index)
            sources[index] = cache ? cache->source_key(*files[index])
                                   : dx12::GpuAssetCache::texture_source_key(*files[index], false);
        return sources;
    }

    static std::string mesh_key(const std::string& model, const std::array<std::string, 3>& sources,
                                int skin, const source::model::BodySelection& selection) {
        std::string key;
        key.reserve(2048);
        const auto number = [&](auto value) {
            key += std::to_string(value);
            key += ':';
        };
        const auto text = [&](const std::string& value) {
            number(value.size());
            key += value;
        };
        const auto raw = [&](const void* data, std::size_t size) {
            key.append(static_cast<const char*>(data), size);
        };
        const auto bytes = [&](const auto& values) {
            number(values.size());
            if (!values.empty()) raw(values.data(), values.size() * sizeof(values.front()));
        };
        text(model);
        for (const auto& source : sources) text(source);
        number(skin);
        number(selection.body);
        number(static_cast<int>(selection.apply_idle_pose));
        raw(&selection.normal_offset, sizeof(selection.normal_offset));
        number(selection.bodygroup_normal_offsets.size());
        for (const auto& [name, offset] : selection.bodygroup_normal_offsets) {
            text(name);
            raw(&offset, sizeof(offset));
        }
        number(selection.overrides.size());
        for (const auto& [part, value] : selection.overrides) {
            number(part);
            number(value);
        }
        number(selection.named_overrides.size());
        for (const auto& [name, value] : selection.named_overrides) {
            text(name);
            number(value);
        }
        text(selection.fallback_bone);
        number(static_cast<int>(selection.skeleton != nullptr));
        if (selection.skeleton) {
            number(selection.skeleton->size());
            for (const auto& name : *selection.skeleton) text(name);
        }
        number(static_cast<int>(selection.bone_matrices != nullptr));
        if (selection.bone_matrices) bytes(*selection.bone_matrices);
        const auto pairs = [&](const auto* entries) {
            number(static_cast<int>(entries != nullptr));
            if (entries) {
                number(entries->size());
                for (const auto& [from, to] : *entries) {
                    text(from);
                    text(to);
                }
            }
        };
        pairs(selection.material_remap);
        pairs(selection.bone_aliases);
        return dx12::GpuAssetCache::content_key(key.data(), key.size(), "mesh");
    }

private:
    std::mutex sources_mutex_;
    std::mutex materials_mutex_;
    std::mutex headers_mutex_;
    std::unordered_map<std::wstring, std::string> source_versions_;
    std::unordered_map<std::wstring, std::string> physical_versions_;
};

} // namespace gmod::app
