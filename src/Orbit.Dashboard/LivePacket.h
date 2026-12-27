#pragma once
#include "PanelModel.h"
#include "LiveScene.h"
#include <charconv>
#include <cmath>

namespace orbit {
// Each pose is bound to an inventory revision and a tracker service session.
// Reject the entire packet on a duplicate, unexpected number or invalid pose.
struct LivePacket {
    std::array<LivePoseVR,5> poses{};
    std::optional<float> floor;
    int count{}, session{}, floorTracker{};
    Model::Tick received{};

    bool parse(const std::string& line, const Snapshot& state, Model::Tick now) {
        if (line.size() > 768 || !line.starts_with("poses ") || !state.generation) return false;
        std::istringstream input(line.substr(6));
        LivePacket next;
        int64_t revision{};
        std::string height;
        if (!(input >> revision >> next.session >> height >> next.count) || revision != state.generation ||
            next.session < 0 || next.count < 0 || next.count > 5 || (next.count && !next.session)) return false;
        if (height != "-") {
            float value = 0;
            auto end = height.data()+height.size();
            const auto parsed = std::from_chars(height.data(),end,value);
            if (parsed.ec != std::errc{} || parsed.ptr != end || !valid(value)) return false;
            next.floor = value;
        }
        int mask = 0;
        for (int i=0; i<next.count; ++i) {
            auto& p = next.poses[i];
            if (!(input >> p.number >> p.x >> p.y >> p.z >> p.qx >> p.qy >> p.qz >> p.qw) ||
                p.number < 1 || p.number > 5 || (mask & (1<<p.number)) ||
                !valid(p.x) || !valid(p.y) || !valid(p.z)) return false;
            const float norm = p.qx*p.qx + p.qy*p.qy + p.qz*p.qz + p.qw*p.qw;
            if (!(norm > .99f && norm < 1.01f)) return false;
            if (std::none_of(state.rows.begin(),state.rows.end(),[&](const Tracker& t) {
                return t.number == p.number && t.connected() && t.status != int(Status::NoPose);
            })) return false;
            mask |= 1<<p.number;
        }
        // The source of a captured floor may since have gone offline. Older
        // senders provide only the height and omit the trailing tracker number.
        if (!(input >> std::ws).eof() &&
            (!next.floor || !(input >> next.floorTracker) || next.floorTracker < 1 ||
             next.floorTracker > 5 || !(input >> std::ws).eof())) return false;
        next.received = now;
        *this = next;
        return true;
    }

    bool expire(Model::Tick now) {
        if (!count || now-received <= Model::poseLifetime) return false;
        *this = {};
        return true;
    }
private:
    static bool valid(float n) { return std::isfinite(n) && std::abs(n) < 10000.f; }
};
} // namespace orbit
