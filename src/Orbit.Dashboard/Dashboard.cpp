#include "Preview.h"
#include "Panel.h"
#include "vendor/openvr.h"
#include <winrt/base.h>
#include <tlhelp32.h>
#include <shellapi.h>
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <stdexcept>
#include <string>

namespace fs = std::filesystem;
using winrt::check_hresult;
using winrt::com_ptr;

// The only command channel is the anonymous pipe created by Orbit.
void Report(const char* text) {
    DWORD written = 0;
    WriteFile(GetStdHandle(STD_OUTPUT_HANDLE), text, DWORD(std::strlen(text)), &written, nullptr);
}

namespace {
fs::path imagePath(HANDLE process) {
    std::wstring name(32768, L'\0');
    DWORD count = DWORD(name.size());
    winrt::check_bool(QueryFullProcessImageNameW(process, 0, name.data(), &count));
    name.resize(count);
    return name;
}

bool samePath(const fs::path& a, const fs::path& b) {
    return CompareStringOrdinal(a.c_str(), -1, b.c_str(), -1, TRUE) == CSTR_EQUAL;
}

DWORD parentId() {
    winrt::handle snapshot{CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)};
    PROCESSENTRY32W entry{sizeof(PROCESSENTRY32W)};
    if (Process32FirstW(snapshot.get(), &entry)) {
        do {
            if (entry.th32ProcessID == GetCurrentProcessId()) return entry.th32ParentProcessID;
        } while (Process32NextW(snapshot.get(), &entry));
    }
    return 0;
}

bool ownsWindow(HWND window, DWORD pid) {
    DWORD actual = 0;
    return GetWindowThreadProcessId(window, &actual) && actual == pid;
}

void require(bool ok) {
    if (!ok) throw std::runtime_error("Dashboard initialization failed");
}

com_ptr<ID3D11Device> makeDevice(vr::IVRSystem* system) {
    int32_t index = -1;
    if (system) system->GetDXGIOutputInfo(&index);
    com_ptr<IDXGIAdapter> adapter;
    if (index >= 0) {
        com_ptr<IDXGIFactory> factory;
        check_hresult(CreateDXGIFactory(__uuidof(IDXGIFactory), factory.put_void()));
        check_hresult(factory->EnumAdapters(index, adapter.put()));
    }
    com_ptr<ID3D11Device> device;
    check_hresult(D3D11CreateDevice(adapter.get(), adapter ? D3D_DRIVER_TYPE_UNKNOWN : D3D_DRIVER_TYPE_HARDWARE,
        nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, device.put(), nullptr, nullptr));
    return device;
}

void checkOverlay(vr::EVROverlayError status) {
    if (status != vr::VROverlayError_None) {
        char error[80]{};
        sprintf_s(error, "overlay-error %d\n", int(status));
        Report(error);
        throw std::runtime_error("SteamVR overlay error");
    }
}

struct Module {
    HMODULE dll{};
    void (__cdecl *shutdown)(){};
    template<class T> T get(const char* name) {
        const auto address = GetProcAddress(dll, name);
        require(address != nullptr);
        return reinterpret_cast<T>(address);
    }
    ~Module() {
        if (shutdown) shutdown();
        if (dll) FreeLibrary(dll);
    }
};

struct Dashboard {
    vr::IVROverlay* api;
    vr::VROverlayHandle_t panel{}, icon{};
    explicit Dashboard(vr::IVROverlay* overlay) : api(overlay) {}
    ~Dashboard() {
        if (panel) {
            api->ClearOverlayTexture(panel);
            api->DestroyOverlay(panel);
        }
        if (icon) api->DestroyOverlay(icon);
    }

    void create(const fs::path& logo) {
        checkOverlay(api->CreateDashboardOverlay("ugokutennp.orbitut.dashboard", "Orbit UT", &panel, &icon));
        checkOverlay(api->SetOverlayWidthInMeters(panel, 2.04f));
        checkOverlay(api->SetOverlayInputMethod(panel, vr::VROverlayInputMethod_Mouse));
        const vr::HmdVector2_t scale{{float(Panel::Width), float(Panel::Height)}};
        checkOverlay(api->SetOverlayMouseScale(panel, &scale));
        // Request only one stream of scroll events and leave laser smoothing
        // off. The panel checks both ends of the press against one target.
        api->SetOverlayFlag(panel, vr::VROverlayFlags_SendVRDiscreteScrollEvents, true);
        checkOverlay(api->SetOverlayFromFile(icon, reinterpret_cast<const char*>(logo.u8string().c_str())));
    }

    void submit(ID3D11DeviceContext* context, ID3D11Texture2D* image) {
        if (!image) return;
        vr::Texture_t texture{image, vr::TextureType_DirectX, vr::ColorSpace_Gamma};
        context->Flush();
        checkOverlay(api->SetOverlayTexture(panel, &texture));
    }
};

struct Pointer {
    Panel& ui;
    vr::TrackedDeviceIndex_t device{vr::k_unTrackedDeviceIndexInvalid};
    int x{-1}, y{-1};
    bool pressed{};

    void cancel() {
        if (x >= 0) ui.Pointer("cancel", 0, 0);
        x = y = -1;
        pressed = false;
        device = vr::k_unTrackedDeviceIndexInvalid;
    }

    void process(const vr::VREvent_t& ev) {
        const bool stale = !std::isfinite(ev.eventAgeSeconds) || ev.eventAgeSeconds > 0.35f;
        const bool other = device < vr::k_unMaxTrackedDeviceCount &&
            ev.trackedDeviceIndex < vr::k_unMaxTrackedDeviceCount && device != ev.trackedDeviceIndex;
        switch (ev.eventType) {
        case vr::VREvent_MouseMove:
        case vr::VREvent_MouseButtonDown:
        case vr::VREvent_MouseButtonUp: {
            const auto& m = ev.data.mouse;
            const bool move = ev.eventType == vr::VREvent_MouseMove;
            const bool down = ev.eventType == vr::VREvent_MouseButtonDown;
            // cursorIndex is only defined for multi-cursor overlays.
            if (!move && m.button != vr::VRMouseButton_Left) return;
            // Keep the latest hover even if the queue backed up. An old
            // click or a handoff between lasers can never complete a press.
            if (!move && stale) { if (pressed && !other) cancel(); return; }
            if (other) cancel();
            if (ev.trackedDeviceIndex < vr::k_unMaxTrackedDeviceCount) device = ev.trackedDeviceIndex;
            if (!std::isfinite(m.x) || !std::isfinite(m.y) ||
                m.x < 0 || m.x > Panel::Width || m.y < 0 || m.y > Panel::Height) {
                cancel();
                return;
            }
            // OpenVR coordinates start at bottom left. The panel starts at top left.
            // Some runtimes only populate coordinates on move, then send an empty button location.
            if (move || m.x != 0 || m.y != 0) {
                x = std::min(int(m.x), Panel::Width - 1);
                y = std::min(int(Panel::Height - m.y), Panel::Height - 1);
            }
            if (x < 0 || (!move && down == pressed)) return;
            if (!move) pressed = down;
            ui.Pointer(move ? "move" : down ? "down" : "up", x, y);
            break;
        }
        case vr::VREvent_ScrollDiscrete: {
            const float delta = ev.data.scroll.ydelta;
            if (!stale && !other && x >= 0 && std::isfinite(delta) && delta != 0)
                ui.Scroll(std::clamp(delta, -3.f, 3.f));
            break;
        }
        case vr::VREvent_FocusLeave:
            if (!other) cancel();
            break;
        case vr::VREvent_DashboardDeactivated:
        case vr::VREvent_OverlayHidden:
            cancel();
            break;
        }
    }
};

int run(HWND source, HANDLE owner, DWORD pid, DWORD serverId, const fs::path& home,
        const fs::path& photo, const fs::path& modelPath) {
    winrt::handle server{OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, serverId)};
    require(bool(server));
    const auto vrServer = imagePath(server.get());
    const auto bin = vrServer.parent_path();
    require(samePath(vrServer.filename(), L"vrserver.exe") &&
            samePath(bin.filename(), L"win64") && samePath(bin.parent_path().filename(), L"bin") &&
            samePath(bin.parent_path().parent_path().filename(), L"SteamVR"));
    Module runtime;
    runtime.dll = LoadLibraryExW((bin / L"openvr_api.dll").c_str(), nullptr,
        LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    winrt::check_bool(runtime.dll != nullptr);
    auto init = runtime.get<decltype(&vr::VR_InitInternal2)>("VR_InitInternal2");
    auto stop = runtime.get<decltype(&vr::VR_ShutdownInternal)>("VR_ShutdownInternal");
    auto query = runtime.get<decltype(&vr::VR_GetGenericInterface)>("VR_GetGenericInterface");
    vr::EVRInitError error{};
    if (WaitForSingleObject(server.get(), 0) != WAIT_TIMEOUT) return 0;
    init(&error, vr::VRApplication_Overlay, nullptr);
    if (error != vr::VRInitError_None) return 3;
    runtime.shutdown = stop;
    auto system = static_cast<vr::IVRSystem*>(query(vr::IVRSystem_Version, &error));
    require(system && error == vr::VRInitError_None);
    auto overlay = static_cast<vr::IVROverlay*>(query(vr::IVROverlay_Version, &error));
    require(overlay && error == vr::VRInitError_None);
    auto device = makeDevice(system);
    com_ptr<ID3D11DeviceContext> context;
    device->GetImmediateContext(context.put());
    Panel ui(device.get(), home, photo, modelPath);
    Dashboard dashboard(overlay);
    dashboard.create(home / L"Assets" / L"OrbitDashboard.png");
    const auto panel = dashboard.panel;
    // Provide a texture before SteamVR decides whether this tab is visible.
    auto initial = ui.Frame(true);
    require(initial != nullptr);
    dashboard.submit(context.get(), initial);
    Report("ready\n");
    bool showing = false;
    ULONGLONG lastVisible = 0;
    Pointer pointer{ui};
    // The runtime polls mouse events. A private one-shot timer avoids both
    // a busy loop and coarsely rounded Sleep calls while the tab is visible.
    winrt::handle tick{CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
                                               SYNCHRONIZE | TIMER_MODIFY_STATE)};
    LARGE_INTEGER due{};
    due.QuadPart = -40000; // 4 ms in 100 ns units
    while (WaitForSingleObject(owner, 0) == WAIT_TIMEOUT && ownsWindow(source, pid) &&
           WaitForSingleObject(server.get(), 0) == WAIT_TIMEOUT) {
        vr::VREvent_t ev{};
        while (system->PollNextEvent(&ev, sizeof(ev))) {
            if (ev.eventType == vr::VREvent_Quit) {
                system->AcknowledgeQuit_Exiting();
                return 0;
            }
        }
        const bool dashboardOpen = overlay->IsDashboardVisible();
        const bool active = overlay->IsOverlayVisible(panel) || overlay->IsActiveDashboardOverlay(panel);
        const auto now = GetTickCount64();
        if (active) lastVisible = now;
        // SteamVR may change the two flags on different frames. Cancel
        // input immediately, but don't tear down Live for a one-frame gap.
        else if (showing) pointer.cancel();
        const bool keepOpen = active || (showing && now - lastVisible < 160);
        const bool opening = active && !showing;
        if (showing != keepOpen) {
            showing = keepOpen;
            pointer.cancel();
            ui.Visible(showing);
        }
        while (overlay->PollNextOverlayEvent(panel, &ev, sizeof(ev))) {
            if (ev.eventType == vr::VREvent_Quit) {
                system->AcknowledgeQuit_Exiting();
                return 0;
            }
            if (active && (!opening || ev.eventType == vr::VREvent_MouseMove)) pointer.process(ev);
        }
        if (active) dashboard.submit(context.get(), ui.Frame(opening));
        else if (!showing) ui.Frame(false);
        if (!active) Sleep(dashboardOpen ? 32 : 80);
        else if (tick && SetWaitableTimer(tick.get(), &due, 0, nullptr, nullptr, FALSE))
            WaitForSingleObject(tick.get(), 25);
        else Sleep(4);
    }
    return 0;
}
} // namespace

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    try {
        winrt::init_apartment(winrt::apartment_type::multi_threaded);
        int count = 0;
        auto argv = CommandLineToArgvW(GetCommandLineW(), &count);
        if (argv && count == 1) {
            // A double-click runs a local demo, with no connection to real hardware or SteamVR.
            const auto home = imagePath(GetCurrentProcess()).parent_path();
            LocalFree(argv);
            return reinterpret_cast<INT_PTR>(ShellExecuteW(nullptr, L"open", (home / L"Orbit.exe").c_str(),
                L"--demo --dashboard-preview", home.c_str(), SW_SHOWNORMAL)) > 32 ? 0 : 1;
        }
        if (!argv || count < 3 || count > 5 ||
            GetFileType(GetStdHandle(STD_OUTPUT_HANDLE)) != FILE_TYPE_PIPE ||
            GetFileType(GetStdHandle(STD_INPUT_HANDLE)) != FILE_TYPE_PIPE) return 2;
        HWND source = reinterpret_cast<HWND>(_wcstoui64(argv[1], nullptr, 10));
        DWORD server = wcstoul(argv[2], nullptr, 10);
        bool preview = wcscmp(argv[2], L"preview") == 0;
        fs::path photo = count >= 4 ? argv[3] : L"";
        fs::path modelPath = count == 5 ? argv[4] : L"";
        LocalFree(argv);
        DWORD pid = parentId();
        winrt::handle owner{OpenProcess(SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid)};
        if (!pid || !owner || !ownsWindow(source, pid)) return 2;
        const auto home = imagePath(GetCurrentProcess()).parent_path();
        if (!samePath(imagePath(owner.get()), home / L"Orbit.exe")) return 2;
        if (!photo.is_absolute() || photo.native().starts_with(L"\\\\") ||
            !samePath(photo.filename(), L"Icon_OET.png")) photo.clear();
        if (!modelPath.is_absolute() || modelPath.native().starts_with(L"\\\\") ||
            !samePath(modelPath.filename(), L"Vive_Ultimate_Tracker.obj")) modelPath.clear();
        if (preview) {
            auto device = makeDevice(nullptr);
            Panel ui(device.get(), home, photo, modelPath);
            return RunPreview(source, device.get(), ui, home / L"Assets" / L"Orbit.ico");
        }
        return run(source, owner.get(), pid, server, home, photo, modelPath);
    } catch (const winrt::hresult_error& error) {
        char message[64]{};
        sprintf_s(message, "render-error %d\n", static_cast<int>(error.code().value));
        Report(message);
        return 4;
    } catch (...) { return 5; }
}
