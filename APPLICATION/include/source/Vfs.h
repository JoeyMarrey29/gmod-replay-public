#pragma once

#include <cstdint>
#include <filesystem>
#include <memory>
#include <optional>
#include <string>
#include <vector>

// Reads game content straight out of Garry's Mod's own archives. A mounted archive behaves like
// a folder: "...\content.gma\materials\x.vmt" is the file materials/x.vmt inside content.gma.
// Paths that are not inside a mounted archive are read from disk as usual.
namespace gmod::source::vfs {

// Mounts a Workshop .gma or a Valve *_dir.vpk. Re-mounting an unchanged archive is free;
// a changed one (Steam updated it) is indexed again. Returns false when it can't be read.
bool mount(const std::filesystem::path& archive);
// Mounts the zip stored at [offset, offset + size) of `container` (a disk file or a file inside
// another mounted archive, e.g. a map's pakfile lump) under `mount_point`.
bool mount_zip(const std::filesystem::path& mount_point, const std::filesystem::path& container,
               std::uint64_t offset, std::uint64_t size);
bool is_mounted(const std::filesystem::path& archive);
// True when the path names something inside a mounted archive (rather than on disk).
bool is_archived(const std::filesystem::path& path);

bool exists(const std::filesystem::path& path);
bool is_directory(const std::filesystem::path& path);
// The file on disk that holds `path` (a .gma, a _dir.vpk, or the file a mounted zip sits in);
// nothing when the path is a plain disk file.
std::optional<std::filesystem::path> archive_file(const std::filesystem::path& path);

// Content roots resolved once, so looking a relative path up in all of them costs one hash
// lookup per archive root (and one stat per folder root) instead of a full path resolution
// each. Safe to use from several threads.
class RootSet {
public:
    explicit RootSet(const std::vector<std::filesystem::path>& roots);
    ~RootSet();
    // The first root holding `relative` ("materials/x.vmt"), joined with it; empty when none.
    std::filesystem::path find(std::string relative) const;

private:
    struct Impl;
    std::shared_ptr<const Impl> impl_;
};
std::optional<std::uint64_t> file_size(const std::filesystem::path& path);
// The whole file (decompressed). Throws std::runtime_error when it is missing or unreadable.
std::vector<std::uint8_t> read(const std::filesystem::path& path);
// `length` bytes from `offset` of a file. Throws when the range is outside the file.
std::vector<std::uint8_t> read_range(const std::filesystem::path& path, std::uint64_t offset,
                                     std::size_t length);
// Files below `folder` as '/'-separated paths relative to it (all depths when recursive).
std::vector<std::string> list_files(const std::filesystem::path& folder, bool recursive);
// Names of the folders directly inside `folder`.
std::vector<std::string> list_folders(const std::filesystem::path& folder);

// Running totals of lookups and reads, for load profiling.
struct Stats {
    std::uint64_t exists_calls = 0;
    std::uint64_t exists_disk = 0;
    std::uint64_t reads = 0;
    std::uint64_t read_bytes = 0;
    std::uint64_t disk_reads = 0;
};
Stats stats();

// Raw LZMA stream with its 5 property bytes.
std::vector<std::uint8_t> lzma_decode(const std::uint8_t* properties, const std::uint8_t* data,
                                      std::size_t size, std::size_t unpacked_size);
// Valve's "LZMA" block (id, actual size, lzma size, properties, data) used by BSP lumps.
bool is_valve_lzma(const std::vector<std::uint8_t>& bytes);
std::vector<std::uint8_t> valve_lzma_decode(const std::uint8_t* data, std::size_t size);

} // namespace gmod::source::vfs
