#include "source/model/PlayerAnimator.h"

#include <algorithm>
#include <cctype>
#include <cmath>
#include <cstdlib>
#include <fstream>
#include <stdexcept>

namespace gmod::source::model {
namespace {

float smoothstep(float low, float high, float value) {
    const float t = std::clamp((value - low) / (high - low), 0.0f, 1.0f);
    return t * t * (3.0f - 2.0f * t);
}

// Rigid transforms as (quaternion x, y, z, w; position) for the IK below.
struct Rigid {
    float q[4]{0.0f, 0.0f, 0.0f, 1.0f};
    float p[3]{};
};

void quat_multiply(const float a[4], const float b[4], float out[4]) {
    const float x = a[3] * b[0] + a[0] * b[3] + a[1] * b[2] - a[2] * b[1];
    const float y = a[3] * b[1] - a[0] * b[2] + a[1] * b[3] + a[2] * b[0];
    const float z = a[3] * b[2] + a[0] * b[1] - a[1] * b[0] + a[2] * b[3];
    const float w = a[3] * b[3] - a[0] * b[0] - a[1] * b[1] - a[2] * b[2];
    out[0] = x; out[1] = y; out[2] = z; out[3] = w;
}

void quat_conjugate(const float a[4], float out[4]) {
    out[0] = -a[0]; out[1] = -a[1]; out[2] = -a[2]; out[3] = a[3];
}

void quat_rotate(const float q[4], const float v[3], float out[3]) {
    const float t[3]{2.0f * (q[1] * v[2] - q[2] * v[1]), 2.0f * (q[2] * v[0] - q[0] * v[2]),
                     2.0f * (q[0] * v[1] - q[1] * v[0])};
    out[0] = v[0] + q[3] * t[0] + (q[1] * t[2] - q[2] * t[1]);
    out[1] = v[1] + q[3] * t[1] + (q[2] * t[0] - q[0] * t[2]);
    out[2] = v[2] + q[3] * t[2] + (q[0] * t[1] - q[1] * t[0]);
}

Rigid compose(const Rigid& a, const Rigid& b) {
    Rigid out;
    quat_multiply(a.q, b.q, out.q);
    quat_rotate(a.q, b.p, out.p);
    for (int axis = 0; axis < 3; ++axis) out.p[axis] += a.p[axis];
    return out;
}

Rigid inverse(const Rigid& a) {
    Rigid out;
    quat_conjugate(a.q, out.q);
    quat_rotate(out.q, a.p, out.p);
    for (float& value : out.p) value = -value;
    return out;
}

// Model-space transform of every bone (parents come before their children).
std::vector<Rigid> model_space(const std::vector<Bone>& bones, const std::vector<BonePose>& pose) {
    std::vector<Rigid> world(bones.size());
    for (std::size_t index = 0; index < bones.size() && index < pose.size(); ++index) {
        Rigid local;
        std::copy(pose[index].quat, pose[index].quat + 4, local.q);
        std::copy(pose[index].pos, pose[index].pos + 3, local.p);
        const int parent = bones[index].parent;
        world[index] = parent >= 0 && static_cast<std::size_t>(parent) < index
            ? compose(world[static_cast<std::size_t>(parent)], local) : local;
    }
    return world;
}

float length3(const float v[3]) { return std::sqrt(v[0] * v[0] + v[1] * v[1] + v[2] * v[2]); }

// The shortest rotation turning direction `from` onto `to`.
void rotation_between(const float from[3], const float to[3], float out[4]) {
    const float a = length3(from), b = length3(to);
    out[0] = out[1] = out[2] = 0.0f; out[3] = 1.0f;
    if (a < 1e-5f || b < 1e-5f) return;
    const float f[3]{from[0] / a, from[1] / a, from[2] / a};
    const float t[3]{to[0] / b, to[1] / b, to[2] / b};
    const float dot = f[0] * t[0] + f[1] * t[1] + f[2] * t[2];
    if (dot < -0.9999f) return;  // opposite: leave it rather than pick an arbitrary axis
    out[0] = f[1] * t[2] - f[2] * t[1];
    out[1] = f[2] * t[0] - f[0] * t[2];
    out[2] = f[0] * t[1] - f[1] * t[0];
    out[3] = 1.0f + dot;
    const float n = std::sqrt(out[0] * out[0] + out[1] * out[1] + out[2] * out[2] + out[3] * out[3]);
    for (int i = 0; i < 4; ++i) out[i] /= n;
}

void quat_slerp(const float a[4], const float b[4], float t, float out[4]) {
    float dot = a[0] * b[0] + a[1] * b[1] + a[2] * b[2] + a[3] * b[3];
    float sign = 1.0f;
    if (dot < 0.0f) { dot = -dot; sign = -1.0f; }
    float wa = 1.0f - t, wb = t;
    if (dot < 0.9995f) {
        const float angle = std::acos(std::clamp(dot, -1.0f, 1.0f));
        const float s = std::sin(angle);
        wa = std::sin((1.0f - t) * angle) / s;
        wb = std::sin(t * angle) / s;
    }
    float n = 0.0f;
    for (int i = 0; i < 4; ++i) { out[i] = wa * a[i] + wb * sign * b[i]; n += out[i] * out[i]; }
    n = std::sqrt(n);
    for (int i = 0; i < 4; ++i) out[i] /= n;
}

} // namespace

PlayerAnimator::PlayerAnimator(const std::filesystem::path& animation_mdl,
                               const std::filesystem::path& animation_ani)
    : animation_(animation_mdl, animation_ani), poser_(animation_.bones(), animation_) {
    for (const auto& bone : poser_.skeleton()) names_.push_back(bone.name);
    if (poser_.bone_count() > 128) {
        throw std::runtime_error("Animation skeleton has more bones than the renderer supports.");
    }
    idle_ = animation_.find_sequence("idle_all_01");
    walk_ = animation_.find_sequence("walk_all");
    run_ = animation_.find_sequence("run_all_01");
    fast_run_ = animation_.find_sequence("run_all_02");
    crouch_walk_ = animation_.find_sequence("cwalk_all");
    sit_ = animation_.find_sequence("sit");
    drive_ = animation_.find_sequence("drive_jeep");
    move_x_ = animation_.find_pose_parameter("move_x");
    move_y_ = animation_.find_pose_parameter("move_y");
    aim_pitch_ = animation_.find_pose_parameter("aim_pitch");
    head_pitch_ = animation_.find_pose_parameter("head_pitch");
    unarmed_ = {walk_, run_, crouch_walk_};
    for (const char* hold : {"pistol", "revolver", "smg1", "ar2", "shotgun", "melee", "melee2",
                             "knife", "fist", "camera", "physgun", "passive", "crossbow", "rpg",
                             "grenade", "slam", "magic"}) {
        const std::string suffix = std::string("_") + hold;
        LocomotionSet set;
        set.walk = animation_.find_sequence("walk" + suffix);
        set.run = animation_.find_sequence("run" + suffix);
        set.crouch_walk = animation_.find_sequence("cwalk" + suffix);
        set.range = animation_.find_sequence("range" + suffix);
        if (set.range < 0) {
            auto activity = "ACT_HL2MP_GESTURE_RANGE_ATTACK" + suffix;
            std::transform(activity.begin(),activity.end(),activity.begin(),
                [](unsigned char c) { return static_cast<char>(std::toupper(c)); });
            set.range = animation_.find_activity(activity);
        }
        set.reload = animation_.find_sequence("reload" + suffix);
        if (set.reload < 0) {
            auto activity = "ACT_HL2MP_GESTURE_RELOAD" + suffix;
            std::transform(activity.begin(),activity.end(),activity.begin(),
                [](unsigned char c) { return static_cast<char>(std::toupper(c)); });
            set.reload = animation_.find_activity(activity);
        }
        if (set.walk >= 0) {
            if (set.run < 0) set.run = run_;
            if (set.crouch_walk < 0) set.crouch_walk = crouch_walk_;
            holds_.emplace(hold, set);
        }
    }
    {
        const auto& bones = animation_.bones();
        const auto find = [&](std::string_view name) {
            for (std::size_t index = 0; index < bones.size(); ++index)
                if (bones[index].name == name) return static_cast<int>(index);
            return -1;
        };
        head_bone_ = find("valvebiped.bip01_head1");
        const char* sides[2]{"l", "r"};
        for (int side = 0; side < 2; ++side) {
            const std::string prefix = std::string("valvebiped.bip01_") + sides[side] + "_";
            arm_bones_[side][0] = find(prefix + "upperarm");
            arm_bones_[side][1] = find(prefix + "forearm");
            arm_bones_[side][2] = find(prefix + "hand");
        }
    }
    for (const auto& name : names_) {
        const bool leg = name.find("thigh") != std::string::npos || name.find("calf") != std::string::npos
            || name.find("foot") != std::string::npos || name.find("toe") != std::string::npos
            || name.find("pelvis") != std::string::npos;
        upper_body_.push_back(leg ? 0.0f : 1.0f);
    }
    if (walk_ < 0 || run_ < 0 || crouch_walk_ < 0 || move_x_ < 0 || move_y_ < 0) {
        throw std::runtime_error(
            "The animation model lacks the walk/run/crouch sequences or move_x/move_y parameters.");
    }
}

std::vector<float> PlayerAnimator::parameters(float forward, float right, float magnitude,
                                              float pitch) const {
    std::vector<float> values(animation_.pose_parameter_count(), 0.0f);
    values[static_cast<std::size_t>(move_x_)] = forward * magnitude;
    values[static_cast<std::size_t>(move_y_)] = right * magnitude;
    // Eye pitch arrives as 0..360; fold it to -180..180 (positive looks down).
    float folded = std::fmod(pitch, 360.0f);
    if (folded > 180.0f) folded -= 360.0f;
    if (folded < -180.0f) folded += 360.0f;
    if (aim_pitch_ >= 0) values[static_cast<std::size_t>(aim_pitch_)] = std::clamp(folded, -80.0f, 80.0f);
    if (head_pitch_ >= 0) values[static_cast<std::size_t>(head_pitch_)] = std::clamp(folded * 0.4f, -55.0f, 55.0f);
    return values;
}

void PlayerAnimator::update(State& state, const Input& input, float dt,
                            std::vector<Matrix3x4>& palette) const {
    if (!state.valid) {
        state.forward = input.forward;
        state.right = input.right;
        state.valid = true;
    } else if (dt != 0.0f) {
        // Smoothing follows elapsed time in either direction; the cycle below
        // runs backwards for negative dt, so reversed playback walks backwards.
        const float follow = 1.0f - std::exp(-std::fabs(dt) / 0.08f);
        state.forward += (input.forward - state.forward) * follow;
        state.right += (input.right - state.right) * follow;
    }

    std::vector<BonePose> pose_a;
    std::vector<BonePose> pose_b;
    if (input.seated && (sit_ >= 0 || drive_ >= 0)) {
        const int pose = input.driver && drive_ >= 0 ? drive_ : sit_ >= 0 ? sit_ : drive_;
        animation_.sample(pose, parameters(0.0f, 0.0f, 0.0f, 0.0f), 0.0f, pose_a);
        poser_.palette(pose_a, palette);
        return;
    }

    const float speed = std::hypot(state.forward, state.right);
    // Locomotion fades in from the standing pose (the centre of each blend).
    const float magnitude = std::clamp(speed / 12.0f, 0.0f, 1.0f);
    const float direction_forward = speed > 1e-3f ? state.forward / speed : 0.0f;
    const float direction_right = speed > 1e-3f ? state.right / speed : 0.0f;
    const auto actual = parameters(direction_forward, direction_right, magnitude, input.pitch);
    const auto full = parameters(direction_forward, direction_right, 1.0f, input.pitch);

    const auto hold = input.hold.empty() ? holds_.end() : holds_.find(input.hold);
    const LocomotionSet& set = hold != holds_.end() ? hold->second : unarmed_;
    const int first = input.crouching ? set.crouch_walk : set.walk;
    const int second = input.crouching ? -1 : set.run;
    // The server picks the cycle by speed (sh_animations.lua CalcMainActivity): walk up to
    // 100 units/s, the run cycle above that, and ACT_HL2MP_RUN_FAST (run_all_02) above 200.
    // The hand-over is eased over a few units so the pose does not snap.
    float run_weight = 0.0f;
    float fast_weight = 0.0f;
    if (second >= 0) {
        run_weight = smoothstep(95.0f, 105.0f, speed);
        if (fast_run_ >= 0) fast_weight = smoothstep(195.0f, 205.0f, speed);
    }

    float ground = animation_.ground_speed(first, full);
    float duration = animation_.duration(first, actual);
    if (second >= 0) {
        ground += (animation_.ground_speed(second, full) - ground) * run_weight;
        duration += (animation_.duration(second, actual) - duration) * run_weight;
    }
    if (fast_weight > 0.0f) {
        ground += (animation_.ground_speed(fast_run_, full) - ground) * fast_weight;
        duration += (animation_.duration(fast_run_, actual) - duration) * fast_weight;
    }
    const float rate = (speed >= 12.0f && ground > 1.0f)
        ? std::clamp(speed / ground, 0.35f, 3.0f) : 1.0f;
    if (input.grounded && duration > 1e-3f) {
        state.cycle += dt * rate / duration;
        state.cycle -= std::floor(state.cycle);
    }

    // The walk/run blend of a hold type's locomotion set at this cycle.
    const auto locomotion = [&](const LocomotionSet& from, std::vector<BonePose>& out) {
        const int walk = input.crouching ? from.crouch_walk : from.walk;
        const int run = input.crouching ? -1 : from.run;
        animation_.sample(walk, actual, state.cycle, out);
        if (run >= 0 && run_weight > 0.001f) {
            animation_.sample(run, actual, state.cycle, pose_b);
            blend_poses(out, pose_b, run_weight);
        }
        if (fast_weight > 0.001f) {
            std::vector<BonePose> pose_fast;
            animation_.sample(fast_run_, actual, state.cycle, pose_fast);
            blend_poses(out, pose_fast, fast_weight);
        }
    };
    if (input.hold_blend < 0.999f && input.previous_hold != input.hold) {
        // Ease out of the stance the player held before (raising or lowering a gun).
        const auto before = input.previous_hold.empty() ? holds_.end() : holds_.find(input.previous_hold);
        locomotion(before != holds_.end() ? before->second : unarmed_, pose_a);
        std::vector<BonePose> pose_now;
        locomotion(set, pose_now);
        blend_poses(pose_a, pose_now, std::clamp(input.hold_blend, 0.0f, 1.0f));
    } else {
        locomotion(set, pose_a);
    }
    // Gesture-slot sequences play over the body at their own per-bone weights.
    const auto layer_gesture = [&](int sequence, float cycle, float weight) {
        animation_.apply_gesture(pose_a, sequence, actual, cycle, std::min(weight, 1.0f));
    };
    layer_gesture(input.hold_gesture, 0.0f, input.hold_weight);
    if (input.hold_weight > 0.0f && animation_.has_ik(input.hold_gesture))
        reach_with_hand(pose_a, input.hold_gesture, actual, std::min(input.hold_weight, 1.0f));
    if (input.act >= 0) {
        const float length = std::max(animation_.duration(input.act, actual), 0.05f);
        float cycle = input.act_elapsed / length;
        float weight = std::clamp(input.act_elapsed / 0.2f, 0.0f, 1.0f);
        if (input.act_loop) {
            cycle -= std::floor(cycle);
        } else if (cycle < 1.0f) {
            weight = std::min(weight, std::clamp((1.0f - cycle) * length / 0.1f, 0.0f, 1.0f));
        } else {
            weight = 0.0f;
        }
        if (input.act_elapsed >= 0.0f) layer_gesture(input.act, cycle, weight);
    }
    // The reload gesture is layered the same way and holds its last frame while reloading.
    if (input.reload_elapsed >= 0.0f && hold != holds_.end() && set.reload >= 0) {
        const float length = std::max(animation_.duration(set.reload, actual), 0.05f);
        const float cycle = std::clamp(input.reload_elapsed / length, 0.0f, 1.0f);
        if (input.hold_reload || input.reload_elapsed < length) {
            if (animation_.is_delta(set.reload)) {
                std::vector<BonePose> gesture;
                animation_.sample_delta(set.reload, actual, cycle, gesture);
                animation_.apply_delta(pose_a, gesture, 1.0f, upper_body_, set.reload);
            } else {
                layer_gesture(set.reload, cycle, 1.0f);
            }
        }
    }
    // The firing gesture is an additive layer over the upper body (Source plays it in the
    // attack gesture slot), easing out over its last fifth.
    if (input.fire_elapsed >= 0.0f && hold != holds_.end() && set.range >= 0) {
        const float length = std::max(animation_.duration(set.range, actual), 0.05f);
        const float cycle = input.fire_elapsed / length;
        if (cycle < 1.0f) {
            const float fade = std::clamp((1.0f - cycle) / 0.2f, 0.0f, 1.0f);
            if (animation_.is_delta(set.range)) {
                std::vector<BonePose> gesture;
                animation_.sample_delta(set.range, actual, cycle, gesture);
                animation_.apply_delta(pose_a, gesture, fade, upper_body_, set.range);
            } else {
                std::vector<BonePose> gesture;
                animation_.sample(set.range, actual, cycle, gesture);
                poser_.palette(pose_a, gesture, fade, upper_body_, palette);
                return;
            }
        }
    }
    poser_.palette(pose_a, palette);
}

void PlayerAnimator::reach_with_hand(std::vector<BonePose>& pose, int gesture,
                                     const std::vector<float>& parameters, float weight) const {
    const auto& bones = animation_.bones();
    if (head_bone_ < 0 || pose.size() < bones.size()) return;
    // The arm the gesture weights (ph_phone and ph_radio hold the left hand up).
    const auto& weights = animation_.bone_weights(gesture);
    int side = -1;
    for (int candidate = 0; candidate < 2 && side < 0; ++candidate) {
        const int hand = arm_bones_[candidate][2];
        if (hand >= 0 && (weights.empty() || (static_cast<std::size_t>(hand) < weights.size() && weights[hand] > 0.0f)))
            side = candidate;
    }
    if (side < 0) return;
    const int upper = arm_bones_[side][0], fore = arm_bones_[side][1], hand = arm_bones_[side][2];
    if (upper < 0 || fore < 0 || hand < 0 || bones[fore].parent != upper || bones[hand].parent != fore) return;

    // Where the gesture alone puts the hand, relative to the head.
    std::vector<BonePose> alone;
    animation_.sample(gesture, parameters, 0.0f, alone);
    const auto authored = model_space(bones, alone);
    const Rigid relative = compose(inverse(authored[head_bone_]), authored[hand]);

    const auto world = model_space(bones, pose);
    const Rigid target = compose(world[head_bone_], relative);
    const float* u = world[upper].p;
    const float* f = world[fore].p;
    const float* h = world[hand].p;
    float goal[3];
    for (int axis = 0; axis < 3; ++axis) goal[axis] = h[axis] + (target.p[axis] - h[axis]) * weight;

    // Two-bone reach: keep the bone lengths and the elbow on the side it already bends to.
    const float upper_vec[3]{f[0] - u[0], f[1] - u[1], f[2] - u[2]};
    const float fore_vec[3]{h[0] - f[0], h[1] - f[1], h[2] - f[2]};
    const float a = length3(upper_vec), b = length3(fore_vec);
    float to_goal[3]{goal[0] - u[0], goal[1] - u[1], goal[2] - u[2]};
    float d = length3(to_goal);
    if (a < 1e-3f || b < 1e-3f || d < 1e-3f) return;
    const float dir[3]{to_goal[0] / d, to_goal[1] / d, to_goal[2] / d};
    d = std::clamp(d, std::fabs(a - b) + 0.01f, a + b - 0.01f);
    const float along = upper_vec[0] * dir[0] + upper_vec[1] * dir[1] + upper_vec[2] * dir[2];
    float pole[3]{upper_vec[0] - dir[0] * along, upper_vec[1] - dir[1] * along, upper_vec[2] - dir[2] * along};
    if (length3(pole) < 1e-3f) { pole[0] = 0.0f; pole[1] = 0.0f; pole[2] = -1.0f; }
    {
        const float p_along = pole[0] * dir[0] + pole[1] * dir[1] + pole[2] * dir[2];
        for (int axis = 0; axis < 3; ++axis) pole[axis] -= dir[axis] * p_along;
        const float n = std::max(length3(pole), 1e-5f);
        for (float& value : pole) value /= n;
    }
    const float x = (a * a - b * b + d * d) / (2.0f * d);
    const float y = std::sqrt(std::max(a * a - x * x, 0.0f));
    const float elbow[3]{u[0] + dir[0] * x + pole[0] * y, u[1] + dir[1] * x + pole[1] * y,
                         u[2] + dir[2] * x + pole[2] * y};
    const float reach_end[3]{u[0] + dir[0] * d, u[1] + dir[1] * d, u[2] + dir[2] * d};

    // Upper arm: turn it so the elbow lands on the solved point.
    float turn_upper[4];
    const float new_upper_vec[3]{elbow[0] - u[0], elbow[1] - u[1], elbow[2] - u[2]};
    rotation_between(upper_vec, new_upper_vec, turn_upper);
    float upper_world[4];
    quat_multiply(turn_upper, world[upper].q, upper_world);
    // Forearm: carried by the upper arm, then turned so the hand lands on the goal.
    float fore_carried[4];
    quat_multiply(turn_upper, world[fore].q, fore_carried);
    float carried_fore_vec[3];
    quat_rotate(turn_upper, fore_vec, carried_fore_vec);
    const float new_fore_vec[3]{reach_end[0] - elbow[0], reach_end[1] - elbow[1], reach_end[2] - elbow[2]};
    float turn_fore[4];
    rotation_between(carried_fore_vec, new_fore_vec, turn_fore);
    float fore_world[4];
    quat_multiply(turn_fore, fore_carried, fore_world);
    // Hand: the gesture's orientation relative to the head, eased in with the gesture.
    float hand_carried[4], hand_temp[4];
    quat_multiply(turn_upper, world[hand].q, hand_temp);
    quat_multiply(turn_fore, hand_temp, hand_carried);
    float hand_world[4];
    quat_slerp(hand_carried, target.q, weight, hand_world);

    // Back to parent-relative rotations.
    const int shoulder = bones[upper].parent;
    float parent_inverse[4];
    if (shoulder >= 0) {
        quat_conjugate(world[shoulder].q, parent_inverse);
        quat_multiply(parent_inverse, upper_world, pose[upper].quat);
    } else {
        std::copy(upper_world, upper_world + 4, pose[upper].quat);
    }
    quat_conjugate(upper_world, parent_inverse);
    quat_multiply(parent_inverse, fore_world, pose[fore].quat);
    quat_conjugate(fore_world, parent_inverse);
    quat_multiply(parent_inverse, hand_world, pose[hand].quat);
}

float PlayerAnimator::sequence_seconds(int sequence) const {
    if (sequence < 0 || static_cast<std::size_t>(sequence) >= animation_.sequence_count()) return 0.0f;
    return animation_.duration(sequence, std::vector<float>(animation_.pose_parameter_count(), 0.0f));
}

void PlayerAnimator::ragdoll_palette(const std::vector<int>& solid_to_bone,
                                     const std::vector<float>& pos, const std::vector<float>& ang,
                                     const float origin[3], std::vector<Matrix3x4>& palette) const {
    std::vector<Matrix3x4> world(poser_.bone_count());
    std::vector<bool> driven(poser_.bone_count(), false);
    for (std::size_t solid = 0; solid < solid_to_bone.size(); ++solid) {
        const int bone = solid_to_bone[solid];
        if (bone < 0 || static_cast<std::size_t>(bone) >= world.size()
            || solid * 3 + 2 >= pos.size() || solid * 3 + 2 >= ang.size()) {
            continue;
        }
        const float at[3]{pos[solid * 3] - origin[0], pos[solid * 3 + 1] - origin[1],
                          pos[solid * 3 + 2] - origin[2]};
        const float angles[3]{ang[solid * 3], ang[solid * 3 + 1], ang[solid * 3 + 2]};
        world[static_cast<std::size_t>(bone)] = matrix_from_source_angles(at, angles);
        driven[static_cast<std::size_t>(bone)] = true;
    }
    poser_.palette_from_world(world, driven, palette);
}

} // namespace gmod::source::model
