// Native Direct3D 11 renderer shared by desktop Live and the VR dashboard.
// The host supplies the camera, poses and assets for both output paths.
#include <windows.h>
#include <wrl/client.h>
#include <dxgi1_3.h>
#include <d3d11.h>
#include <memory>
#include "RoomVS.h"
#include "RoomPS.h"
#include "BodyVS.h"
#include "BodyPS.h"

using Microsoft::WRL::ComPtr;
// Windows App SDK microsoft.ui.xaml.media.dxinterop.h (WinUI 3).
struct __declspec(uuid("63aad0b8-7c24-40ff-85a8-640d944cc325")) PanelNative : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE SetSwapChain(IDXGISwapChain*) = 0;
};
static void check(HRESULT result) { if (FAILED(result)) throw result; }
static constexpr UINT FrameBytes = 140 * sizeof(float);
static constexpr DXGI_FORMAT Format = DXGI_FORMAT_B8G8R8A8_UNORM;
struct Scene {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context, dashboard;
    ComPtr<IDXGISwapChain2> chain;
    ComPtr<PanelNative> panel;
    ComPtr<ID3D11Texture2D> back, multisample;
    ComPtr<ID3D11RenderTargetView> target;
    ComPtr<ID3D11DepthStencilView> depth;
    ComPtr<ID3D11VertexShader> roomVS, bodyVS;
    ComPtr<ID3D11PixelShader> roomPS, bodyPS;
    ComPtr<ID3D11Buffer> uniforms, mesh;
    ComPtr<ID3D11InputLayout> layout;
    ComPtr<ID3D11SamplerState> sampler;
    ComPtr<ID3D11ShaderResourceView> albedo, gloss;
    ComPtr<ID3D11RasterizerState> raster;
    UINT vertices = 0, width = 0, height = 0, samples = 1;
    float dpi = 0;

    void setup(ID3D11Device* supplied = nullptr) {
        if (supplied) {
            // Record independently of Direct2D's state on the headset adapter.
            device = supplied;
            device->GetImmediateContext(&dashboard);
            check(device->CreateDeferredContext(0,&context));
        } else {
            D3D_FEATURE_LEVEL fl = D3D_FEATURE_LEVEL_11_0;
            check(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                &fl,1,D3D11_SDK_VERSION,&device,nullptr,&context));
            UINT a=0,b=0;
            if (SUCCEEDED(device->CheckMultisampleQualityLevels(Format,4,&a)) &&
                SUCCEEDED(device->CheckMultisampleQualityLevels(DXGI_FORMAT_D24_UNORM_S8_UINT,4,&b)) && a && b) samples=4;
        }
        check(device->CreateVertexShader(sRoomVS,sizeof(sRoomVS),nullptr,&roomVS));
        check(device->CreateVertexShader(sBodyVS,sizeof(sBodyVS),nullptr,&bodyVS));
        check(device->CreatePixelShader(sRoomPS,sizeof(sRoomPS),nullptr,&roomPS));
        check(device->CreatePixelShader(sBodyPS,sizeof(sBodyPS),nullptr,&bodyPS));
        const D3D11_INPUT_ELEMENT_DESC fmt[] = {
            {"POSITION",0,DXGI_FORMAT_R32G32B32_FLOAT,0,0,D3D11_INPUT_PER_VERTEX_DATA,0},
            {"NORMAL",0,DXGI_FORMAT_R32G32B32_FLOAT,0,12,D3D11_INPUT_PER_VERTEX_DATA,0},
            {"TEXCOORD",0,DXGI_FORMAT_R32G32_FLOAT,0,24,D3D11_INPUT_PER_VERTEX_DATA,0}
        };
        check(device->CreateInputLayout(fmt,3,sBodyVS,sizeof(sBodyVS),&layout));
        D3D11_BUFFER_DESC desc{};
        desc.ByteWidth = FrameBytes;
        desc.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        check(device->CreateBuffer(&desc,nullptr,&uniforms));
        D3D11_RASTERIZER_DESC rs{};
        rs.FillMode = D3D11_FILL_SOLID;
        rs.CullMode = D3D11_CULL_NONE;
        rs.DepthClipEnable = TRUE;
        rs.MultisampleEnable = TRUE;
        check(device->CreateRasterizerState(&rs,&raster));
        D3D11_SAMPLER_DESC sd{};
        sd.Filter = D3D11_FILTER_ANISOTROPIC;
        sd.AddressU = sd.AddressV = sd.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
        sd.MaxAnisotropy = 4;
        sd.MaxLOD = D3D11_FLOAT32_MAX;
        sd.ComparisonFunc = D3D11_COMPARISON_NEVER;
        check(device->CreateSamplerState(&sd,&sampler));
    }

    void texture(const BYTE* pixels, UINT n, ID3D11ShaderResourceView** dest) {
        D3D11_TEXTURE2D_DESC td{};
        td.Width = td.Height = n;
        td.ArraySize=1; td.Format=Format; td.SampleDesc.Count=1;
        td.BindFlags = D3D11_BIND_SHADER_RESOURCE | D3D11_BIND_RENDER_TARGET;
        td.MiscFlags = D3D11_RESOURCE_MISC_GENERATE_MIPS;
        ComPtr<ID3D11Texture2D> t;
        check(device->CreateTexture2D(&td,nullptr,&t));
        context->UpdateSubresource(t.Get(),0,nullptr,pixels,n*4,0);
        check(device->CreateShaderResourceView(t.Get(),nullptr,dest));
        context->GenerateMips(*dest);
    }

    void load(const void* data, UINT n, const BYTE* image, const BYTE* spec, UINT side) {
        D3D11_BUFFER_DESC desc{};
        desc.ByteWidth=n*32; desc.Usage=D3D11_USAGE_IMMUTABLE; desc.BindFlags=D3D11_BIND_VERTEX_BUFFER;
        D3D11_SUBRESOURCE_DATA init{data,0,0};
        check(device->CreateBuffer(&desc,&init,&mesh));
        texture(image,side,&albedo);
        texture(spec,side,&gloss);
        vertices=n;
    }

    void attach(IUnknown* host,UINT w,UINT h,float scale) {
        if (!chain) {
            check(host->QueryInterface(IID_PPV_ARGS(&panel)));
            ComPtr<IDXGIDevice> dxgi;
            check(device.As(&dxgi));
            ComPtr<IDXGIAdapter> adapter;
            check(dxgi->GetAdapter(&adapter));
            ComPtr<IDXGIFactory2> factory;
            check(adapter->GetParent(IID_PPV_ARGS(&factory)));
            DXGI_SWAP_CHAIN_DESC1 desc{};
            desc.Width=w; desc.Height=h; desc.Format=Format;
            desc.SampleDesc.Count=1;
            desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;
            desc.BufferCount=2;
            desc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
            desc.Scaling=DXGI_SCALING_STRETCH;
            desc.AlphaMode=DXGI_ALPHA_MODE_PREMULTIPLIED;
            ComPtr<IDXGISwapChain1> swap;
            check(factory->CreateSwapChainForComposition(device.Get(),&desc,nullptr,&swap));
            check(swap.As(&chain));
            check(panel->SetSwapChain(chain.Get()));
        }
        if (width==w && height==h && dpi==scale && target && depth) return;
        context->OMSetRenderTargets(0,nullptr,nullptr);
        target.Reset(); depth.Reset(); back.Reset(); multisample.Reset();
        if (width) check(chain->ResizeBuffers(2,w,h,Format,0));
        width=w; height=h; dpi=scale;
        DXGI_MATRIX_3X2_F transform{1/scale,0,0,1/scale,0,0};
        check(chain->SetMatrixTransform(&transform));
        check(chain->GetBuffer(0,IID_PPV_ARGS(&back)));
        createTargets();
    }

    void createTargets() {
        D3D11_TEXTURE2D_DESC td{};
        td.Width=width; td.Height=height; td.MipLevels=td.ArraySize=1;
        td.SampleDesc.Count=samples;
        td.Format=Format; td.BindFlags=D3D11_BIND_RENDER_TARGET;
        if(dashboard) check(device->CreateTexture2D(&td,nullptr,&back));
        if(samples>1) check(device->CreateTexture2D(&td,nullptr,&multisample));
        check(device->CreateRenderTargetView(samples>1 ? multisample.Get() : back.Get(),nullptr,&target));
        td.Format=DXGI_FORMAT_D24_UNORM_S8_UINT;
        td.BindFlags=D3D11_BIND_DEPTH_STENCIL;
        ComPtr<ID3D11Texture2D> buffer;
        check(device->CreateTexture2D(&td,nullptr,&buffer));
        check(device->CreateDepthStencilView(buffer.Get(),nullptr,&depth));
    }

    HRESULT draw(const float* frame, UINT count) {
        if (!target || !depth) return E_UNEXPECTED;
        context->UpdateSubresource(uniforms.Get(),0,nullptr,frame,0,0);
        D3D11_VIEWPORT viewport{0,0,float(width),float(height),0,1};
        context->RSSetViewports(1,&viewport);
        context->RSSetState(raster.Get());
        context->VSSetConstantBuffers(0,1,uniforms.GetAddressOf());
        context->PSSetConstantBuffers(0,1,uniforms.GetAddressOf());
        context->OMSetRenderTargets(1,target.GetAddressOf(),nullptr);
        context->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->IASetInputLayout(nullptr);
        context->VSSetShader(roomVS.Get(),nullptr,0);
        context->PSSetShader(roomPS.Get(),nullptr,0);
        context->Draw(3,0);
        if (vertices && count) {
            context->ClearDepthStencilView(depth.Get(),D3D11_CLEAR_DEPTH,1,0);
            context->OMSetRenderTargets(1,target.GetAddressOf(),depth.Get());
            UINT stride=32,offset=0;
            context->IASetVertexBuffers(0,1,mesh.GetAddressOf(),&stride,&offset);
            context->IASetInputLayout(layout.Get());
            context->VSSetShader(bodyVS.Get(),nullptr,0);
            context->PSSetShader(bodyPS.Get(),nullptr,0);
            context->PSSetSamplers(0,1,sampler.GetAddressOf());
            ID3D11ShaderResourceView* maps[]={albedo.Get(),gloss.Get()};
            context->PSSetShaderResources(0,2,maps);
            context->DrawInstanced(vertices,count,0,0);
        }
        context->OMSetRenderTargets(0,nullptr,nullptr);
        if(samples>1) context->ResolveSubresource(back.Get(),0,multisample.Get(),0,Format);
        if (dashboard) {
            ComPtr<ID3D11CommandList> commands;
            HRESULT hr = context->FinishCommandList(FALSE,&commands);
            if (FAILED(hr)) return hr;
            dashboard->ExecuteCommandList(commands.Get(),TRUE);
            return S_OK;
        }
        HRESULT hr=chain->Present(0,DXGI_PRESENT_DO_NOT_WAIT);
        return hr==DXGI_ERROR_WAS_STILL_DRAWING ? S_FALSE : hr;
    }

    ~Scene() {
        if (panel) panel->SetSwapChain(nullptr);
        if (context) context->ClearState();
    }
};

#define API extern "C" __declspec(dllexport)
API HRESULT SceneCreate(Scene** result) noexcept {
    try {
        auto s = std::make_unique<Scene>();
        s->setup();
        *result=s.release();
        return S_OK;
    } catch(HRESULT e) {return e;} catch(...) {return E_FAIL;}
}
// The returned texture is borrowed for the lifetime of the scene.
API HRESULT SceneCreateOffscreen(ID3D11Device* device,UINT w,UINT h,Scene** result,ID3D11Texture2D** image) noexcept {
    if (!device || !result || !image || !w || !h || w>8192 || h>8192) return E_INVALIDARG;
    try {
        auto s=std::make_unique<Scene>();
        s->setup(device);
        s->width=w;
        s->height=h;
        s->createTargets();
        *image=s->back.Get();
        *result=s.release();
        return S_OK;
    } catch(HRESULT e) {return e;} catch(...) {return E_FAIL;}
}
API HRESULT SceneMesh(Scene* s, const void* data, UINT n, const BYTE* image, const BYTE* spec, UINT side) noexcept {
    if (!s || !data || !image || !spec || n<3 || n>3000000 || side<1 || side>4096) return E_INVALIDARG;
    try {s->load(data,n,image,spec,side); return S_OK;}
    catch(HRESULT e) {return e;} catch(...) {return E_FAIL;}
}
API HRESULT SceneSize(Scene* s,IUnknown* panel,UINT w,UINT h,float scale) noexcept {
    if (!s || s->dashboard || !panel || w<1 || h<1 || w>8192 || h>8192 || !(scale>0)) return E_INVALIDARG;
    try {s->attach(panel,w,h,scale);return S_OK;}
    catch(HRESULT e) {return e;} catch(...) {return E_FAIL;}
}
API HRESULT SceneDraw(Scene* s,const float* frame,UINT count) noexcept {
    if (!s || !frame || count>5) return E_INVALIDARG;
    return s->draw(frame,count);
}
API void SceneDestroy(Scene* s) noexcept { delete s; }
