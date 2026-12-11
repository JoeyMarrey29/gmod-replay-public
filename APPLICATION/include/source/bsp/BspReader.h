#pragma once

#include <algorithm>
#include <cstdint>
#include <array>
#include <filesystem>
#include <limits>
#include <memory>
#include <optional>
#include <set>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace gmod::source::bsp {

struct Vec3 {
    float x;
    float y;
    float z;
};

struct Triangle {
    Vec3 a;
    Vec3 b;
    Vec3 c;
    std::string material;
    // Normalised by the BSP texdata size; the renderer rescales to the
    // runtime base-texture size like the engine's GetMappingWidth().
    float uv[3][2]{};
    float texdata_size[2]{1.0f, 1.0f};
    // Displacement vertex alpha (0..255): WorldVertexTransition blend weight.
    float blend[3]{};
    // Normalised lightmap-atlas coordinates; negative u means no lightmap (fullbright).
    float lightmap_uv[3][2]{{-1.0f, -1.0f}, {-1.0f, -1.0f}, {-1.0f, -1.0f}};
    // Part of the miniature 3D skybox (visible from the sky_camera), not the playable map.
    bool sky_3d = false;
    // Authored brush geometry retained separately from demo-driven instances.
    int map_brush = -1;
};

// Garry's Mod env_skypaint: the procedural 2D sky behind the 3D skybox.
struct SkyPaint {
    float top[3]{0.35f, 0.55f, 1.0f};
    float bottom[3]{0.525f, 0.655f, 0.945f};
    float sun_normal[3]{0.0f, 0.0f, 1.0f};
    float sun_color[3]{1.0f, 0.95f, 0.8f};
    float sun_size = 1.6f;
    float fade_bias = 1.0f;
    // What the sky is multiplied by when the map is lit with its HDR lighting.
    float hdr_scale = 0.66f;
};

// The map's env_tonemap_controller as its logic_auto sets it at map start. The defaults are
// the engine's own (mat_autoexposure_min/max, mat_bloomscale).
struct ToneMap {
    float exposure_min = 0.5f;
    float exposure_max = 2.0f;
    float bloom_scale = 1.0f;
};

// The map's env_fog_controller: linear distance fog over the playable world.
struct WorldFog {
    float start = 0.0f;
    float end = 0.0f;
    float max_density = 1.0f;
    float color[3]{};       // 0..1, as authored (gamma)
    float color2[3]{};      // seen when looking away from `direction`, if `blend`
    float direction[3]{1.0f, 0.0f, 0.0f};
    bool blend = false;
};

// The map's light_environment sun (worldlight emit_skylight), in Source axes.
struct SunLight {
    float direction[3]{};  // direction the light travels
    float color[3]{};      // linear, same units as the leaf ambient cubes
};

struct SkyCamera {
    // Fog the engine applies only while drawing the 3D skybox.
    bool fog_enabled = false;
    float fog_start = 0.0f;
    float fog_end = 0.0f;
    float fog_max_density = 1.0f;
    float fog_color[3]{};
    float fog_color2[3]{};
    float fog_direction[3]{1.0f, 0.0f, 0.0f};
    bool fog_blend = false;
    Vec3 origin{};
    float scale = 16.0f;
};

// Style-0 baked lightmaps of every world face packed into one atlas, stored as
// RGB9E5 (DXGI_FORMAT_R9G9B9E5_SHAREDEXP) texels of linear light.
using LightStyleWeights = std::array<float, 256>;
struct StyledLightmapBlock {
    int x = 0, y = 0, width = 0, height = 0;
    std::vector<int> styles;
    std::vector<std::vector<float>> samples; // linear RGB per style, including dark styles
};
struct StyledLightmaps {
    LightStyleWeights initial{};
    std::vector<StyledLightmapBlock> blocks;
};
struct LightmapPatch {
    int x, y, width, height;
    std::vector<std::uint32_t> texels;
};
struct LightmapAtlas {
    int width = 0;
    int height = 0;
    std::vector<std::uint32_t> texels;
    std::shared_ptr<const StyledLightmaps> styled;
};
// Recompose only faces whose recorded brightness changed, including their filtering gutters.
std::vector<LightmapPatch> lightmap_patches(const StyledLightmaps& data,
    const LightStyleWeights& before, const LightStyleWeights& after);

// Baked leaf ambient light as six linear-RGB axis colours in Source space,
// ordered +X, -X, +Y, -Y, +Z, -Z.
struct AmbientCube {
    bool found = false;
    // The point lies inside the 3D skybox region.
    bool in_sky_3d = false;
    // The point's leaf can see the sky from somewhere in it: the point is out of doors, or in
    // a room with a window.
    bool sun_visible = false;
    // The sun's direct light reaches the point: nothing solid stands between it and the sky
    // the way the sun lies, which is how the game decides it for a model.
    bool sunlit = false;
    float color[6][3]{};
};

// What the lamps of one light style add to a point when fully lit, by cube face as above.
// The server switches styles 32 to 63 on and off; 1 to 31 are flicker patterns.
struct SwitchedLight {
    int style = 0;
    float color[6][3]{};
};

// A visible entity drawn with an .mdl (doors, prop_dynamic, physics props).
struct EntityModel {
    std::string classname;
    std::string model;
    Vec3 origin{};
    Vec3 angles{};
    bool hidden = false;
    int skin = 0;
    float fade_max = 0.0f;
    int body = 0;
    // prop_door_rotating `hardware`: 0 none, 1 lever, 2 push bar, 3 keypad.
    int hardware = 0;
    // prop_door_rotating swing: degrees, degrees per second, and direction
    // (0 both ways, 1 forward, 2 backward).
    float door_distance = 90.0f;
    float door_speed = 100.0f;
    int open_dir = 1;
    int map_created_id = -1;
    std::string parent_name;
    std::string parent_model;
    Vec3 parent_angles{};
    std::string targetname;
    // "modelscale": how many times its own size the model is drawn.
    float scale = 1.0f;
};

// MapCreationID is the one-based entity-lump ordinal plus GMod's 1234 offset.
inline int map_creation_id(std::size_t entity_ordinal) {
    return static_cast<int>(entity_ordinal) + 1235;
}

// PERP's map-authored scenesystemNN groups are randomly kept or killed at startup.
// A single recorded member confirms the whole group, even outside the recorder's PVS.
inline std::optional<std::set<std::string>> unrecorded_map_scenes(
    std::span<const EntityModel> entities, std::span<const int> recorded_ids) {
    if (recorded_ids.empty()) return std::nullopt;
    std::set<std::string> groups, observed;
    for (const auto& entity : entities) {
        std::string_view suffix = entity.targetname;
        if (!suffix.starts_with("scenesystem")) continue;
        suffix.remove_prefix(std::string_view("scenesystem").size());
        if (suffix.empty() || suffix.find_first_not_of("0123456789") != std::string_view::npos)
            continue;
        groups.insert(entity.targetname);
        if (std::find(recorded_ids.begin(), recorded_ids.end(), entity.map_created_id) != recorded_ids.end())
            observed.insert(entity.targetname);
    }
    for (const auto& group : observed) groups.erase(group);
    return groups;
}

// A brush entity's triangles in BSP model-local coordinates. Apply the Source
// AngleMatrix to each point, then add `origin`; playback may replace either pose.
// `model` and `model_index` identify the entity-lump "*N" model; `targetname`
// is useful for correlating map entities with recorded network entities.
struct BrushModel {
    std::string classname;
    std::string targetname;
    std::string model;
    std::size_t model_index = 0;
    Vec3 origin{};
    Vec3 angles{};
    std::vector<Triangle> triangles;
};

struct EntityStats {
    std::size_t model_entities = 0;
    std::size_t brush_entities = 0;
    std::size_t brush_faces = 0;
    std::size_t brush_triangles = 0;
    std::size_t skipped_hidden = 0;
    std::size_t scaled_models = 0;
};

// Entities that make sound. Positions are Source units.
struct AmbientEmitter {
    std::string sound;      // ambient_generic "message": a file or a sound-script name
    Vec3 origin{};
    float radius = 0.0f;    // audible distance; 0 = use `flags`
    int flags = 0;          // spawnflags: 1 everywhere, 16 start silent, 32 not looped
    float volume = 1.0f;    // "health" 0..10 mapped to 0..1
    float pitch = 100.0f;
};

struct SoundscapeEntity {
    std::string targetname;
    std::string soundscape;  // name in the map's soundscape script
    Vec3 origin{};
    std::vector<std::pair<int, Vec3>> positions;  // position0..N entities
};

// A trigger_soundscape brush: while the listener is inside, `target` is active.
struct SoundscapeVolume {
    std::string target;
    Vec3 mins{};
    Vec3 maxs{};
};

struct AudioScene {
    std::vector<AmbientEmitter> ambient;
    std::vector<SoundscapeEntity> soundscapes;
    std::vector<SoundscapeVolume> volumes;
};

struct PlayerSpawnPoint {
    Vec3 origin{};
    float yaw_degrees = 0.0f;
};

struct BspSummary {
    int32_t version = 0;
    std::size_t vertex_count = 0;
    std::size_t edge_count = 0;
    std::size_t surfedge_count = 0;
    std::size_t face_count = 0;
    std::size_t world_face_count = 0;
    std::size_t triangle_count = 0;
    std::size_t material_count = 0;
    std::size_t displacement_count = 0;
    std::size_t displacement_triangle_count = 0;
    std::size_t displacement_failures = 0;
    std::size_t lightmap_faces = 0;
    std::size_t lightmap_failures = 0;
    float lightmap_max = 0.0f;
    float lightmap_mean = 0.0f;
    std::size_t sky_3d_faces = 0;
    std::size_t hidden_faces = 0;
};

// In-memory lighting queries against a map: baked ambient light and solidity.
// Cheap enough to call per entity per frame; independent of the BspReader.
class BspProbe {
public:
    AmbientCube sample(const Vec3& point) const;
    // The same, for a thing whose bounced light is looked up at `point` and whose middle,
    // where the lamps' own light is taken, is at `lit_at`.
    AmbientCube sample(const Vec3& point, const Vec3& lit_at) const;
    // For a prop that never moves: its bounced light is gathered from the surfaces around
    // `lit_at`, as the game does for static props, where the probe was made to allow it.
    // With `switched`, the lamps that have a light style are left out of the cube and handed
    // back apart, for the caller to weigh by how lit each style is from then on.
    // `radius` is the prop's size: a lamp nearer its middle than half of that is counted as
    // half of that away, since most of the prop is.
    AmbientCube sample_static(const Vec3& point, const Vec3& lit_at,
                              std::vector<SwitchedLight>* switched = nullptr, float radius = 0.0f) const;
    // How lit each light style is, 0 to 1. A sample holds the bounced light the map baked and
    // the light that falls straight from the map's lamps; the lamps of a style that is off
    // give none.
    void set_light_styles(const LightStyleWeights& weights) const;
    LightStyleWeights light_styles() const;
    // The map's own visibility, as the game uses it to leave out what cannot be seen. A cluster
    // is a group of leaves that see the same things; -1 is outside the map, where nothing is
    // known.
    int cluster_at(const Vec3& point) const;
    // Whether a point, or a cluster, belongs to the 3D skybox rather than the map itself.
    bool in_sky_3d(const Vec3& point) const;
    bool sky_cluster(int cluster) const;
    // One byte per cluster: whether `cluster` can see it. False when the map has no such data.
    bool visible_clusters(int cluster, std::vector<std::uint8_t>& visible) const;
    // The far clip distance that answer was compiled with: a map that has one counts things as
    // unseen once they are about that far from a cluster's openings, whether or not they could
    // be seen. 0 when the map has no such limit, negative when it has one of a size the map
    // does not say.
    float visibility_radius() const;
    // How far from `point` the clusters marked in `visible` reach, by the far corners of their
    // leaves.
    float visible_reach(const Vec3& point, const std::vector<std::uint8_t>& visible) const;
    // The clusters a sphere reaches into, each once. False when there are more than `limit`.
    bool clusters_in_sphere(const Vec3& center, float radius, std::size_t limit,
                            std::vector<int>& clusters) const;
    bool is_solid(const Vec3& point) const;
    bool is_water(const Vec3& point) const;
    // Whether nothing solid of the map stands between two points.
    bool clear_path(const Vec3& from, const Vec3& to) const;

private:
    friend class BspReader;
    struct Impl;
    explicit BspProbe(std::shared_ptr<const Impl> impl);
    std::shared_ptr<const Impl> impl_;
};

class BspReader {
public:
    // `prefer_hdr` reads the HDR lighting (lightmaps, ambient cubes, lights) when the map has it.
    explicit BspReader(std::filesystem::path path, bool prefer_hdr = false);

    BspSummary read();
    std::optional<PlayerSpawnPoint> first_player_spawn() const;
    // Worldspawn geometry only; brush entity faces are available from brush_models().
    const std::vector<Triangle>& world_triangles() const noexcept;
    std::vector<Triangle> release_world_triangles() noexcept;
    const std::optional<SkyCamera>& sky_camera() const noexcept;
    const std::optional<SkyPaint>& sky_paint() const noexcept;
    const std::optional<SunLight>& sun_light() const noexcept;
    // The material each texture-data entry of the map names, and the colour its surfaces send
    // back as bounced light: one per entry, a negative red where the map's own number stands.
    // The game takes these from the textures, and the map's stored numbers can be far from
    // them (this map's roads are stored as orange).
    const std::vector<std::string>& texdata_materials() const noexcept { return texdata_materials_; }
    void set_reflectivity(std::vector<std::array<float, 3>> by_texdata) { reflectivity_ = std::move(by_texdata); }
    // Valid after read(): whether the lighting came from the HDR lumps.
    bool hdr() const noexcept { return hdr_; }
    const ToneMap& tone_map() const noexcept { return tone_map_; }
    const std::optional<WorldFog>& world_fog() const noexcept { return world_fog_; }
    const std::vector<EntityModel>& entity_models() const noexcept;
    // Separate brush-entity geometry; triangles remain in model-local coordinates.
    const std::vector<BrushModel>& brush_models() const noexcept;
    // Reads ambient_generic, env_soundscape_triggerable and trigger_soundscape.
    AudioScene audio_scene() const;
    const EntityStats& entity_stats() const noexcept;
    const LightmapAtlas& lightmap_atlas() const noexcept;
    LightmapAtlas release_lightmap_atlas() noexcept;
    // Valid after read(): keeps the lighting data in memory for repeated queries.
    BspProbe make_probe(bool surface_bounce = false) const;
    // Nearest baked leaf ambient sample for each Source-space point.
    // `lit_at`: the middle of each thing, where the lamps' own light is taken (its point when
    // absent). `switches`: how lit the demo says styles 32 to 63 are; below 0 where it does not.
    std::vector<AmbientCube> ambient_cubes(const std::vector<Vec3>& points,
                                           const std::vector<Vec3>* lit_at = nullptr,
                                           std::vector<std::vector<SwitchedLight>>* switched = nullptr,
                                           const std::vector<float>* radii = nullptr) const;

private:
    std::filesystem::path path_;
    std::vector<Triangle> world_triangles_;
    LightmapAtlas lightmap_atlas_;
    std::optional<SkyCamera> sky_camera_;
    std::optional<SkyPaint> sky_paint_;
    std::optional<SunLight> sun_light_;
    std::vector<std::string> texdata_materials_;
    std::vector<std::array<float, 3>> reflectivity_;
    bool prefer_hdr_ = false;
    bool hdr_ = false;
    ToneMap tone_map_;
    std::optional<WorldFog> world_fog_;
    std::vector<EntityModel> entity_models_;
    std::vector<BrushModel> brush_models_;
    EntityStats entity_stats_;
    // World faces lying entirely at or above this height belong to the 3D skybox.
    float sky_floor_z_ = std::numeric_limits<float>::max();
    // Visibility clusters seen from the sky_camera (the 3D skybox room).
    std::vector<bool> sky_clusters_;
    // The far clip distance the map's visibility was compiled with, when it names one.
    float visibility_radius_ = 0.0f;
};

} // namespace gmod::source::bsp
