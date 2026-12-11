#pragma once

#include "demo/DemoData.h"

#include <algorithm>
#include <cmath>

// The server's day and night script (PERP daynight module), worked out for one moment of a
// recording: where its sun stands, and the sky, fog and screen colours it sets from that.
namespace gmod::demo {

struct DayLook {
    double game_seconds = 0.0;   // the server's clock; % 86400 is the time of day
    float sun_degrees = 0.0f;    // angle between the sun and straight up
    float twilight = 0.0f;       // 0 by day, 1 once the sun is 18 degrees under the horizon
    // Sky, as the script hands them to the sky material (light, not display colours).
    float top[3]{}, bottom[3]{};
    float sun_normal[3]{0.0f, 0.0f, 1.0f};
    float sun_color[3]{};
    float dusk_color[3]{};
    float dusk_intensity = 0.0f;
    float stars = 0.0f;
    // Fog, the same in the world and (scaled) in the 3D skybox. Display colour, 0..1.
    float fog_color[3]{};
    float fog_end = 10000.0f;
    float fog_density = 0.275f;
    // The screen colour modify, as its change from broad daylight (which is what the
    // viewer's lighting is matched against).
    float grade_add[3]{};
    float grade_mul[3]{1.0f, 1.0f, 1.0f};
    float grade_brightness = 0.0f;
    float grade_contrast = 1.0f;
    float grade_colour = 1.0f;
    float night = 0.0f;          // 0..1, the script's own night blend
    float cloud_light = 1.0f;    // how bright the cloud layer is shown
};

namespace daynight {

struct Mat3 { float m[3][3]; };  // columns: forward, left, up (Source's AngleMatrix)

inline Mat3 multiply(const Mat3& a, const Mat3& b) {
    Mat3 out{};
    for (int row = 0; row < 3; ++row)
        for (int column = 0; column < 3; ++column)
            for (int k = 0; k < 3; ++k) out.m[row][column] += a.m[row][k] * b.m[k][column];
    return out;
}
inline Mat3 about_axis(float x, float y, float z, double degrees) {
    const float length = std::sqrt(x * x + y * y + z * z);
    x /= length; y /= length; z /= length;
    const auto c = static_cast<float>(std::cos(degrees * 0.017453292519943295));
    const auto s = static_cast<float>(std::sin(degrees * 0.017453292519943295));
    const float t = 1.0f - c;
    return {{{t * x * x + c, t * x * y - s * z, t * x * z + s * y},
             {t * x * y + s * z, t * y * y + c, t * y * z - s * x},
             {t * x * z - s * y, t * y * z + s * x, t * z * z + c}}};
}
inline Mat3 from_angle(double pitch, double yaw) {
    const auto cp = static_cast<float>(std::cos(pitch * 0.017453292519943295));
    const auto sp = static_cast<float>(std::sin(pitch * 0.017453292519943295));
    const auto cy = static_cast<float>(std::cos(yaw * 0.017453292519943295));
    const auto sy = static_cast<float>(std::sin(yaw * 0.017453292519943295));
    return {{{cp * cy, -sy, sp * cy}, {cp * sy, cy, sp * sy}, {-sp, 0.0f, cp}}};
}
inline float remap01(float value, float from, float to) {
    return (std::clamp(value, from, to) - from) / (to - from);
}
// h in degrees (any), s and v in 0..1 -> rgb in 0..1.
inline void hsv(float h, float s, float v, float out[3]) {
    h = std::fmod(std::fmod(h, 360.0f) + 360.0f, 360.0f) / 60.0f;
    const float c = v * s;
    const float x = c * (1.0f - std::fabs(std::fmod(h, 2.0f) - 1.0f));
    const float m = v - c;
    float r = 0, g = 0, b = 0;
    switch (static_cast<int>(h)) {
        case 0: r = c; g = x; break;
        case 1: r = x; g = c; break;
        case 2: g = c; b = x; break;
        case 3: g = x; b = c; break;
        case 4: r = x; b = c; break;
        default: r = c; b = x; break;
    }
    out[0] = r + m; out[1] = g + m; out[2] = b + m;
}

// Unit vector towards the sun, in map space, at `seconds` on the server's clock.
inline void sun_normal(double seconds, float out[3]) {
    constexpr double Tilt = 23.43686;
    const double day_part = std::fmod(seconds, 86400.0) / 86400.0;
    const double day_in_year0 = seconds / 86400.0;
    const double year_part = day_in_year0 / 365.0;
    const double day_in_year = std::floor(day_in_year0) + 1.0;
    const double year = std::floor(day_in_year / 365.0);
    const double raw_day = std::fmod(day_in_year, 365.0);
    const double full = 360.0 * (1.0 + 1.0 / 365.0);
    const double turn = std::fmod(day_part * full + std::fmod((raw_day + 365.0 * year) * full, 360.0), 360.0);

    const Mat3 tilt = about_axis(0, 1, 0, Tilt);
    const Mat3 planet = multiply(about_axis(tilt.m[0][2], tilt.m[1][2], tilt.m[2][2], turn), tilt);
    const Mat3 place0 = multiply(tilt, from_angle(41.87 - 90.0, 180.0));
    const Mat3 place = multiply(about_axis(planet.m[0][2], planet.m[1][2], planet.m[2][2], turn), place0);
    const double orbit = year_part * 360.0 * 0.017453292519943295;
    const float to_sun[3]{static_cast<float>(-std::cos(orbit)), static_cast<float>(-std::sin(orbit)), 0.0f};
    float local[3]{};
    for (int column = 0; column < 3; ++column)
        for (int row = 0; row < 3; ++row) local[column] += to_sun[row] * place.m[row][column];
    const float rotated[3]{-local[1], local[0], local[2]};
    const float length = std::sqrt(rotated[0] * rotated[0] + rotated[1] * rotated[1] + rotated[2] * rotated[2]);
    for (int axis = 0; axis < 3; ++axis) out[axis] = rotated[axis] / length;
}

}  // namespace daynight

inline double day_seconds_at(const DayClock& clock, float time) {
    return clock.seconds + static_cast<double>(time - clock.time) * clock.rate;
}

inline DayLook day_look_at(const DayClock& clock, float time) {
    using namespace daynight;
    DayLook look;
    look.game_seconds = day_seconds_at(clock, time);
    sun_normal(look.game_seconds, look.sun_normal);
    const float degrees = std::acos(std::clamp(look.sun_normal[2], -1.0f, 1.0f)) * 57.29577951f;
    look.sun_degrees = degrees;
    const float twilight = remap01(degrees, 90.0f, 108.0f);
    const float inverse = 1.0f - twilight;
    const float civil = remap01(degrees, 90.0f, 96.0f);
    look.twilight = twilight;

    constexpr float NightTop[3]{0.002f, 0.004f, 0.012f};
    constexpr float NightBottom[3]{0.016f, 0.016f, 0.024f};
    float value = 0.0f;
    for (int channel = 0; channel < 3; ++channel) {
        // Scaling an HSV value scales the colour.
        const float sky = clock.sky[channel] * inverse;
        value = std::max(value, sky);
        look.top[channel] = sky + (NightTop[channel] - sky) * twilight;
        look.bottom[channel] = sky + (NightBottom[channel] - sky) * twilight;
    }
    look.stars = twilight * 0.45f;
    look.dusk_intensity = 1.0f - std::fabs((twilight - 0.5f) * 2.0f);
    hsv(390.0f - 60.0f * twilight, 1.0f - twilight / 4.0f, inverse, look.dusk_color);
    hsv(30.0f, std::min(0.85f, (1.0f - civil) * 0.5f), inverse, look.sun_color);

    constexpr float NightFog[3]{5.0f / 255.0f, 6.0f / 255.0f, 10.0f / 255.0f};
    for (int channel = 0; channel < 3; ++channel)
        look.fog_color[channel] = value + (NightFog[channel] - value) * twilight;
    look.fog_end = 10000.0f - 7000.0f * twilight;
    look.fog_density = std::min(0.975f, 0.275f + twilight * 0.725f);

    // Screen colours: what the script sets now against what it sets in broad daylight.
    struct Grade { float add[3], mul[3], brightness, contrast, colour; };
    const auto grade_for = [](float sun) {
        const float range = remap01(sun, 84.0f, 108.0f);
        const float edge = std::fabs((range - 0.5f) * 2.0f);
        float color[3];
        hsv(200.0f + 190.0f * (1.0f - edge), 0.5f + 0.4f * edge, 0.85f + 0.15f * range, color);
        const float correct = 1024.0f * (16.0f - 8.0f * range) / 255.0f;
        float night = remap01(sun, 96.0f, 108.0f);
        night = night * night * (3.0f - 2.0f * night);
        constexpr Grade Night{{0.0f, 0.004f, 0.024f}, {0.0f, 0.0f, 0.03f}, -0.035f, 0.97f, 0.8f};
        Grade grade{};
        const auto blend = [&](float base, float dark) { return base + (dark - base) * night; };
        for (int channel = 0; channel < 3; ++channel) {
            grade.add[channel] = blend(color[channel] / correct, Night.add[channel]);
            grade.mul[channel] = blend(color[channel] * 0.35f, Night.mul[channel]);
        }
        grade.brightness = blend(-0.02125f * range, Night.brightness);
        grade.contrast = blend(1.04f - 0.325f * range, Night.contrast);
        grade.colour = blend(1.0f, Night.colour);
        return std::pair{grade, night};
    };
    const auto [now, night] = grade_for(degrees);
    const auto [noon, unused] = grade_for(0.0f);
    (void)unused;
    for (int channel = 0; channel < 3; ++channel) {
        look.grade_add[channel] = now.add[channel] - noon.add[channel];
        // How the game's filter uses its multiply colours is not known; guessing made the
        // night red, so they are left out.
        look.grade_mul[channel] = 1.0f;
    }
    look.grade_brightness = now.brightness - noon.brightness;
    look.grade_contrast = now.contrast / noon.contrast;
    look.grade_colour = now.colour / noon.colour;
    look.night = night;
    look.cloud_light = std::max(0.05f, inverse);
    return look;
}

}  // namespace gmod::demo
