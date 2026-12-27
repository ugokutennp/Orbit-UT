#include "Preview.h"
#include "Panel.h"

#include <dwmapi.h>
#include <dxgi1_2.h>
#include <windowsx.h>
#include <winrt/base.h>
#include <algorithm>
#include <exception>

namespace {
constexpr wchar_t className[] = L"OrbitUT.DashboardPreview";
constexpr wchar_t title[] = L"Orbit UT - Dashboard Preview";
constexpr DWORD maxAgeMs = 750;
constexpr DWORD windowStyle = WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX;
static_assert(Panel::Width * 5 == Panel::Height * 8);

// The preview is a fixed-aspect view of precisely the texture sent to OpenVR.
// Size the client in multiples of 8 x 5 and keep the entire frame in the work area.
RECT frameBounds(HMONITOR monitor, UINT dpi, const RECT* requested = nullptr) {
    MONITORINFO info{sizeof(MONITORINFO)};
    if (!GetMonitorInfoW(monitor, &info)) winrt::throw_last_error();
    const auto& work = info.rcWork;
    RECT frame{};
    if (!AdjustWindowRectExForDpi(&frame, windowStyle, FALSE, 0, dpi)) winrt::throw_last_error();
    const LONG borderX = frame.right - frame.left, borderY = frame.bottom - frame.top;
    const LONG units = std::max(1L, std::min<LONG>({MulDiv(173, dpi, 96), Panel::Width / 8,
        (work.right - work.left - borderX - 24) / 8, (work.bottom - work.top - borderY - 24) / 5}));
    const LONG width = units * 8 + borderX, height = units * 5 + borderY;
    const LONG left = requested ? std::clamp(requested->left, work.left, std::max(work.left, work.right - width))
        : (work.left + work.right - width) / 2;
    const LONG top = requested ? std::clamp(requested->top, work.top, std::max(work.top, work.bottom - height))
        : (work.top + work.bottom - height) / 2;
    return {left, top, left + width, top + height};
}

struct Preview {
    HWND source, window{};
    Panel& ui;
    HICON icon{};
    HINSTANCE instance = GetModuleHandleW(nullptr);
    ATOM atom{};
    DWORD pid{}, tid{};
    bool finished{}, pressed{}, tracking{}, presented{}, repaint{true};
    std::exception_ptr error;
    winrt::com_ptr<ID3D11DeviceContext> context;
    winrt::com_ptr<IDXGISwapChain1> swap;

    Preview(HWND hwnd, Panel& panel) : source(hwnd), ui(panel) {
        tid = GetWindowThreadProcessId(source, &pid);
    }

    ~Preview() {
        swap = nullptr;
        if (window && IsWindow(window)) DestroyWindow(window);
        if (atom) UnregisterClassW(className, instance);
        if (icon) DestroyIcon(icon);
    }

    bool alive() const {
        DWORD owner{};
        return tid && GetWindowThreadProcessId(source, &owner) == tid && owner == pid;
    }

    bool visible() const {
        return IsWindowVisible(window) && !IsIconic(window);
    }

    void cancel() {
        const bool notify = tracking || pressed;
        tracking = pressed = false;
        if (GetCapture() == window) ReleaseCapture();
        if (notify) ui.Pointer("cancel", 0, 0);
    }

    void pointer(UINT message, WPARAM w, LPARAM l) {
        POINT pt{GET_X_LPARAM(l), GET_Y_LPARAM(l)};
        RECT view{};
        if (!alive() || !visible() || !presented ||
            (message != WM_MOUSEMOVE && GetTickCount() - static_cast<DWORD>(GetMessageTime()) > maxAgeMs) ||
            (message == WM_MOUSEWHEEL && !ScreenToClient(window,&pt)) ||
            !GetClientRect(window, &view) || !PtInRect(&view, pt)) {
            cancel();
            return;
        }
        if (!tracking) {
            TRACKMOUSEEVENT request{sizeof(request), TME_LEAVE, window, 0};
            tracking = TrackMouseEvent(&request) != FALSE;
        }
        const int x = static_cast<int>(static_cast<LONGLONG>(pt.x) * Panel::Width / view.right);
        const int y = static_cast<int>(static_cast<LONGLONG>(pt.y) * Panel::Height / view.bottom);
        switch (message) {
        case WM_MOUSEWHEEL:
            ui.Pointer("move", x, y);
            ui.Scroll(std::clamp(float(GET_WHEEL_DELTA_WPARAM(w)) / WHEEL_DELTA, -3.f, 3.f));
            break;
        case WM_MOUSEMOVE:
            ui.Pointer("move", x, y);
            break;
        case WM_LBUTTONDOWN:
            SetCapture(window);
            if (!pressed && GetCapture() == window) {
                pressed = true;
                ui.Pointer("down", x, y);
            }
            break;
        case WM_LBUTTONUP:
            if (pressed) {
                pressed = false;
                ui.Pointer("up", x, y);
                if (GetCapture() == window) ReleaseCapture();
            }
            break;
        }
    }

    static LRESULT CALLBACK procedure(HWND hwnd, UINT msg, WPARAM w, LPARAM l) noexcept {
        auto self = reinterpret_cast<Preview*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
        if (msg == WM_NCCREATE) {
            self = static_cast<Preview*>(reinterpret_cast<CREATESTRUCTW*>(l)->lpCreateParams);
            self->window = hwnd;
            SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self));
        }
        if (!self) return DefWindowProcW(hwnd, msg, w, l);
        try {
            switch (msg) {
            case WM_MOUSEMOVE: case WM_MOUSEWHEEL: case WM_LBUTTONDOWN: case WM_LBUTTONUP:
                if (!self->finished) self->pointer(msg, w, l);
                return 0;
            case WM_CAPTURECHANGED:
                if (self->pressed) self->cancel();
                return 0;
            case WM_PAINT:
                ValidateRect(hwnd, nullptr);
                self->repaint = true;
                return 0;
            case WM_SIZE:
                self->repaint = true;
                self->presented = false;
                [[fallthrough]];
            case WM_CANCELMODE: case WM_KILLFOCUS: case WM_MOUSELEAVE:
                self->cancel();
                break;
            case WM_DPICHANGED: {
                const auto suggested = reinterpret_cast<RECT*>(l);
                const RECT r = frameBounds(MonitorFromRect(suggested, MONITOR_DEFAULTTONEAREST), HIWORD(w), suggested);
                SetWindowPos(hwnd, nullptr, r.left, r.top, r.right-r.left, r.bottom-r.top,
                             SWP_NOACTIVATE | SWP_NOZORDER);
                return 0;
            }
            case WM_CLOSE: case WM_DESTROY:
                self->finished = true;
                self->cancel();
                return 0;
            case WM_NCDESTROY:
                SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
                self->window = nullptr;
                break;
            }
        } catch (...) {
            self->error = std::current_exception();
            self->finished = true;
            return 0;
        }
        return DefWindowProcW(hwnd, msg, w, l);
    }

    void create(ID3D11Device* device, const std::filesystem::path& iconPath) {
        WNDCLASSW wc{};
        wc.lpfnWndProc = procedure;
        wc.hInstance = instance;
        wc.hCursor = LoadCursorW(nullptr, MAKEINTRESOURCEW(32512)); // IDC_ARROW
        wc.lpszClassName = className;
        icon = static_cast<HICON>(LoadImageW(nullptr, iconPath.c_str(), IMAGE_ICON, 0, 0, LR_LOADFROMFILE | LR_DEFAULTSIZE));
        wc.hIcon = icon;
        atom = RegisterClassW(&wc);
        if (!atom) winrt::throw_last_error();
        const RECT r = frameBounds(MonitorFromWindow(source, MONITOR_DEFAULTTONEAREST), GetDpiForWindow(source));
        if (!CreateWindowExW(0, className, title, windowStyle, r.left, r.top,
                             r.right-r.left, r.bottom-r.top, nullptr, nullptr, instance, this))
            winrt::throw_last_error();
        const BOOL dark = TRUE;
        DwmSetWindowAttribute(window, DWMWA_USE_IMMERSIVE_DARK_MODE, &dark, sizeof(dark));

        device->GetImmediateContext(context.put());
        winrt::com_ptr<IDXGIDevice> dxgi;
        winrt::com_ptr<IDXGIAdapter> adapter;
        winrt::com_ptr<IDXGIFactory2> factory;
        winrt::check_hresult(device->QueryInterface(IID_PPV_ARGS(dxgi.put())));
        winrt::check_hresult(dxgi->GetAdapter(adapter.put()));
        winrt::check_hresult(adapter->GetParent(IID_PPV_ARGS(factory.put())));
        DXGI_SWAP_CHAIN_DESC1 desc{};
        desc.Width = Panel::Width;
        desc.Height = Panel::Height;
        desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.SampleDesc.Count = 1;
        desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.BufferCount = 2;
        desc.Scaling = DXGI_SCALING_STRETCH;
        desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
        desc.AlphaMode = DXGI_ALPHA_MODE_IGNORE;
        winrt::check_hresult(factory->CreateSwapChainForHwnd(device, window, &desc, nullptr, nullptr, swap.put()));
        winrt::check_hresult(factory->MakeWindowAssociation(window, DXGI_MWA_NO_ALT_ENTER));
        ShowWindow(window, SW_SHOWNORMAL);
    }

    void display(ID3D11Texture2D* frame) {
        winrt::com_ptr<ID3D11Texture2D> back;
        winrt::check_hresult(swap->GetBuffer(0, IID_PPV_ARGS(back.put())));
        context->CopyResource(back.get(), frame);
        // The frame source is already paced. Don't block input behind an
        // extra display interval if another Live sample arrives.
        const HRESULT result = swap->Present(0, 0);
        winrt::check_hresult(result);
        presented = result == S_OK;
        repaint = !presented;
        if (!presented) cancel();
    }
};
}

int RunPreview(HWND source, ID3D11Device* device, Panel& ui, const std::filesystem::path& iconPath) {
    Preview preview(source, ui);
    if (!preview.alive() || !device) return 1;
    preview.create(device, iconPath);
    Report("ready\n");
    bool showing = false;
    winrt::handle tick{CreateWaitableTimerExW(nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
                                             SYNCHRONIZE | TIMER_MODIFY_STATE)};
    LARGE_INTEGER due{};
    due.QuadPart = -50000;
    while (!preview.finished && preview.alive()) {
        MSG msg{};
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
            if (msg.message == WM_QUIT) { preview.finished = true; break; }
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
            if (preview.finished) break;
        }
        if (preview.finished || !preview.alive()) break;
        if (showing != preview.visible()) {
            showing = !showing;
            preview.cancel();
            preview.repaint = true;
            ui.Visible(showing);
        }
        auto image = ui.Frame(showing && preview.repaint);
        if (showing && image) preview.display(image);
        // Mouse input wakes the preview immediately, independent of the timer.
        HANDLE handle = tick.get();
        if (showing && preview.presented && handle &&
            SetWaitableTimer(handle, &due, 0, nullptr, nullptr, FALSE))
            MsgWaitForMultipleObjectsEx(1, &handle, 25, QS_ALLINPUT, MWMO_INPUTAVAILABLE);
        else
            MsgWaitForMultipleObjectsEx(0, nullptr, showing && preview.presented ? 5 : 100,
                                        QS_ALLINPUT, MWMO_INPUTAVAILABLE);
    }
    preview.cancel();
    if (showing) ui.Visible(false);
    if (preview.error) std::rethrow_exception(preview.error);
    return 0;
}
