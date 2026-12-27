#pragma once
#include <cstdint>

namespace orbit {
// Rendering is change-driven. Present the current texture again during the
// dashboard transition and occasionally while idle, without redrawing it.
struct PanelRefresh {
    using Tick = uint64_t;
    Tick deferUntil{}, requestAt{}, firstFrame{}, presentAt{};

    void open(Tick now) {
        deferUntil = now + 250;
        requestAt = now + 500;
        firstFrame = presentAt = 0;
    }
    bool request(Tick now) {
        if (now < requestAt) return false;
        requestAt = now + 1500;
        return true;
    }
    bool present(Tick now, bool changed) {
        if (!changed && now < presentAt) return false;
        if (!firstFrame) firstFrame = now;
        deferUntil = 0;
        auto age = now - firstFrame;
        presentAt = age < 100 ? firstFrame + 100 : age < 400 ? firstFrame + 400 : now + 1500;
        return true;
    }
};
}
