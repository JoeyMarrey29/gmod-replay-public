#pragma once

#include "demo/DemoData.h"
#include "dx12/GpuAssetCache.h"

#include <map>
#include <memory>

namespace gmod::app {

// Store pristine parser output; scene binding and playback receive independent copies.
// Entries are shared, never changed: a holder (the disk cache save, for one) keeps reading its
// copy after the entry has been replaced or the cache cleared.
class ParsedDemoCache {
public:
    std::shared_ptr<const demo::DemoData> find(const std::filesystem::path& path) {
        const auto normalized = std::filesystem::absolute(path).lexically_normal();
        const auto found = entries_.find(normalized);
        if (found == entries_.end()) return nullptr;
        if (found->second.version != dx12::GpuAssetCache::texture_source_key(normalized, false)) {
            entries_.erase(found);
            return nullptr;
        }
        return found->second.data;
    }

    std::shared_ptr<const demo::DemoData> store(const std::filesystem::path& path, const std::string& version,
                                                const demo::DemoData& data) {
        const auto normalized = std::filesystem::absolute(path).lexically_normal();
        if (version != dx12::GpuAssetCache::texture_source_key(normalized, false))
            throw std::runtime_error("The recording changed while it was being parsed: " + path.string());
        auto copy = std::make_shared<const demo::DemoData>(data);
        entries_.insert_or_assign(normalized, Entry{version, copy});
        return copy;
    }

    void clear() { entries_.clear(); }
    std::size_t size() const { return entries_.size(); }

private:
    struct Entry {
        std::string version;
        std::shared_ptr<const demo::DemoData> data;
    };
    std::map<std::filesystem::path, Entry> entries_;
};

} // namespace gmod::app
