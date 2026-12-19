#pragma once

#include <filesystem>
#include <string>

namespace gmod::source::vmt {

struct Material {
    std::string shader;
    std::string base_texture;
    std::string base_texture2;
    std::string iris;  // $iris: the eyes shader projects this onto the eyeball
    std::string blend_modulate_texture;
    // Refract/water materials have no $basetexture; they use these instead.
    std::string normal_map;
    std::string dudv_map;
    bool water_above = true; // $abovewater 0 is the reverse side of a water surface
    // Source-relative path of a patch/include parent VMT (e.g. "materials/x.vmt").
    std::string include_path;
    std::string model_material;
    float decal_scale = 1.0f;
    bool translucent = false;
    bool alpha_test = false;
    // 0 when the VMT does not define $alphatestreference.
    float alpha_test_reference = 0.0f;
    bool additive = false;
    bool no_cull = false;
    // $surfaceprop: names the physical surface, which decides footstep sounds.
    std::string surface_prop;
    // The base texture's alpha masks where the entity colour tints the surface.
    bool blend_tint_by_base_alpha = false;
    // A proxy writes the material's colour every frame, over whatever its entity was given.
    bool fixed_color = false;
    // $vehiclelights: a car's lamp lens, as PERP's vehicle lights know it (besides materials
    // named "lights" and "tlights").
    bool vehicle_lights = false;
    // Which of the flags above this file states itself, set or cleared: a patch that says
    // "$alphatest 0" turns off what the material it includes turns on.
    bool states_translucent = false;
    bool states_alpha_test = false;
    bool states_additive = false;
    bool states_no_cull = false;
    bool states_blend_tint_by_base_alpha = false;
    // $color2: a display colour (0..1) a model material multiplies its texture by. TDM cars
    // paint black, red and grey parts this way over a plain white texture.
    float color2[3]{1.0f, 1.0f, 1.0f};
    bool states_color2 = false;
    // $reflecttint: a display colour (0..1) water multiplies what it reflects by. The lake's is
    // a mid grey, so the game's water mirrors its surroundings at about half strength.
    float reflect_tint[3]{1.0f, 1.0f, 1.0f};
    bool states_reflect_tint = false;
    // $basetexturetransform: where the texture lands on a surface, as the two rows its
    // coordinates are multiplied by (u' = [0] u + [1] v + [2], v' = [3] u + [4] v + [5]).
    float base_transform[6]{1.0f, 0.0f, 0.0f, 0.0f, 1.0f, 0.0f};
    bool states_base_transform = false;
    // Reflections. $envmap names the cubemap the surface mirrors ("env_cubemap" until the map
    // patches in the nearest one of its own); the rest say how much of it shows and where.
    std::string envmap;
    std::string envmap_mask;   // $envmapmask: a texture whose brightness is the amount
    std::string bump_map;      // $bumpmap
    bool base_alpha_envmap_mask = false;    // the amount is one less the base texture's alpha
    bool normal_alpha_envmap_mask = false;  // the amount is the bump map's alpha
    // $ssbump: the bump map holds how lit the surface is from three directions, not a normal.
    bool self_shadowed_bump = false;
    // $detail: a second texture laid over the first, $detailscale times as often, mixed in
    // by $detailblendfactor the way $detailblendmode says (0 doubled multiply, 1 added,
    // 2 over by its alpha, 3 faded to, 4 under by the base alpha, 8 multiplied).
    std::string detail;
    // $crackmaterial: what a func_breakable_surf pane is drawn with once it breaks.
    std::string crack_material;
    int detail_blend_mode = 0;
    float detail_blend_factor = 1.0f;
    float detail_scale = 4.0f;
    // $phong: the model shader's highlights. Each light glints where the surface mirrors it
    // towards the eye, the sharper the higher $phongexponent, by $phongboost, $phongtint and
    // the bump map's alpha ($basemapalphaphongmask: the base texture's). $phongfresnelranges
    // scale it seen face on, between, and edge on. With $phongexponenttexture the exponent is
    // that texture's red; with $phongalbedotint the base texture colours the glint.
    bool phong = false;
    float phong_exponent = 5.0f;
    float phong_boost = 1.0f;
    float phong_ranges[3]{0.0f, 0.5f, 1.0f};
    float phong_tint[3]{1.0f, 1.0f, 1.0f};
    bool base_alpha_phong_mask = false;
    bool phong_albedo_tint = false;
    std::string phong_exponent_texture;
    float envmap_fresnel = 0.0f;  // $envmapfresnel: how far those ranges scale the reflection too
    // Car paint: $envfix, $envbase and $phongfix, which the game's script mixes with the car's
    // colour into the reflection's and the glint's tint. Under zero where the file has none.
    float paint_fix[3]{-1.0f, -1.0f, -1.0f};
    float envmap_tint[3]{1.0f, 1.0f, 1.0f};
    float envmap_contrast = 0.0f;
    float envmap_saturation = 1.0f;
    float fresnel_reflection = 1.0f;
    // Which of them this file states itself: 1 tint, 2 contrast, 4 saturation, 8 fresnel,
    // 16 base alpha mask, 32 bump alpha mask, 64 self-shadowed bump.
    unsigned states_envmap = 0;
};

class VmtReader {
public:
    explicit VmtReader(std::filesystem::path path);
    Material read() const;

private:
    std::filesystem::path path_;
};

} // namespace gmod::source::vmt
