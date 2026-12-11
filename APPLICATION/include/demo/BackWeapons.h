#pragma once
#include "demo/DemoData.h"
#include "source/model/Animation.h"
#include <algorithm>
#include <cctype>
#include <cmath>
#include <string>
#include <unordered_map>

namespace gmod::demo {
inline int back_gun_parent_at(const DemoProp& gun,float time) {
    if(!gun.back_gun || timed_int_at(gun.hidden,time,0)!=0) return -1;
    const auto next=std::upper_bound(gun.keys.begin(),gun.keys.end(),time,
        [](float t,const PropKey& key){return t<key.time;});
    if(next==gun.keys.begin() || !(next-1)->present) return -1;
    return (next-1)->parent;
}

// Lower case, forward slashes, no ".mdl": how model paths are compared.
inline std::string back_gun_model_key(std::string path) {
    std::replace(path.begin(),path.end(),'\\','/');
    std::transform(path.begin(),path.end(),path.begin(),[](unsigned char c){return static_cast<char>(std::tolower(c));});
    if(path.ends_with(".mdl")) path.resize(path.size()-4);
    return path;
}

// The player wearing the back gun, or -1 when it is not drawn. A back gun stands for a weapon
// the player carries and is not drawn while that weapon is in their hands. Its networked
// "swep" names the weapon; when the demo does not carry it, the held weapon's world model
// (`held_models`, class -> normalized model path) matching the gun's model stands in.
inline int back_gun_player_at(const DemoData& demo,const DemoProp& gun,float time,int hidden_player=-1,
                              const std::unordered_map<std::string,std::string>* held_models=nullptr) {
    const int parent=back_gun_parent_at(gun,time);
    if(parent<0) return -1;
    const int player=player_index_at(demo,parent,time);
    if(player<0 || player==hidden_player || player_incapacitated(demo.players[player],time)) return -1;
    const int weapon=timed_int_at(gun.back_weapon,time,-1);
    const auto held=held_weapon_at(demo,demo.players[player],time);
    if(weapon>=0) return held.entity==weapon ? -1 : player;
    if(held_models && gun.model>=0 && static_cast<std::size_t>(gun.model)<demo.models.size()) {
        const auto found=held_models->find(held.class_name);
        if(found!=held_models->end()
            && found->second==back_gun_model_key(demo.models[static_cast<std::size_t>(gun.model)])) return -1;
    }
    return player;
}

// A back gun's network link carries an entity index, whereas attachment tracks use
// serial-bearing handles. Without a link, require exactly one matching owned weapon.
inline int back_gun_weapon_at(const DemoData& demo, const DemoProp& gun, int owner_entity, float time,
                              const std::unordered_map<std::string, std::string>& world_models) {
    const int linked_entity = timed_int_at(gun.back_weapon, time, -1);
    std::string model;
    if (linked_entity < 0) {
        if (gun.model < 0 || static_cast<std::size_t>(gun.model) >= demo.models.size()) return -1;
        model = back_gun_model_key(demo.models[gun.model]);
    }
    int owned = -1;
    int owner_unknown = -1;
    for (const auto& [handle, state] : demo.weapons) {
        if (state.gone >= 0.0f && state.gone <= time) continue;
        const auto owner = std::upper_bound(state.owner.begin(), state.owner.end(), time,
            [](float value, const TimedInt& key) { return value < key.time; });
        const bool has_owner = owner != state.owner.begin();
        if (has_owner && std::prev(owner)->value != owner_entity) continue;
        if (linked_entity >= 0) {
            if ((handle & 8191) != linked_entity) continue;
            if (!has_owner && (state.attachments.empty() || state.attachments.front().time > time)) continue;
        } else {
            if (!has_owner || state.class_name.empty()) continue;
            // The weapon's class can be learned later when it is first equipped.
            const auto found = world_models.find(state.class_name.front().text);
            if (found == world_models.end() || found->second != model) continue;
        }
        int& candidate = has_owner ? owned : owner_unknown;
        candidate = candidate == -1 ? handle : -2;
    }
    return owned != -1 ? std::max(owned, -1) : std::max(owner_unknown, -1);
}

// prop_back_gun/cl_init.lua: use the animated chest, offset along its axes,
// then add (0,5,90) to the chest's world Euler angles (not a local rotation).
inline source::model::Matrix3x4 back_gun_transform(const source::model::Matrix3x4& chest) {
    constexpr float Degrees=57.29577951308232f;
    const float horizontal=std::hypot(chest[0],chest[4]);
    const float angles[3]{std::atan2(-chest[8],horizontal)*Degrees,
        (horizontal>0.0001f?std::atan2(chest[4],chest[0]):std::atan2(-chest[1],chest[5]))*Degrees+5,
        (horizontal>0.0001f?std::atan2(chest[9],chest[10]):0)*Degrees+90};
    const float origin[3]{chest[3]-8*chest[0]+4*chest[1]-3*chest[2],
        chest[7]-8*chest[4]+4*chest[5]-3*chest[6],
        chest[11]-8*chest[8]+4*chest[9]-3*chest[10]};
    return source::model::matrix_from_source_angles(origin,angles);
}
}
