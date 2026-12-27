#include "../src/Orbit.Dashboard/PanelModel.h"
#include "../src/Orbit.Dashboard/PanelRefresh.h"
#include "../src/Orbit.Dashboard/LivePacket.h"
#include <cstdlib>
#include <iostream>

namespace {
using namespace orbit;

// Keep checks active in release builds.
#define CHECK(expr) do { if (!(expr)) { \
    std::cerr << "DashboardTests.cpp:" << __LINE__ << " failed: " #expr "\n"; \
    std::exit(EXIT_FAILURE); \
} } while (false)

constexpr auto demo = "state 7 1 1 1 0 1 0 2 1 5 82 0 1 2 1 A123 2 5 64 0 0 2 1 B456";

struct Panel : Model {
    Tick now{100};
    Panel() { visibility(true, now); receive(demo, now); }

    std::string point(std::string_view event, Rect r) {
        return pointer(event, r.x + r.w / 2, r.y + r.h / 2, now);
    }
    std::string click(Rect r) {
        CHECK(point("down", r).empty());
        return point("up", r);
    }
};

void staticPresentation() {
    PanelRefresh refresh;
    refresh.open(100);
    CHECK(refresh.deferUntil == 350 && !refresh.request(599));
    CHECK(refresh.request(600) && !refresh.request(601));
    CHECK(refresh.request(2100)); // Lost initial response. No pointer required.
    CHECK(refresh.present(2110,true) && !refresh.deferUntil);
    CHECK(!refresh.present(2209,false) && refresh.present(2210,false));
    CHECK(!refresh.present(2509,false) && refresh.present(2510,false));
    CHECK(!refresh.present(4009,false) && refresh.present(4010,false));
    CHECK(refresh.present(4011,true)); // Never rate-limit genuine input or motion.
    refresh.open(4100);
    CHECK(!refresh.request(4110) && refresh.present(4110,true));
    CHECK(refresh.present(4210,false));
}

void snapshots() {
    Panel p;
    CHECK(p.state.connected() == 2 && p.enabled(Action::Find));
    const auto before = p.state;
    const auto received = p.received;
    ++p.now;
    for (auto line : {"", "unknown 8", "state 6 1 1 1 0 1 0 0", "state 8 1 1 1 0 1 0 6",
                      "state 8 1 1 1 0 1 0 1", "state 8 1 1 1 0 1 0 0 extra",
                      "state 8 1 1 1 0 1 0 1 1 5 101 0 1 2 1 A123",
                      "state 8 1 1 1 0 1 0 1 1 5 50 0 1 2 1 !123"}) {
        p.receive(line, p.now);
        CHECK(p.state == before && p.received == received);
    }
    p.receive(demo, p.now); // An identical heartbeat still renews freshness.
    CHECK(p.click(p.off(0)).empty() && p.modal == Action::Off);
    p.now += 6999;
    p.tick(p.now);
    CHECK(p.enabled(Action::Off) && p.modal == Action::Off);
    ++p.now;
    CHECK(p.click(p.confirm).empty());
    CHECK(!p.state.generation && !p.enabled(Action::Off) && p.modal == Action::None);
}

void confirmation() {
    Panel p;
    CHECK(p.click(p.off(1)).empty() && p.modal == Action::Off && p.selected == 1);
    CHECK(p.click(p.off(1)).empty()); // A double click must not confirm.
    p.receive("state 7 1 1 1 0 1 0 2 1 5 82 0 1 2 1 A123 2 4 63 0 0 2 1 B456", ++p.now);
    CHECK(p.modal == Action::Off && p.state.rows[1].battery == 63);
    CHECK(p.click(p.confirm) == "off 7 1\n");
    CHECK(!p.enabled(Action::Find) && p.click(p.group).empty());
    p.receive("notice 1 Done", ++p.now);
    CHECK(p.enabled(Action::Find) && p.message == L"Done");

    CHECK(p.click(p.group).empty() && p.modal == Action::All);
    CHECK(p.point("down", p.confirm).empty() && p.pressed.action == Action::Confirm);
    p.receive("state 8 1 1 1 0 1 0 2 1 5 82 0 1 2 1 A123 2 5 63 0 0 2 1 B789", ++p.now);
    CHECK(p.modal == Action::None && p.pressed.action == Action::None);
    CHECK(p.point("up", p.confirm).empty());
    CHECK(p.click(p.group).empty() && p.click(p.confirm) == "all 8 0\n");
}

void controls() {
    Panel p;
    CHECK(p.point("down", p.find(0)).empty() && p.pressed.action == Action::Find);
    CHECK(p.point("move", p.off(0)).empty());
    CHECK(p.point("up", p.find(0)).empty());
    CHECK(p.click(p.find(0)) == "find 7 0\n");
    p.receive("notice 9 Invalid severity", ++p.now);
    CHECK(p.pendingUntil && p.click(p.reset).empty());
    p.receive("notice 0 Found", ++p.now);
    CHECK(p.click(p.reset).empty());
    p.receive("state 8 1 1 1 0 1 0 2 1 0 -1 0 -1 0 0 A123 2 5 64 0 0 2 1 B456", ++p.now);
    CHECK(p.click(p.find(0)).empty() && p.click(p.off(0)).empty());
    CHECK(p.click(p.find(1)) == "find 8 1\n");
    p.receive("notice 0 Found", ++p.now);
    CHECK(p.click(p.reset) == "reset 8 0\n");
    p.receive("notice 0 Reset", ++p.now);
    p.receive("state 9 1 0 1 0 0 1 0", ++p.now);
    CHECK(!p.enabled(Action::All) && !p.enabled(Action::Find));
    CHECK(p.click(p.group) == "start 9 0\n");
}

void fiveRows() {
    Panel p;
    p.receive("state 9 0 1 1 0 1 0 5 1 5 99 0 1 1 1 - 2 5 92 0 0 2 1 - 3 3 12 1 0 1 1 - "
              "4 5 80 0 0 4 1 - 5 4 15 0 0 3 1 -", ++p.now);
    CHECK(p.state.connected() == 5);
    for (int i = 0; i < p.state.count; ++i) {
        CHECK(p.point("down",p.off(i)).empty());
        CHECK(p.point("up",p.off((i+1)%5)).empty() && p.modal == Action::None);
        CHECK(p.click(p.off(i)).empty() && p.modal == Action::Off);
        CHECK(p.click(p.off(i)).empty() && p.modal == Action::Off);
        CHECK(p.click(p.confirm) == "off 9 " + std::to_string(i) + "\n");
        p.receive("notice 1 Done",++p.now);
    }
    CHECK(p.click(p.reset).empty());
}

void tabsAndHover() {
    Panel p;
    CHECK(p.point("move",p.find(1)).empty());
    CHECK(p.hover.action == Action::Find && p.hover.row == 1);
    CHECK(p.click(p.find(1)) == "find 7 1\n");
    p.receive("notice 1 Found",++p.now);
    p.tick(p.now);
    CHECK(p.hover.action == Action::Find && p.hover.row == 1);
    p.receive("state 8 1 1 1 0 1 0 2 1 5 88 0 1 2 1 - 2 5 82 0 0 2 1 -",++p.now);
    p.tick(p.now);
    CHECK(p.hover.action == Action::Find && p.hover.row == 1);
    CHECK(p.point("cancel",p.find(1)).empty());
    p.tick(p.now);
    CHECK(p.hover.action == Action::None);
    CHECK(p.click(p.liveTab) == "live 1\n" && p.live());
    CHECK(p.click(p.off(0)).empty() && p.modal == Action::None);
    CHECK(p.click(p.group).empty() && p.modal == Action::None);
    CHECK(p.click(p.top).empty() && p.cameraAction == Action::Top);
    CHECK(p.click(p.fit).empty() && p.cameraAction == Action::Fit);
    CHECK(p.click(p.trackersTab) == "live 0\n" && !p.live());
    CHECK(p.click(p.off(0)).empty() && p.modal == Action::Off);
    CHECK(p.click(p.liveTab).empty() && !p.live());
}

void oscSnapshots() {
    Panel p;
    CHECK(p.click(p.oscTab).empty() && p.page == Action::OscTab);
    CHECK(!p.enabled(Action::Osc) && p.click(p.osc).empty());
    p.receive("osc 1 0 0 - 0", ++p.now);
    CHECK(!p.oscPort && !p.enabled(Action::Osc));
    p.receive("osc 2 4 0 127.0.0.1 9000", ++p.now);
    CHECK(p.oscAddress == "127.0.0.1" && p.oscPort == 9000 && p.click(p.osc).empty());
    const auto until = p.oscUntil;
    for (auto line : {"osc", "osc 0 1 0 127.0.0.1 9000", "osc 1 1 0 127.0.0.1 9000",
                      "osc 2 1 0 127.0.0.1 9000", "osc 2 4 0 127.0.0.1 9001",
                      "osc 2 4 0 10.0.0.1 9000", "osc 3 2 0", "osc 3 0 0 127.0.0.1 9000",
                      "osc 3 1 0 - 0", "osc 3 2 0 1.2.3 9000", "osc 3 2 0 255.256.0.0 9000",
                      "osc 3 2 0 1.2.3.4.5 9000", "osc 3 2 0 1.2.03.4 9000",
                      "osc 3 2 0 127.0.0.1 0", "osc 3 2 0 127.0.0.1 65536",
                      "osc 3 -1 0 127.0.0.1 9000", "osc 3 5 0 127.0.0.1 9000",
                      "osc 3 1 1 127.0.0.1 9000", "osc 3 2 -1 127.0.0.1 9000",
                      "osc 3 2 32 127.0.0.1 9000", "osc 3 2 1 127.0.0.1 9000 extra",
                      "osc 2147483648 2 1 127.0.0.1 9000"}) {
        p.receive(line, ++p.now);
        CHECK(p.oscEpoch == 2 && p.oscUntil == until && !p.enabled(Action::Osc));
    }
    p.receive("osc 3 1 0 127.0.0.1 9000", ++p.now);
    p.tick(p.now);
    CHECK(p.hover.action == Action::Osc);
    CHECK(p.point("down", p.osc).empty());
    p.receive("osc 4 1 0 192.168.1.2 65535", ++p.now); // Destination changed during a press.
    CHECK(p.point("up", p.osc).empty());
    CHECK(p.point("down", p.osc).empty() && p.point("cancel", p.osc).empty());
    CHECK(p.point("up", p.osc).empty());
    CHECK(p.click(p.osc) == "osc 4 1\n" && p.oscState == OscState::Off);
    CHECK(p.oscPendingUntil && !p.pendingUntil && !p.enabled(Action::Find));
    p.receive("osc 4 1 0 192.168.1.2 65535", ++p.now); // Heartbeat, not an acknowledgement.
    p.receive("notice 1 Found", ++p.now);
    CHECK(p.oscPendingUntil && p.click(p.osc).empty());
    p.receive("osc 5 2 0 192.168.1.2 65535", ++p.now);
    p.tick(p.now);
    CHECK(!p.oscPendingUntil && p.hover.action == Action::Osc && p.oscState == OscState::On);
    CHECK(p.point("down", p.osc).empty());
    p.receive("osc 5 2 17 192.168.1.2 65535", ++p.now);
    CHECK(p.sending(1) && !p.sending(2) && p.sending(5) && !p.sending(0) && !p.sending(256));
    CHECK(p.point("up", p.osc) == "osc 5 0\n");
    CHECK(p.click(p.osc).empty() && p.oscState == OscState::On);
    p.now = p.oscPendingUntil;
    CHECK(p.click(p.osc) == "osc 5 0\n"); // Explicit retry after timeout.
    p.receive("osc 6 3 0 192.168.1.2 65535", ++p.now);
    CHECK(p.oscState == OscState::Error && !p.oscPendingUntil && p.enabled(Action::Osc));
}

void oscIsolation() {
    Panel p;
    p.receive("osc 8 2 1 127.0.0.1 9000", ++p.now);
    CHECK(!p.enabled(Action::Osc) && p.click(p.group).empty() && p.modal == Action::All);
    CHECK(p.click(p.oscTab).empty() && p.page == Action::Trackers);
    CHECK(p.point("down", p.confirm).empty());
    p.receive("osc 9 2 0 127.0.0.1 9000", ++p.now);
    CHECK(p.point("up", p.confirm) == "all 7 0\n");
    CHECK(p.click(p.oscTab).empty() && p.page == Action::OscTab);
    CHECK(p.click(p.find(0)).empty() && p.click(p.off(0)).empty() && p.modal == Action::None);
    CHECK(!p.enabled(Action::All) && !p.enabled(Action::Top) && !p.enabled(Action::Reset));
    CHECK(p.pendingUntil && p.point("down", p.osc).empty());
    p.receive("state 8 1 1 1 1 0 0 0", ++p.now); // Hardware busy as the user stops OSC.
    CHECK(p.point("up", p.osc) == "osc 9 0\n");
    p.receive("osc 10 1 0 127.0.0.1 9000", ++p.now);
    CHECK(p.pendingUntil && !p.oscPendingUntil && !p.enabled(Action::Osc));
    p.receive("notice 1 Done", ++p.now);
    CHECK(!p.pendingUntil && !p.enabled(Action::Osc));
    p.receive("osc 11 2 0 127.0.0.1 9000", ++p.now);
    CHECK(p.enabled(Action::Osc) && p.click(p.liveTab) == "live 1\n" && p.live());
    CHECK(!p.enabled(Action::Osc) && p.click(p.osc).empty());
    p.receive("osc 11 2 2 127.0.0.1 9000", ++p.now);
    CHECK(p.click(p.oscTab) == "live 0\n" && p.page == Action::OscTab && p.sending(2));
    CHECK(p.click(p.oscTab).empty() && p.click(p.trackersTab).empty() && p.page == Action::Trackers);
    CHECK(p.click(p.oscTab).empty() && p.click(p.osc) == "osc 11 0\n");
    p.visibility(false, ++p.now);
    p.receive("osc 12 1 0 127.0.0.1 9000", ++p.now);
    CHECK(!p.oscUntil && !p.oscPendingUntil);
    p.visibility(true, ++p.now);
    p.receive(demo, ++p.now);
    CHECK(p.page == Action::OscTab && p.click(p.osc).empty());
    p.receive("osc 12 1 0 127.0.0.1 9000", ++p.now);
    p.now += 6000;
    p.receive(demo, p.now);
    CHECK(p.point("down", p.osc).empty());
    p.now += 1000;
    CHECK(p.point("up", p.osc).empty() && !p.oscUntil && !p.enabled(Action::Osc));
    p.receive("osc 12 1 0 127.0.0.1 9000", ++p.now);
    CHECK(p.enabled(Action::Osc));
    p.now += 6000;
    CHECK(p.click(p.osc).empty() && !p.oscUntil && !p.state.generation);
}

void poses() {
    Panel p;
    LivePacket data;
    CHECK(data.parse("poses 7 3 0.4 1 1 0.1 1.2 -0.1 0 0 0 1",p.state,p.now));
    CHECK(data.count == 1 && data.session == 3 && data.floor == .4f && !data.floorTracker);
    CHECK(data.parse("poses 7 3 0.38 0 3",p.state,p.now)); // Source need not still be tracking.
    CHECK(data.floorTracker == 3 && data.floor == .38f && !data.count);
    CHECK(data.parse("poses 7 3 0.0 1 1 0.1 1.2 -0.1 0 0 0 1 1",p.state,p.now));
    CHECK(data.floorTracker == 1 && data.floor == 0.f && data.count == 1);
    for (auto bad : {"poses 6 3 - 0", "poses 7 0 - 1 1 0 0 0 0 0 0 1",
         "poses 7 3 - 1 3 0 0 0 0 0 0 1", "poses 7 3 NaN 0",
         "poses 7 3 - 0 1", "poses 7 3 0.4 0 0", "poses 7 3 0.4 0 6", "poses 7 3 0.4 0 2 1",
         "poses 7 3 - 1 1 0 0 0 0 0 0 0", "poses 7 3 - 1 1 nan 0 0 0 0 0 1",
         "poses 7 3 - 2 1 0 0 0 0 0 0 1 1 0 0 0 0 0 0 1"})
        CHECK(!data.parse(bad,p.state,p.now+20) && data.count == 1);
    CHECK(data.expire(p.now+501) && data.count == 0);
    CHECK(data.parse("poses 7 0 - 0",p.state,p.now+510) && !data.floor && !data.floorTracker);
}

void floorCapture() {
    Panel p;
    CHECK(p.click(p.liveTab) == "live 1\n" && p.click(p.floor).empty());
    p.livePoses(3, p.now);
    CHECK(p.enabled(Action::Floor) && p.point("down", p.floor).empty());
    p.now += Model::poseLifetime + 1;
    CHECK(p.point("up", p.floor).empty() && !p.enabled(Action::Floor));
    p.livePoses(3, p.now);
    CHECK(p.point("down", p.floor).empty());
    p.livePoses(4, ++p.now); // Service session changed before release.
    CHECK(p.point("up", p.floor).empty());
    CHECK(p.point("down", p.floor).empty());
    p.livePoses(0, ++p.now); // Tracking lost or scene failed.
    CHECK(p.point("up", p.floor).empty() && !p.enabled(Action::Floor));
    p.livePoses(4, ++p.now);
    CHECK(p.point("down", p.floor).empty());
    p.receive("state 8 1 1 1 0 1 0 1 1 5 82 0 1 2 1 A123", ++p.now);
    CHECK(p.point("up", p.floor).empty() && !p.enabled(Action::Floor));
    p.livePoses(4, ++p.now);
    CHECK(p.point("down", p.floor).empty());
    p.livePoses(4, ++p.now); // A fresh pose in the same session preserves a press.
    CHECK(p.point("up", p.floor) == "floor 8 4\n");
    CHECK(p.floorPendingUntil && !p.toastUntil && p.click(p.floor).empty());
    p.receive("notice 1 Floor set from Tracker 1.", ++p.now);
    CHECK(!p.floorPendingUntil && p.toastUntil && p.message == L"Floor set from Tracker 1.");
    CHECK(p.click(p.floor) == "floor 8 4\n");
    p.receive("notice 2 Floor not set. Try again.", ++p.now);
    CHECK(p.toastUntil && p.level == 2 && p.enabled(Action::Floor));
    CHECK(p.click(p.floor) == "floor 8 4\n");
    CHECK(p.click(p.trackersTab) == "live 0\n" && !p.toastUntil && !p.floorPendingUntil);
    CHECK(p.click(p.find(0)) == "find 8 0\n");
    p.receive("notice 1 Floor set from Tracker 1.", ++p.now);
    CHECK(!p.toastUntil && p.pendingUntil);
    CHECK(p.click(p.liveTab) == "live 1\n" && !p.enabled(Action::Floor));
    p.livePoses(4, ++p.now);
    CHECK(p.click(p.floor).empty()); // A tracker command is still pending.
    p.receive("notice 1 Found", ++p.now);
    CHECK(!p.toastUntil && !p.pendingUntil && p.enabled(Action::Floor));
    p.receive("state 9 1 1 1 1 0 0 1 1 5 82 0 1 2 1 A123", ++p.now);
    p.livePoses(4, ++p.now);
    CHECK(!p.enabled(Action::Floor) && p.click(p.floor).empty());
}

void lockAndVisibility() {
    Panel p;
    CHECK(p.click(p.group).empty() && p.modal == Action::All);
    p.receive("state 7 1 1 1 2 1 0 2 1 5 82 0 1 2 1 A123 2 5 64 0 0 2 1 B456", ++p.now);
    CHECK(p.modal == Action::None && !p.enabled(Action::All));
    CHECK(!p.enabled(Action::Find) && !p.enabled(Action::Off) && !p.enabled(Action::Reset));
    p.receive(demo, ++p.now);
    CHECK(p.click(p.group).empty() && p.click(p.cancel).empty() && p.modal == Action::None);
    CHECK(p.click(p.off(0)).empty() && p.point("down", p.confirm).empty());
    p.visibility(false, ++p.now);
    p.receive(demo, ++p.now);
    CHECK(!p.state.generation && !p.confirmUntil && p.pressed.action == Action::None);
    p.visibility(true, ++p.now);
    CHECK(!p.enabled(Action::Find));
    p.receive("state 1 0 1 1 0 1 0 1 1 5 70 0 1 2 1 -", ++p.now);
    CHECK(!p.enabled(Action::Reset) && p.enabled(Action::Find));
    CHECK(p.point("up", p.confirm).empty());
}
} // namespace

int main() {
    staticPresentation();
    snapshots();
    confirmation();
    controls();
    fiveRows();
    tabsAndHover();
    oscSnapshots();
    oscIsolation();
    poses();
    floorCapture();
    lockAndVisibility();
    std::cout << "Dashboard model tests passed.\n";
}
