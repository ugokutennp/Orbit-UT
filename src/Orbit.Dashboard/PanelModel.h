#pragma once
#include <algorithm>
#include <array>
#include <charconv>
#include <cstdint>
#include <sstream>
#include <string>
#include <string_view>

namespace orbit {
struct Rect {
    int x, y, w, h;
    bool contains(int px, int py) const { return px >= x && py >= y && px < x+w && py < y+h; }
};

enum class Action { None, Start, All, Find, Off, Cancel, Confirm, Reset, Trackers, Live, Fit, Top, View, OscTab, Osc, Floor };

struct Target {
    Action action{};
    int row{};
    bool operator==(const Target&) const = default;
};

enum class Status { Offline, Searching, Linked, Connected, NoPose, Tracking, Paired };
enum class OscState { Unavailable, Off, On, Error, Blocked };

inline bool validAddress(std::string_view address) {
    for (int i = 0; i < 4; ++i) {
        const auto part = address.substr(0,address.find('.'));
        unsigned octet{};
        const auto end = part.data()+part.size();
        if (part.empty() || part.size() > 3 || (part.size() > 1 && part.front() == '0') ||
            std::from_chars(part.data(),end,octet).ptr != end || octet > 255) return false;
        if (i == 3) return part.size() == address.size();
        if (part.size() == address.size()) return false;
        address.remove_prefix(part.size()+1);
    }
    return false;
}

struct Tracker {
    int number{}, status{}, battery{-1}, role{-1}, map{};
    bool charging{}, control{};
    std::string suffix;
    bool connected() const { return status >= int(Status::Connected) && status <= int(Status::Tracking); }
    bool operator==(const Tracker&) const = default;
};

// Only the parent knows the identities, addresses and real command targets. An
// index is meaningful within a single generation of the parent's inventory.
struct Snapshot {
    int64_t generation{};
    bool demo{}, server{}, all{}, start{};
    int dongle{-1}, lock{}, count{};
    std::array<Tracker, 5> rows;
    bool operator==(const Snapshot&) const = default;

    int connected() const {
        return int(std::count_if(rows.begin(), rows.end(), [](const auto& t){ return t.connected(); }));
    }

    bool read(std::istream& in) {
        if (!(in >> generation >> demo >> server >> dongle >> lock >> all >> start >> count) ||
            generation <= 0 || count < 0 || count > int(rows.size()) ||
            dongle < -1 || dongle > 1 || lock < 0 || lock > 6) return false;
        for (int i = 0; i < count; ++i) {
            auto& t = rows[i];
            if (!(in >> t.number >> t.status >> t.battery >> t.charging >> t.role >> t.map >> t.control >> t.suffix) ||
                t.number < 1 || t.number > 256 || t.status < 0 || t.status > int(Status::Paired) ||
                t.battery < -1 || t.battery > 100 || t.role < -1 || t.role > 1 || t.map < 0 || t.map > 4) return false;
            if (t.suffix == "-") t.suffix.clear();
            else if (t.suffix.size() != 4 || t.suffix.find_first_not_of(
                "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789") != std::string::npos) return false;
        }
        return (in >> std::ws).eof();
    }
};

struct Model {
    using Tick = uint64_t;
    Snapshot state;
    bool shown{}, dirty{true};
    Action page{Action::Trackers};
    bool live() const { return page == Action::Live; }
    int pointerX{-1}, pointerY{-1};
    Action cameraAction{};
    Tick received{}, toastUntil{}, pendingUntil{}, confirmUntil{};
    static constexpr Tick poseLifetime = 500;
    Tick poseReceived{}, floorPendingUntil{};
    int poseSession{};
    Tick oscUntil{}, oscPendingUntil{};
    int oscEpoch{}, oscMask{}, oscPort{};
    std::string oscAddress;
    OscState oscState{};
    int level{}, selected{};
    std::wstring message;
    Target hover{}, pressed{};
    Action modal{};
    static constexpr Rect group{1474, 1069, 374, 98}, reset{526, 26, 264, 88};
    static constexpr Rect osc = group;
    static constexpr Rect cancel{496, 684, 450, 112}, confirm{974, 684, 450, 112};
    static constexpr int listTop = 249;
    static constexpr Rect trackersTab{55,126,251,104}, liveTab{337,126,153,104}, oscTab{521,126,153,104};
    static constexpr Rect view{72,listTop,1776,770};
    static constexpr Rect floor{1036,1069,282,98}, top{1338,1069,224,98}, fit{1582,1069,266,98};
    int rowHeight() const { return state.count > 4 ? 154 : 192; }
    int mid(int i) const { return listTop + (2*i+1)*rowHeight()/2; }
    Rect find(int i) const { return {1214, mid(i)-51, 240, 102}; }
    Rect off(int i) const { return {1474, mid(i)-51, 334, 102}; }
    bool sending(int number) const {
        return oscUntil && number >= 1 && number <= 5 && (oscMask & (1 << (number-1)));
    }

    // A press cannot span a tracking gap or a tracker service restart.
    // Pass zero when Live has lost all poses or failed to render.
    void livePoses(int session, Tick now) {
        if (!shown || !live() || !state.generation || session < 1) session = 0;
        if (session != poseSession || (poseSession && now-poseReceived > poseLifetime)) {
            if (pressed.action == Action::Floor) pressed = {};
            dirty = true;
        }
        poseSession = session;
        poseReceived = now;
    }

    void invalidateInput() {
        modal = Action::None;
        hover = pressed = {};
        confirmUntil = 0;
        dirty = true;
    }

    void visibility(bool value, Tick now) {
        shown = value;
        pointerX = pointerY = -1;
        cameraAction = Action::None;
        invalidateInput();
        state = {};
        pendingUntil = toastUntil = 0;
        poseSession = 0;
        floorPendingUntil = 0;
        oscUntil = oscPendingUntil = 0;
        oscEpoch = oscMask = oscPort = 0;
        oscAddress.clear();
        oscState = OscState::Unavailable;
        received = now;
    }

    void notify(int severity, const std::wstring& text, Tick now) {
        toastUntil = now + (severity == 2 ? 5000 : 3400);
        level = severity;
        message = text;
        dirty = true;
    }

    void receive(const std::string& line, Tick now) {
        if (!shown || line.empty() || line.size() > 768) return;
        std::istringstream in(line);
        std::string kind;
        in >> kind;
        if (kind == "osc") {
            int epoch, mode, mask, port;
            std::string address;
            if (!state.generation || !(in >> epoch >> mode >> mask >> address >> port) || !(in >> std::ws).eof() ||
                epoch <= 0 || epoch < oscEpoch || mode < 0 || mode > int(OscState::Blocked) ||
                mask < 0 || mask > 31 || (mask && mode != int(OscState::On)) ||
                (mode == 0 ? address != "-" || port != 0 : port < 1 || port > 65535 || !validAddress(address)) ||
                (epoch == oscEpoch && (OscState(mode) != oscState || oscPort != port || oscAddress != address))) return;
            // Active routes may fluctuate during a press. Only a new OSC
            // epoch changes what a click does or acknowledges an OSC request.
            if (epoch != oscEpoch) {
                if (pressed.action == Action::Osc) pressed = {};
                oscPendingUntil = 0;
                oscEpoch = epoch;
                oscState = OscState(mode);
                oscAddress = std::move(address);
                oscPort = port;
                dirty = true;
            }
            if (!oscUntil || oscMask != mask) dirty = true;
            oscMask = mask;
            oscUntil = now + 7000;
            return;
        }
        if (kind == "notice") {
            int severity = 0;
            std::string text;
            if ((in >> severity) && severity >= 0 && severity <= 2 && std::getline(in >> std::ws, text)) {
                if (text.starts_with("Floor ")) {
                    if (!live() || !floorPendingUntil) return;
                    floorPendingUntil = 0;
                } else {
                    pendingUntil = 0;
                    dirty = true;
                    if (page != Action::Trackers) return;
                }
                notify(severity, std::wstring(text.begin(), text.end()).substr(0, 62), now);
            }
            return;
        }
        Snapshot next;
        if (kind != "state" || !next.read(in) || next.generation < state.generation) return;
        received = now;
        if (state == next) return;
        if (state.generation != next.generation) poseSession = 0;
        if ((state.generation != next.generation || next.lock != state.lock || next.count != state.count) &&
            !(pressed.action == Action::Osc && oscState == OscState::On))
            invalidateInput();
        state = std::move(next);
        if (selected >= state.count) selected = 0;
        dirty = true;
    }

    void tick(Tick now) {
        if (!shown) return;
        if (state.generation && now - received >= 7000) {
            state = {};
            invalidateInput();
            pendingUntil = toastUntil = 0;
            poseSession = 0;
            floorPendingUntil = 0;
            oscUntil = oscPendingUntil = 0;
        }
        if (poseSession && now-poseReceived > poseLifetime) livePoses(0,now);
        if (floorPendingUntil && now >= floorPendingUntil) { floorPendingUntil = 0; dirty = true; }
        if (oscUntil && now >= oscUntil) { oscUntil = oscPendingUntil = 0; dirty = true; }
        if (oscPendingUntil && now >= oscPendingUntil) { oscPendingUntil = 0; dirty = true; }
        if (confirmUntil && now >= confirmUntil) invalidateInput();
        if (pendingUntil && now >= pendingUntil) { pendingUntil = 0; dirty = true; }
        if (toastUntil && now >= toastUntil) { toastUntil = 0; dirty = true; }
        // The laser may be stationary while a request completes or the server
        // refreshes its inventory. Only restore hover, never a pending press.
        if (dirty) {
            const Target target = hit(pointerX,pointerY);
            if (hover != target) {
                hover = target;
                pressed = {};
            }
        }
    }

    bool enabled(Action a, int row = 0) const {
        if (!shown || !state.generation) return false;
        if (a == Action::Trackers || a == Action::Live || a == Action::OscTab) return true;
        if (live()) {
            if (a == Action::Floor) return poseSession && state.server && state.dongle != 0 &&
                !state.lock && modal == Action::None && !pendingUntil && !floorPendingUntil;
            return a == Action::Fit || a == Action::Top || a == Action::View;
        }
        if (page == Action::OscTab) {
            if (a != Action::Osc || !oscUntil || oscPendingUntil) return false;
            if (oscState == OscState::On) return true; // Stopping is independent of hardware controls.
            return !pendingUntil && !state.lock && (oscState == OscState::Off || oscState == OscState::Error);
        }
        if (pendingUntil || state.lock) return false;
        switch (a) {
        case Action::Start: return !state.server && state.start;
        case Action::All: return state.server && state.all && state.connected() > 0;
        case Action::Find:
        case Action::Off: return state.server && row >= 0 && row < state.count &&
            state.rows[row].control && state.rows[row].connected();
        case Action::Reset: return state.demo && std::any_of(state.rows.begin(),state.rows.begin()+state.count,
            [](const Tracker& t){ return t.status == int(Status::Offline); });
        default: return false;
        }
    }

    Target hit(int x, int y) const {
        if (!shown || !state.generation || x < 0 || y < 0) return {};
        if (modal != Action::None) {
            if (confirm.contains(x,y) && enabled(modal,selected)) return {Action::Confirm};
            if (cancel.contains(x,y)) return {Action::Cancel};
            return {};
        }
        if (trackersTab.contains(x,y)) return {Action::Trackers};
        if (liveTab.contains(x,y)) return {Action::Live};
        if (oscTab.contains(x,y)) return {Action::OscTab};
        if (page == Action::OscTab) {
            if (osc.contains(x,y) && enabled(Action::Osc)) return {Action::Osc};
            return {};
        }
        if (live()) {
            if (floor.contains(x,y) && enabled(Action::Floor)) return {Action::Floor};
            if (fit.contains(x,y)) return {Action::Fit};
            if (top.contains(x,y)) return {Action::Top};
            if (view.contains(x,y)) return {Action::View};
            return {};
        }
        for (int i = 0; i < state.count; ++i) {
            if (find(i).contains(x,y) && enabled(Action::Find,i)) return {Action::Find,i};
            if (off(i).contains(x,y) && enabled(Action::Off,i)) return {Action::Off,i};
        }
        const Action bulk = state.server ? Action::All : Action::Start;
        if (group.contains(x,y) && enabled(bulk)) return {bulk};
        if (reset.contains(x,y) && enabled(Action::Reset)) return {Action::Reset};
        return {};
    }

    std::string pointer(std::string_view event, int x, int y, Tick now) {
        tick(now);
        if (!shown) return {};
        pointerX = event == "cancel" ? -1 : x;
        pointerY = event == "cancel" ? -1 : y;
        const auto target = hit(pointerX,pointerY);
        if (hover != target) {
            hover = target;
            pressed = {};
            dirty = true;
        }
        if (event == "down") { pressed = target; dirty = true; }
        if (event != "up" || pressed.action == Action::None) return {};
        pressed = {};
        dirty = true;
        if (target.action == Action::Cancel) { invalidateInput(); return {}; }
        if (target.action == Action::Trackers || target.action == Action::Live || target.action == Action::OscTab) {
            if (page == target.action) return {};
            const bool wasLive = live();
            page = target.action;
            cameraAction = Action::None;
            poseSession = 0;
            floorPendingUntil = 0;
            toastUntil = 0;
            invalidateInput();
            if (wasLive == live()) return {};
            return live() ? "live 1\n" : "live 0\n";
        }
        if (live()) {
            if (target.action == Action::Floor) {
                floorPendingUntil = now + 3000;
                toastUntil = 0;
                hover = {};
                return "floor " + std::to_string(state.generation) + " " + std::to_string(poseSession) + "\n";
            }
            if (target.action == Action::Fit || target.action == Action::Top) cameraAction = target.action;
            return {};
        }
        if (target.action == Action::Osc) {
            oscPendingUntil = now + 2500;
            hover = {};
            return "osc " + std::to_string(oscEpoch) + (oscState == OscState::On ? " 0\n" : " 1\n");
        }
        if (target.action == Action::Off || target.action == Action::All) {
            // Confirm is to the left of every power button. A double press cannot accept it.
            modal = target.action;
            selected = target.row;
            toastUntil = 0;
            hover = {};
            confirmUntil = now + 15000;
            return {};
        }
        const auto requested = target.action == Action::Confirm ? modal : target.action;
        const int index = requested == Action::Off ? selected : target.row;
        invalidateInput();
        if (!enabled(requested,index)) return {};
        const char* verb = requested == Action::Off ? "off" : requested == Action::All ? "all" :
            requested == Action::Find ? "find" : requested == Action::Start ? "start" : "reset";
        pendingUntil = now + 8000;
        toastUntil = 0;
        return std::string(verb) + " " + std::to_string(state.generation) + " " + std::to_string(index) + "\n";
    }
};
} // namespace orbit
