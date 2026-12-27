#include "Panel.h"
#include "PanelRefresh.h"
#include "LivePacket.h"
#include <d2d1.h>
#include <dwrite.h>
#include <wincodec.h>
#include <winrt/base.h>
#include <bit>
#include <map>

using namespace orbit;
using winrt::check_hresult;
using winrt::com_ptr;
namespace fs = std::filesystem;

namespace {
using Color = unsigned;
constexpr Color white = 0xf6f6f7, secondary = 0xd0d0d4, muted = 0x9b9ca1,
                green = 0x79cf78, accent = 0xa6d7fb, yellow = 0xffda65;
constexpr auto leading = DWRITE_TEXT_ALIGNMENT_LEADING;
constexpr auto center = DWRITE_TEXT_ALIGNMENT_CENTER;
constexpr auto trailing = DWRITE_TEXT_ALIGNMENT_TRAILING;

D2D1_RECT_F bounds(Rect r) {
    return D2D1::RectF(float(r.x), float(r.y), float(r.x+r.w), float(r.y+r.h));
}

D2D1_ELLIPSE oval(float x, float y, float w, float h) {
    return D2D1::Ellipse({x,y}, w, h);
}

std::wstring trackerName(const Tracker& t) { return L"Tracker " + std::to_wstring(t.number); }
std::wstring percent(const Tracker& t) {
    return t.battery < 0 ? L"—" : std::to_wstring(t.battery) + L"%";
}

const wchar_t* statusName(int status) {
    static constexpr const wchar_t* labels[] {
        L"Offline", L"Searching", L"Linked · Waiting for data", L"Connected", L"Connected · No pose", L"Tracking", L"Paired"
    };
    return labels[status];
}

Color statusColor(int status) {
    switch (Status(status)) {
    case Status::Tracking: case Status::Connected: return green;
    case Status::NoPose: case Status::Linked: return yellow;
    default: return muted;
    }
}

// Decode local PNGs only. The UI remains usable without HTC's optional product photograph.
com_ptr<ID2D1Bitmap> loadPng(ID2D1RenderTarget* target, const fs::path& file) {
    if (file.empty()) return {};
    try {
        std::error_code error;
        if (fs::file_size(file,error) > 4*1024*1024 || error) return {};
        com_ptr<IWICImagingFactory> wic;
        check_hresult(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER,
                                       IID_PPV_ARGS(wic.put())));
        com_ptr<IWICBitmapDecoder> decoder;
        check_hresult(wic->CreateDecoder(GUID_ContainerFormatPng, &GUID_VendorMicrosoft, decoder.put()));
        com_ptr<IWICStream> stream;
        check_hresult(wic->CreateStream(stream.put()));
        check_hresult(stream->InitializeFromFilename(file.c_str(), GENERIC_READ));
        check_hresult(decoder->Initialize(stream.get(), WICDecodeMetadataCacheOnDemand));
        com_ptr<IWICBitmapFrameDecode> frame;
        check_hresult(decoder->GetFrame(0,frame.put()));
        UINT w{}, h{};
        check_hresult(frame->GetSize(&w,&h));
        if (!w || !h || w > 2048 || h > 2048) return {};
        com_ptr<IWICFormatConverter> converter;
        check_hresult(wic->CreateFormatConverter(converter.put()));
        check_hresult(converter->Initialize(frame.get(), GUID_WICPixelFormat32bppPBGRA,
            WICBitmapDitherTypeNone, nullptr, 0, WICBitmapPaletteTypeCustom));
        com_ptr<ID2D1Bitmap> result;
        check_hresult(target->CreateBitmapFromWicBitmap(converter.get(), result.put()));
        return result;
    } catch (const winrt::hresult_error&) { return {}; }
}

// Keep one Direct2D target on the headset adapter. The preview and the
// compositor both consume this exact same texture without a window capture.
struct Canvas {
    com_ptr<ID3D11Texture2D> texture;
    com_ptr<ID2D1Factory> factory;
    com_ptr<ID2D1RenderTarget> dc;
    com_ptr<IDWriteFactory> type;
    com_ptr<ID2D1SolidColorBrush> solid;
    com_ptr<ID2D1Bitmap> logo, photo;
    std::map<std::pair<int,int>,com_ptr<IDWriteTextFormat>> fonts;

    Canvas(ID3D11Device* device, const fs::path& home, const fs::path& image) {
        D3D11_TEXTURE2D_DESC d{};
        d.Width = Panel::Width; d.Height = Panel::Height;
        d.MipLevels = d.ArraySize = d.SampleDesc.Count = 1;
        d.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        d.Usage = D3D11_USAGE_DEFAULT;
        d.BindFlags = D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE;
        d.MiscFlags = D3D11_RESOURCE_MISC_SHARED;
        check_hresult(device->CreateTexture2D(&d,nullptr,texture.put()));
        auto surface = texture.as<IDXGISurface>();
        check_hresult(D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED,factory.put()));
        const auto props = D2D1::RenderTargetProperties(D2D1_RENDER_TARGET_TYPE_DEFAULT,
            D2D1::PixelFormat(d.Format,D2D1_ALPHA_MODE_PREMULTIPLIED),96,96);
        check_hresult(factory->CreateDxgiSurfaceRenderTarget(surface.get(),props,dc.put()));
        check_hresult(DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED, __uuidof(IDWriteFactory),
            reinterpret_cast<IUnknown**>(type.put())));
        dc->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
        check_hresult(dc->CreateSolidColorBrush(D2D1::ColorF(white),solid.put()));
        logo = loadPng(dc.get(),home / L"Assets" / L"Orbit.png");
        photo = loadPng(dc.get(),image);
    }

    ID2D1SolidColorBrush* ink(Color rgb, float opacity = 1) {
        solid->SetColor(D2D1::ColorF(rgb,opacity));
        return solid.get();
    }

    IDWriteTextFormat* format(int size, int weight, bool symbol = false) {
        auto& font = fonts[{symbol ? -size : size,weight}];
        if (!font) {
            check_hresult(type->CreateTextFormat(symbol ? L"Segoe Fluent Icons" : L"Segoe UI Variable Text",nullptr,
                DWRITE_FONT_WEIGHT(weight),DWRITE_FONT_STYLE_NORMAL,DWRITE_FONT_STRETCH_NORMAL,
                float(size),L"en-US",font.put()));
            check_hresult(font->SetParagraphAlignment(DWRITE_PARAGRAPH_ALIGNMENT_CENTER));
            check_hresult(font->SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP));
        }
        return font.get();
    }
    int measure(const std::wstring& s, int size, int weight) {
        com_ptr<IDWriteTextLayout> layout;
        check_hresult(type->CreateTextLayout(s.c_str(),UINT32(s.size()),format(size,weight),
            1920.f,1200.f,layout.put()));
        DWRITE_TEXT_METRICS metrics{};
        check_hresult(layout->GetMetrics(&metrics));
        return int(metrics.width + .5f);
    }
    void text(const std::wstring& s, Rect r, int size, Color color = white,
              int weight = 600, DWRITE_TEXT_ALIGNMENT align = leading, bool symbol = false) {
        auto font = format(size,weight,symbol);
        check_hresult(font->SetTextAlignment(align));
        dc->DrawText(s.c_str(),UINT32(s.size()),font,bounds(r),ink(color),D2D1_DRAW_TEXT_OPTIONS_CLIP);
    }

    void box(Rect r, float radius, Color color, float alpha = 1) {
        dc->FillRoundedRectangle(D2D1::RoundedRect(bounds(r),radius,radius),ink(color,alpha));
    }
    void border(Rect r, float radius, Color color, float width, float alpha = 1) {
        dc->DrawRoundedRectangle(D2D1::RoundedRect(bounds(r),radius,radius),ink(color,alpha),width);
    }
    void line(float x, float y, float endX, float endY, Color color, float width, float alpha = 1) {
        dc->DrawLine({x,y},{endX,endY},ink(color,alpha),width);
    }
    void dot(float x, float y, float radius, Color color, float alpha = 1) {
        dc->FillEllipse(oval(x,y,radius,radius),ink(color,alpha));
    }
    void background() {
        D2D1_GRADIENT_STOP stops[] = {{0,D2D1::ColorF(0x26292fu)},{1,D2D1::ColorF(0x202125u)}};
        com_ptr<ID2D1GradientStopCollection> palette;
        check_hresult(dc->CreateGradientStopCollection(stops,2,palette.put()));
        com_ptr<ID2D1LinearGradientBrush> fill;
        check_hresult(dc->CreateLinearGradientBrush(
            D2D1::LinearGradientBrushProperties({0,0},{0,Panel::Height}),palette.get(),fill.put()));
        dc->FillRectangle(bounds({0,0,Panel::Width,Panel::Height}),fill.get());
    }
    void image(ID2D1Bitmap* bitmap, Rect area, float opacity = 1) {
        if (!bitmap) return;
        const auto size = bitmap->GetSize();
        const float scale = std::min(area.w/size.width,area.h/size.height);
        const float w = scale*size.width, h = scale*size.height;
        const float x = area.x+(area.w-w)/2, y = area.y+(area.h-h)/2;
        dc->DrawBitmap(bitmap,D2D1::RectF(x,y,x+w,y+h),opacity);
    }
};
} // namespace

struct Panel::Impl : Canvas {
    Model model;
    PanelRefresh refresh;
    const Snapshot& state = model.state;
    LivePacket sample;
    std::vector<LiveLabelVR> labels;
    std::unique_ptr<LiveScene> scene;
    fs::path root, modelPath;
    com_ptr<ID3D11Device> adapter;
    com_ptr<ID3D11DeviceContext> context;
    bool sceneFailed{}, motion{};
    std::string partial;
    bool skipLine{};
    explicit Impl(ID3D11Device* device, const fs::path& home, const fs::path& image, const fs::path& mesh)
        : Canvas(device,home,image), root(home), modelPath(mesh) {
        adapter.copy_from(device);
        device->GetImmediateContext(context.put());
    }

    void resetView() {
        sample = {};
        scene.reset();
        labels.clear();
        motion = sceneFailed = false;
    }

    void receive(const std::string& line) {
        const auto now = GetTickCount64();
        if (line.starts_with("poses ")) {
            if (!model.shown || !model.live() || sceneFailed) return;
            const auto oldSession = sample.session;
            const auto oldCount = sample.count;
            const auto oldFloorTracker = sample.floorTracker;
            const bool floor = sample.floor.has_value();
            if (!sample.parse(line,state,now)) return;
            model.livePoses(sample.count ? sample.session : 0,now);
            if (scene && (oldSession != sample.session || (!oldCount && sample.count))) scene->Fit();
            if (oldCount != sample.count || floor != sample.floor.has_value() ||
                oldFloorTracker != sample.floorTracker) model.dirty = true;
            if (sample.count) motion = true;
            return;
        }
        const auto oldRevision = state.generation;
        model.receive(line,now);
        if (oldRevision != state.generation) sample = {};
    }

    // The parent uses an anonymous pipe. Always finish assembling a line
    // before presenting it, including when the pipe fragments a snapshot.
    void read() {
        HANDLE input = GetStdHandle(STD_INPUT_HANDLE);
        for (int i = 0; i < 8; ++i) {
            DWORD available{}, bytes{};
            char buffer[1024];
            if (!PeekNamedPipe(input,nullptr,0,nullptr,&available,nullptr) || !available ||
                !ReadFile(input,buffer,std::min<DWORD>(available,sizeof(buffer)),&bytes,nullptr) || !bytes) break;
            for (DWORD j = 0; j < bytes; ++j) {
                char c = buffer[j];
                if (c == '\n') {
                    if (!skipLine) receive(partial);
                    partial.clear();
                    skipLine = false;
                } else if (partial.size() >= 768) skipLine = true;
                else if (c != '\r') partial.push_back(c);
            }
        }
    }

    // The same rectangles drive painting and hit testing. A button never
    // borrows space from its neighbour, including on the five-device layout.
    void button(Target target, Rect area, const std::wstring& name,
                const wchar_t* icon = nullptr, int contentWidth = 0, bool primary = false) {
        const auto action = target.action;
        const bool active = action == Action::Cancel || action == Action::Confirm ||
                            model.enabled(action,target.row);
        const bool over = active && model.hover == target;
        const bool down = over && model.pressed == target;
        const Color label = !active ? 0x97979b : primary ? 0x101417 : down ? secondary : white;
        if (active && primary) box(area,11,accent,down ? .74f : over ? .9f : 1.f);
        else {
            box(area,11,0xffffff,!active ? .036f : down ? .045f : over ? .175f : .073f);
            if (active) border(area,11,0xffffff,1.7f,.095f);
        }
        if (over) border(area,11,primary ? white : accent,4,.98f);
        int x = area.x + (area.w-contentWidth)/2;
        if (icon) {
            text(icon,{x,area.y,46,area.h},39,label,400,center,true);
            text(name,{x+65,area.y-2,area.x+area.w-x-69,area.h},36,label,400);
        } else {
            text(name,area,36,label,400,center);
        }
    }

    void header() {
        if (logo) image(logo.get(),{65,31,76,76});
        const int x = logo ? 164 : 72;
        text(L"Orbit UT",{x,23,217,86},43);
        if (state.demo) {
            text(L"·  Demo",{x+199,28,170,82},35,secondary,400);
            if (model.enabled(Action::Reset))
                button({Action::Reset},model.reset,L"Reset demo");
        }
        if (!state.generation) return;
        auto indicator = [&](int end, const wchar_t* label, bool online) {
            dot(float(end-measure(label,34,400)-30),69,9,online ? green : muted);
            text(label,{end-375,28,375,78},34,secondary,400,trailing);
        };
        indicator(1390,state.server ? L"Server online" : L"Server offline",state.server);
        indicator(1848,state.dongle == 1 ? L"Dongle connected" : state.dongle == 0 ?
            L"No dongle" : L"Dongle unknown",state.dongle == 1);
    }

    void trackerRow(int i) {
        const auto& t = state.rows[i];
        const int y = model.mid(i);
        const std::wstring name = trackerName(t);
        if (photo) image(photo.get(),{97,y-61,141,122},t.connected() ? 1.f : .5f);
        const int x = photo ? 264 : 116;
        text(name,{x,y-64,308,65},40);
        int nextX = x + measure(name,40,600) + 28;
        if (!t.suffix.empty()) {
            const auto suffix = L"…" + std::wstring(t.suffix.begin(),t.suffix.end());
            text(suffix,{nextX,y-60,174,64},32,secondary,400);
            nextX += measure(suffix,32,400)+27;
        }
        if (t.role == 1) text(L"Master",{nextX,y-60,161,64},32,accent,400);

        std::wstring status = statusName(t.status);
        if (t.connected()) {
            static constexpr const wchar_t* map[] { L"", L" · Synced", L" · Syncing", L" · No map", L" · Map loaded" };
            status += map[t.map];
        }
        dot(float(x+10),float(y+32),9,statusColor(t.status));
        text(status,{x+37,y,606,61},32,secondary,400);
        const bool low = t.battery >= 0 && t.battery <= 20 && !t.charging;
        std::wstring charge = t.charging ? L"Charging " : L"";
        if (t.battery >= 0 || !t.charging) charge += percent(t);
        text(charge,{871,y-(t.battery < 0 ? 37 : 52),283,70},36,white,400,trailing);
        if (t.battery >= 0) {
            box({927,y+28,227,8},4,0xffffff,.27f);
            box({927,y+28,std::max(8,227*t.battery/100),8},4,low ? yellow : accent);
        }
        button({Action::Find,i},model.find(i),L"Find",L"\xE721",137);
        button({Action::Off,i},model.off(i),L"Power off",L"\xE7E8",218);
    }

    void list() {

        const auto count = std::to_wstring(state.connected()) + L" of " + std::to_wstring(state.count) + L" connected";
        if (state.count) text(count,{1214,129,634,88},34,secondary,400,trailing);
        if (!state.count) {
            if (state.lock == 6) text(L"Tracker status unavailable",{72,480,1776,96},44,white,600,center);
            else {
                text(L"No paired trackers",{72,480,1776,96},44,white,600,center);
                text(L"Open Pairing in Orbit UT on your PC to add a tracker.",
                     {72,569,1776,74},34,secondary,400,center);
            }
            return;
        }
        const Rect surface{72,model.listTop,1776,model.rowHeight()*state.count};
        box(surface,19,0xffffff,.051f);
        border(surface,19,0x000000,2,.22f);
        for (int i = 0; i < state.count; ++i) {
            if (i) {
                const float y = float(model.listTop+model.rowHeight()*i);
                line(106,y,1808,y,0xffffff,2,.085f);
            }
            trackerRow(i);
        }
    }

    void oscControls() {
        const bool on = model.oscUntil && model.oscState == OscState::On;
        const auto count = std::popcount(unsigned(model.oscMask));
        const Rect destination{72,model.listTop,1776,160};
        box(destination,19,white,.051f);
        border(destination,19,0x000000,2,.22f);
        text(L"Destination",{116,268,640,61},40);
        text(L"Edit the destination on your PC.",{116,327,840,58},32,secondary,400);
        std::wstring endpoint = L"—";
        if (model.oscUntil && model.oscPort)
            endpoint = std::wstring(model.oscAddress.begin(),model.oscAddress.end()) +
                L":" + std::to_wstring(model.oscPort);
        text(endpoint,{966,destination.y,838,destination.h},40,white,400,trailing);

        // Mask bits are OSC route numbers, not inventory indices. A transient
        // inventory change must not move a sending indicator to a different row.
        int rows = 0;
        for (int n = 1; n <= 5; ++n) {
            const auto it = std::find_if(state.rows.begin(),state.rows.end(),
                [n](const Tracker& t){ return t.number == n; });
            const bool sending = model.sending(n);
            if (it == state.rows.end() && !sending) continue;
            const int y = 438 + rows*116;
            if (rows) line(112,float(y),1808,float(y),white,2,.085f);
            const auto number = std::to_wstring(n);
            text(L"Tracker " + number,{116,y,400,116},38);
            text(L"/tracking/trackers/" + number,{564,y,780,116},36,secondary,400);
            const wchar_t* status = !model.oscUntil ? L"—" :
                sending ? (state.demo ? L"Simulated" : L"Sending") :
                (it == state.rows.end() || !it->connected()) ? L"Offline" : on ? L"Waiting" : L"Not sending";
            text(status,{1360,y,444,116},35,sending ? green : secondary,400,trailing);
            ++rows;
        }
        if (!rows) text(L"No paired trackers",{72,438,1776,580},40,secondary,400,center);

        std::wstring status;
        Color color = secondary;
        if (!model.oscUntil) status = L"Waiting for Orbit UT…";
        else if (model.oscPendingUntil) status = on ? L"Stopping…" : L"Starting…";
        else if (on) {
            if (!count) status = L"Waiting for tracking";
            else {
                status = state.demo ? L"Simulating " : L"Sending ";
                status += std::to_wstring(count) + (count == 1 ? L" tracker" : L" trackers");
            }
        } else if (model.oscState == OscState::Error) {
            status = L"Send failed. Check the destination on your PC.";
            color = yellow;
        } else if (model.oscState == OscState::Unavailable) status = L"Set a destination on your PC.";
        else if (model.oscState == OscState::Blocked || state.lock) status = L"Check OSC settings on your PC.";
        else status = L"Stopped";
        if (state.demo) status += L"    ·    Demo sends no packets.";
        text(status,{72,1069,1348,98},35,color,400);
        button({Action::Osc},model.osc,on ? L"Stop sending" : L"Start sending",nullptr,0,!on);
    }

    void footer() {
        static constexpr const wchar_t* reasons[] = { L"", L"Orbit UT is busy. Please wait.",
            L"Close VIVE Hub to use tracker controls.", L"Close HTC map setup to resume controls.",
            L"Complete pairing on your PC.", L"Close the dialog on your PC.",
            L"Check tracker status in Orbit UT on your PC." };
        std::wstring notice;
        Color color = secondary;
        if (model.toastUntil) {
            notice = model.message;
            if (model.level == 2) color = yellow;
        } else if (model.pendingUntil) notice = L"Waiting for Orbit UT…";
        else if (state.lock) notice = reasons[state.lock];
        else if (state.server && state.dongle == 0) notice = L"Check the dongle’s USB connection.";
        else if (std::any_of(state.rows.begin(),state.rows.end(),
                 [](const Tracker& t){return t.connected() && !t.control;}))
            notice = L"Waiting for a verified wireless connection.";
        if (!notice.empty()) text(notice,{72,1060,1348,103},32,color,400);
        if (state.server) button({Action::All},model.group,L"Power off all",L"\xE7E8",265);
        else button({Action::Start},model.group,L"Start server",nullptr,0,true);
    }

    void confirm() {
        const bool all = model.modal == Action::All;
        box({0,0,1920,1200},0,0x000000,.54f);
        const Rect dialog{432,339,1056,522};
        box(dialog,19,0x2c2c2c);
        box({432,627,1056,234},19,0x232323);
        box({432,627,1056,54},0,0x232323);
        line(432,627,1488,627,0x111111,2,.8f);
        border(dialog,19,white,2,.13f);
        const auto& t = state.rows[model.selected];
        const auto title = all ? L"Power off all trackers?" : L"Power off " + trackerName(t) + L"?";
        text(title,{496,382,960,80},48);
        const std::wstring stops = all && state.connected() > 1 ?
            L"Tracking will stop for " + std::to_wstring(state.connected()) + L" connected trackers." :
            L"Tracking will stop for this tracker.";
        text(stops,{496,468,955,60},35,secondary,400);
        text(state.demo ? L"Reset the demo to reconnect." :
            L"Use the physical power button to reconnect.",{496,524,955,60},35,secondary,400);
        button({Action::Cancel},model.cancel,L"Cancel",nullptr,0,true);
        button({Action::Confirm},model.confirm,all ? L"Power off all" : L"Power off");
    }

    void tabs() {
        auto tab = [&](Action action, Rect r, const wchar_t* name, bool active) {
            const bool over = model.hover.action == action;
            if (over) box(r,11,white,model.pressed.action == action ? .05f : .11f);
            const int weight = active ? 600 : 400;
            text(name,{r.x,r.y-8,r.w,r.h},49,active || over ? white : secondary,weight,center);
            if (active) {
                const int w = measure(name,49,weight);
                box({r.x+(r.w-w)/2,r.y+r.h-10,w,7},3.5f,accent);
            }
        };
        tab(Action::Trackers,model.trackersTab,L"Trackers",model.page == Action::Trackers);
        tab(Action::Live,model.liveTab,L"Live",model.live());
        tab(Action::OscTab,model.oscTab,L"OSC",model.page == Action::OscTab);
    }

    void liveControls() {
        const bool available = !sceneFailed && sample.count;
        std::wstring note;
        Color color = secondary;
        if (model.toastUntil) {
            note = model.message;
            if (model.level == 2) color = yellow;
        } else if (model.floorPendingUntil) note = L"Setting floor…";
        else if (available) {
            note = sample.floor ? L"Floor set" : L"Reference grid";
            if (sample.floorTracker) note += L" from Tracker " + std::to_wstring(sample.floorTracker);
            if (scene && !scene->HasModel()) note += L"    ·    Positions only";
            if (int(labels.size()) < sample.count) note += L"    ·    Off screen";
        }
        if (!note.empty()) {
            const int size = measure(note,32,400) > 930 ? 28 : 32;
            text(note,{72,1069,930,98},size,color,400);
        }
        if (available) {
            text(std::to_wstring(sample.count)+L" tracked",{1248,129,600,88},34,secondary,400,trailing);
            button({Action::Floor},model.floor,L"Set floor");
            button({Action::Top},model.top,L"Top");
            button({Action::Fit},model.fit,L"Fit all");
        } else {
            box(model.view,16,0x121822);
            const auto reason = sceneFailed ? L"Could not load Live. Switch tabs to retry." :
                !state.server ? L"Start the server in Trackers." :
                state.lock == 3 ? L"Tracking setup is in progress." :
                state.demo && !state.connected() ? L"Select Reset demo in Trackers to reconnect." :
                !state.connected() ? L"Turn on a paired tracker to see its position." :
                L"Waiting for tracking…";
            text(reason,model.view,40,secondary,400,center);
        }
    }

    ID3D11Texture2D* renderScene() {
        if (!model.shown || !model.live() || !state.generation || !sample.count || sceneFailed)
            return nullptr;
        try {
            if (!scene) scene = std::make_unique<LiveScene>(adapter.get(),root,modelPath);
            if (model.cameraAction == Action::Fit) scene->Fit();
            if (model.cameraAction == Action::Top) scene->Top();
            model.cameraAction = Action::None;
            const bool loaded = scene->HasModel();
            const auto prior = labels.size();
            auto image = scene->Draw(sample.poses.data(),sample.count,sample.floor,labels);
            if (loaded != scene->HasModel() || prior != labels.size()) model.dirty = true;
            if (image) return image;
        } catch (const winrt::hresult_error&) {
            // Keep the tracker controls accessible if this adapter cannot render Live.
        }
        model.livePoses(0,GetTickCount64());
        sceneFailed = model.dirty = true;
        return nullptr;
    }

    void drawLabels() {
        constexpr Color colors[]{0xffd14f,0x4fe6d1,0x8cc4ff,0xff916b,0xcfb0ff};
        constexpr Rect v = Model::view;
        constexpr int w = 184, h = 53;
        std::array<Rect,5> taken{};
        int n = 0;
        for (auto label : labels) {
            if (label.number < 1 || label.number > 5 || n >= 5) continue;
            const float cx = v.x + label.x, cy = v.y + label.y;
            const int x = std::clamp(int(cx)-w/2,v.x+8,v.x+v.w-w-8);
            const int y = std::clamp(int(cy-label.radius)-h-17,v.y+8,v.y+v.h-h-8);
            const Color color = colors[label.number-1];
            Rect r{x,y,w,h};
            for (int step=1; step<=10; ++step) {
                bool collision = false;
                for (int i=0; i<n; ++i)
                    if (std::abs(taken[i].x-x)<w+6 && std::abs(taken[i].y-r.y)<h+6) collision = true;
                if (!collision) break;
                const int shift = (step+1)/2 * (step%2 ? -1 : 1);
                r.y = std::clamp(y+shift*(h+7),v.y+8,v.y+v.h-h-8);
            }
            taken[n++] = r;
            if (r.y != y) line(float(x+w/2),float(r.y+h/2),cx,cy,color,2,.75f);
            if (!scene->HasModel()) dot(cx,cy,10,color);
            box(r,10,color);
            text(L"Tracker " + std::to_wstring(label.number),r,31,0x131b24,600,center);
        }
    }

    void draw(bool force) {
        // Redraw static text and buttons only when they change. Each Live
        // frame copies an on-GPU scene texture, then places the labels.
        auto image = renderScene();
        if (force || model.dirty) {
            dc->BeginDraw();
            background();
            header();
            if (state.generation) {
                tabs();
                if (model.live()) liveControls();
                else if (model.page == Action::OscTab) oscControls();
                else { list(); footer(); }
            } else {
                text(L"Waiting for Orbit UT…",{0,491,1920,164},43,secondary,400,center);
            }
            if (model.modal != Action::None) confirm();
            check_hresult(dc->EndDraw());
        }
        if (image) {
            constexpr auto v = Model::view;
            static_assert(v.w==LiveScene::Width && v.h==LiveScene::Height);
            context->CopySubresourceRegion(texture.get(),0,v.x,v.y,0,image,0,nullptr);
            dc->BeginDraw();
            drawLabels();
            check_hresult(dc->EndDraw());
        }
        model.dirty = motion = false;
    }
};

Panel::Panel(ID3D11Device* device, const fs::path& home, const fs::path& image, const fs::path& mesh) :
    impl(std::make_unique<Impl>(device,home,image,mesh)) {}
Panel::~Panel() = default;

void Panel::Visible(bool showing) {
    if (impl->model.shown == showing) return;
    const auto now = GetTickCount64();
    impl->model.visibility(showing,now);
    if (showing) impl->refresh.open(now);
    Report(showing ? "show\n" : "hide\n");
    if (!showing) impl->resetView();
    else if (impl->model.live()) Report("live 1\n");
}

void Panel::Pointer(const char* action, int x, int y) {
    auto& m = impl->model;
    // Consume any session or inventory change queued since the last frame
    // before committing a floor request on trigger release.
    if (m.pressed.action == Action::Floor && std::string_view(action) == "up") impl->read();
    const int dx = x-m.pointerX, dy = y-m.pointerY;
    const bool live = m.live();
    const auto cmd = m.pointer(action,x,y,GetTickCount64());
    if (!cmd.empty()) Report(cmd.c_str());
    if (live != m.live()) impl->resetView();
    if (impl->scene && m.pressed.action == Action::View && std::string_view(action) == "move") {
        impl->scene->Rotate(float(dx),float(dy));
        impl->motion = true;
    }
}

void Panel::Scroll(float steps) {
    const auto& m = impl->model;
    if (impl->scene && m.live() && m.hover.action == Action::View && std::isfinite(steps)) {
        impl->scene->Zoom(std::clamp(steps,-3.f,3.f));
        impl->motion = true;
    }
}

ID3D11Texture2D* Panel::Frame(bool force) {
    impl->read();
    const auto now = GetTickCount64();
    impl->model.tick(now);
    if (impl->sample.expire(now)) impl->model.dirty = true;
    if (impl->model.shown) {
        // Never overwrite a valid texture with the loading screen merely
        // because the first pipe round trip hasn't finished. Input is reset.
        if (!impl->state.generation) {
            if (now < impl->refresh.deferUntil) return nullptr;
            if (impl->refresh.request(now)) Report(impl->model.live() ? "sync 1\n" : "sync 0\n");
        } else {
            const bool changed = force || impl->model.dirty || impl->motion;
            if (!impl->refresh.present(now,changed)) return nullptr;
            if (!changed) return impl->texture.get();
        }
    }
    if (!force && (!impl->model.shown || (!impl->model.dirty && !impl->motion))) return nullptr;
    impl->draw(force);
    return impl->texture.get();
}
