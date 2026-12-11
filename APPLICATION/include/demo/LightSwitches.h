#pragma once
#include "demo/DemoData.h"
#include <array>
#include <cstddef>
namespace gmod::demo {
// How lit the demo says each switchable light style (32 to 63) is at `time`, 0 to 1; below 0
// where it has not said, and the style is then as the map starts it.
inline std::array<float,32> light_switches_at(const DemoData& demo,float time) {
    std::array<float,32> lit;
    lit.fill(-1.0f);
    for(const auto& key:demo.light_switches) {
        if(key.time>time) break;
        if(key.style>=32 && key.style<64) lit[static_cast<std::size_t>(key.style-32)]=key.value;
    }
    return lit;
}
}
