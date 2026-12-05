#pragma once

#include "source/Vfs.h"

#include <windows.h>
#include <bcrypt.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl.h>

#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <filesystem>
#include <future>
#include <limits>
#include <map>
#include <mutex>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

namespace gmod::dx12 {

// App-session ownership of immutable resources only. Accessed on the render/UI thread.
class GpuAssetCache {
public:
    using Resource = Microsoft::WRL::ComPtr<ID3D12Resource>;
    Microsoft::WRL::ComPtr<ID3D12Device> device;
    Microsoft::WRL::ComPtr<IDXGIAdapter3> adapter;
    std::size_t hits = 0;
    std::size_t misses = 0;
    std::size_t buffer_hits = 0;

    using Digest = std::array<unsigned char, 32>;

    static Digest sha256(const void* data, std::size_t size) {
        BCRYPT_HASH_HANDLE hash = nullptr;
        if (BCryptCreateHash(BCRYPT_SHA256_ALG_HANDLE, &hash, nullptr, 0, nullptr, 0, 0) < 0)
            throw std::runtime_error("Could not create GPU cache content hash.");
        const auto* bytes = static_cast<const unsigned char*>(data);
        while (size > 0) {
            const auto count = static_cast<ULONG>(std::min<std::size_t>(size, std::numeric_limits<ULONG>::max()));
            const auto result = BCryptHashData(hash, const_cast<PUCHAR>(bytes), count, 0);
            if (result < 0) {
                BCryptDestroyHash(hash);
                throw std::runtime_error("Could not hash GPU cache content.");
            }
            bytes += count;
            size -= count;
        }
        Digest digest{};
        const auto result = BCryptFinishHash(hash, digest.data(), static_cast<ULONG>(digest.size()), 0);
        BCryptDestroyHash(hash);
        if (result < 0) throw std::runtime_error("Could not finish GPU cache content hash.");
        return digest;
    }

    // Large payloads (the vertex buffers) hash as parallel pieces, then as the pieces' digests
    // and the length. The cache lives for the session, so the key form is free to differ by size.
    static std::string content_key(const void* data, std::size_t size, const std::string& description) {
        constexpr std::size_t PieceSize = std::size_t{8} << 20;
        Digest digest;
        if (size < 2 * PieceSize) {
            digest = sha256(data, size);
        } else {
            const auto* bytes = static_cast<const unsigned char*>(data);
            const std::size_t pieces = std::min<std::size_t>((size + PieceSize - 1) / PieceSize, 16);
            const std::size_t piece = (size + pieces - 1) / pieces;
            std::vector<std::future<Digest>> futures;
            for (std::size_t at = 0; at < size; at += piece) {
                const std::size_t count = std::min(piece, size - at);
                futures.push_back(std::async(std::launch::async,
                    [bytes, at, count] { return sha256(bytes + at, count); }));
            }
            std::vector<unsigned char> digests;
            for (auto& future : futures) {
                const auto part = future.get();
                digests.insert(digests.end(), part.begin(), part.end());
            }
            const auto total = static_cast<std::uint64_t>(size);
            const auto* total_bytes = reinterpret_cast<const unsigned char*>(&total);
            digests.insert(digests.end(), total_bytes, total_bytes + sizeof(total));
            digest = sha256(digests.data(), digests.size());
        }
        return description + ":" + std::string(reinterpret_cast<const char*>(digest.data()), digest.size());
    }

    // Virtual archive paths have a real container file somewhere above their entry path.
    static std::string texture_source_key(const std::filesystem::path& path, bool png) {
        std::filesystem::path container;
        bool archived = false;
        if (const auto archive = gmod::source::vfs::archive_file(path)) {
            container = *archive;
            archived = true;
        } else {
            container = path;
            std::error_code error;
            while (!container.empty() && !std::filesystem::is_regular_file(container, error)) {
                error.clear();
                const auto parent = container.parent_path();
                if (parent == container) break;
                container = parent;
            }
            if (container.empty() || !std::filesystem::is_regular_file(container))
                throw std::runtime_error("GPU cache texture container is unavailable: " + path.string());
        }
        const auto stamp = container_stamp(container, archived);
        return "file:" + path.lexically_normal().string() + ":" + std::to_string(png)
            + ":" + std::to_string(stamp.first) + ":" + std::to_string(stamp.second);
    }

    // Archive sizes and write times are remembered until the next load starts: every texture
    // and model in a .gma would otherwise stat the same file again. Plain files (recordings)
    // are always read fresh.
    static void forget_container_stamps() {
        std::lock_guard lock(stamp_mutex());
        container_stamps().clear();
    }

    Resource find(const std::string& key) {
        const auto entry = resources_.find(key);
        if (entry == resources_.end()) {
            ++misses;
            return {};
        }
        ++hits;
        if (key.starts_with("buffer:")) ++buffer_hits;
        return entry->second;
    }

    void store(const std::string& key, const Resource& resource) {
        if (!resource) throw std::runtime_error("Cannot cache an empty GPU asset.");
        resources_.insert_or_assign(key, resource);
    }

    std::size_t size() const { return resources_.size(); }

    void clear() {
        resources_.clear();
        device.Reset();
        adapter.Reset();
        hits = misses = buffer_hits = 0;
    }

private:
    using Stamp = std::pair<std::uintmax_t, long long>;

    static std::mutex& stamp_mutex() {
        static std::mutex mutex;
        return mutex;
    }

    static std::map<std::wstring, Stamp>& container_stamps() {
        static std::map<std::wstring, Stamp> stamps;
        return stamps;
    }

    static Stamp container_stamp(const std::filesystem::path& container, bool remember) {
        if (remember) {
            std::lock_guard lock(stamp_mutex());
            const auto found = container_stamps().find(container.native());
            if (found != container_stamps().end()) return found->second;
        }
        const Stamp stamp{std::filesystem::file_size(container),
                          std::filesystem::last_write_time(container).time_since_epoch().count()};
        if (remember) {
            std::lock_guard lock(stamp_mutex());
            container_stamps().emplace(container.native(), stamp);
        }
        return stamp;
    }

    std::map<std::string, Resource> resources_;
};

} // namespace gmod::dx12
