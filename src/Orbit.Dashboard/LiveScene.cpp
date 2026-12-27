#include "LiveScene.h"
#include "LiveMesh.h"
#include <algorithm>
#include <chrono>
#include <future>

using namespace DirectX;
namespace fs = std::filesystem;

namespace {
constexpr float fov=.73f, markerRadius=.049f;
constexpr float width=float(LiveScene::Width), height=float(LiveScene::Height);
constexpr XMFLOAT4 colors[]{
    {1,.82f,.31f,1}, {.31f,.90f,.82f,1}, {.55f,.77f,1,1}, {1,.57f,.42f,1}, {.81f,.69f,1,1}
};
// Row-major layout defined by Scene.hlsl and shared with the desktop renderer.
struct Uniforms {
    XMFLOAT4X4 camera, inverse, world[5];
    XMFLOAT4 eye, grid, color[5];
};
static_assert(sizeof(Uniforms)==140*sizeof(float));

struct Scene;
class Module {
    HMODULE dll;
public:
    explicit Module(const fs::path& home) : dll(LoadLibraryExW((home/L"Orbit.Scene.dll").c_str(),
        nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32)) {
        if (!dll) winrt::throw_last_error();
    }
    ~Module() { FreeLibrary(dll); }
    Module(const Module&)=delete;
    Module& operator=(const Module&)=delete;
    template<class F> F get(const char* name) const {
        FARPROC address=GetProcAddress(dll,name);
        if (!address) winrt::throw_last_error();
        return reinterpret_cast<F>(address);
    }
};
} // namespace

struct LiveScene::Impl {
    Module dll;
    using Create=HRESULT(*)(ID3D11Device*,UINT,UINT,Scene**,ID3D11Texture2D**);
    using Upload=HRESULT(*)(Scene*,const void*,UINT,const BYTE*,const BYTE*,UINT);
    using DrawFrame=HRESULT(*)(Scene*,const float*,UINT);
    using Destroy=void(*)(Scene*);
    Upload upload=dll.get<Upload>("SceneMesh");
    DrawFrame draw=dll.get<DrawFrame>("SceneDraw");
    Destroy destroy=dll.get<Destroy>("SceneDestroy");
    Scene* scene{};
    ID3D11Texture2D* image{};
    std::future<live_mesh::Mesh> pending;
    bool hasModel{}, manual{};
    unsigned previousMask{};
    XMFLOAT3 center{};
    float yaw=.32f, elevation=.51f, distance=.55f, gridY=-.2f;

    Impl(ID3D11Device* device,const fs::path& home,const fs::path& modelPath) : dll(home) {
        auto create=dll.get<Create>("SceneCreateOffscreen");
        if (!modelPath.empty()) {
            try { pending=std::async(std::launch::async,live_mesh::load,modelPath); }
            catch (const std::system_error&) { /* Keep position labels if a worker is unavailable. */ }
        }
        winrt::check_hresult(create(device,Width,Height,&scene,&image));
    }
    ~Impl() { destroy(scene); }

    void loadIfReady() {
        if (!pending.valid() || pending.wait_for(std::chrono::seconds(0))!=std::future_status::ready) return;
        try {
            const auto mesh=pending.get();
            hasModel=SUCCEEDED(upload(scene,mesh.vertices.data(),UINT(mesh.vertices.size()),
                mesh.color.data(),mesh.gloss.data(),live_mesh::side));
        } catch (...) { hasModel=false; } // A missing or invalid local asset only disables the mesh.
    }

    void reset(const LivePoseVR* poses,int count) {
        XMVECTOR sum=XMVectorZero();
        float minY=poses[0].y;
        for (int i=0;i<count;++i) {
            const auto& p=poses[i];
            sum+=XMVectorSet(p.x,p.y,p.z,0);
            minY=std::min(minY,p.y);
        }
        const auto mean=XMVectorScale(sum,1.f/float(count));
        XMStoreFloat3(&center,mean);
        float radius=0;
        for (int i=0;i<count;++i) {
            const auto& p=poses[i];
            radius=std::max(radius,XMVectorGetX(XMVector3Length(XMVectorSet(p.x,p.y,p.z,0)-mean)));
        }
        gridY=minY-std::clamp(radius*.4f,.115f,.26f);
        // The dashboard is wider than the desktop viewport. Start closer,
        // then adjust for the actual projected extent in render().
        distance=std::clamp(.38f+radius*1.95f,.38f,100.f);
        yaw=.32f;
        elevation=.51f;
        manual=false;
    }

    ID3D11Texture2D* render(const LivePoseVR* poses,int count,std::optional<float> floor,
                             std::vector<LiveLabelVR>& labels) {
        labels.clear();
        if (count<0 || count>5 || (count && !poses)) return nullptr;
        loadIfReady();
        unsigned mask=0;
        for (int i=0;i<count;++i) {
            const auto& p=poses[i];
            if (p.number<1 || p.number>5 || !std::isfinite(p.x) || !std::isfinite(p.y) || !std::isfinite(p.z))
                return nullptr;
            mask|=1u<<(p.number-1);
        }
        if (count && (!previousMask || (mask!=previousMask && !manual))) reset(poses,count);
        previousMask=mask;
        const XMVECTOR focus=XMLoadFloat3(&center);
        const XMVECTOR forward=XMVectorSet(std::sin(yaw)*std::cos(elevation),std::sin(elevation),
                                           std::cos(yaw)*std::cos(elevation),0);
        const auto projection=XMMatrixPerspectiveFovRH(fov,width/height,.005f,300);
        XMVECTOR eye{};
        auto cameraMatrix=[&](){
            eye=focus+XMVectorScale(forward,distance);
            return XMMatrixLookAtRH(eye,focus,XMVectorSet(0,1,0,0))*projection;
        };
        auto camera=cameraMatrix();
        if (!manual) {
            // As on the desktop, retain a stable origin when a tracker moves.
            // Pull back only if it approaches the edge of the viewport.
            float extra=0;
            for (int i=0;i<count;++i) {
                const auto& p=poses[i];
                const auto clip=XMVector3Transform(XMVectorSet(p.x,p.y,p.z,1),camera);
                const auto required=std::max(std::abs(XMVectorGetX(clip))/.78f,std::abs(XMVectorGetY(clip))/.66f);
                extra=std::max(extra,required-XMVectorGetW(clip));
            }
            if (extra>.001f) {
                distance=std::min(100.f,distance+extra+.05f);
                camera=cameraMatrix();
            }
        }
        Uniforms frame{};
        XMStoreFloat4x4(&frame.camera,camera);
        XMStoreFloat4x4(&frame.inverse,XMMatrixInverse(nullptr,camera));
        XMStoreFloat4(&frame.eye,XMVectorSetW(eye,1));
        const float step=distance<.4f ? .05f : distance<1.5f ? .1f : distance<3.f ? .25f : distance<7.f ? .5f : 1.f;
        frame.grid={floor.value_or(gridY),step,float(count),markerRadius};
        for (int i=0;i<count;++i) {
            const auto& p=poses[i];
            const auto position=XMVectorSet(p.x,p.y,p.z,1);
            auto q=XMVectorSet(p.qx,p.qy,p.qz,p.qw);
            const float norm=XMVectorGetX(XMQuaternionLengthSq(q));
            if (!std::isfinite(norm) || norm<1.e-6f) return nullptr;
            // DirectXMath concatenates in the opposite argument order to
            // System.Numerics. Apply the same local 180 degree X correction.
            auto rotation=XMQuaternionMultiply(XMVectorSet(1,0,0,0),XMQuaternionNormalize(q));
            auto world=XMMatrixRotationQuaternion(rotation);
            world.r[3]=position;
            XMStoreFloat4x4(&frame.world[i],world);
            frame.color[i]=colors[p.number-1];
            const auto clip=XMVector3Transform(position,camera);
            const float w=XMVectorGetW(clip), x=XMVectorGetX(clip), y=XMVectorGetY(clip);
            if (w>.005f && std::abs(x)<=w && std::abs(y)<=w)
                labels.push_back({p.number,(.5f+.5f*x/w)*width,(.5f-.5f*y/w)*height,
                                  markerRadius*height/(2*w*std::tan(fov*.5f))});
        }
        winrt::check_hresult(draw(scene,reinterpret_cast<const float*>(&frame),UINT(count)));
        return image;
    }
};

LiveScene::LiveScene(ID3D11Device* device,const fs::path& home,const fs::path& modelPath)
    : impl(std::make_unique<Impl>(device,home,modelPath)) {}
LiveScene::~LiveScene()=default;
void LiveScene::Fit() { impl->previousMask=0; impl->manual=false; }
void LiveScene::Top() { impl->yaw=0; impl->elevation=XM_PIDIV2-.001f; impl->manual=true; }
void LiveScene::Rotate(float dx,float dy) {
    impl->yaw-=dx*.004f;
    impl->elevation=std::clamp(impl->elevation+dy*.004f,-1.55f,1.5698f);
    impl->manual=true;
}
void LiveScene::Zoom(float steps) {
    impl->distance=std::clamp(impl->distance*std::pow(.875f,steps),.105f,100.f);
    impl->manual=true;
}
bool LiveScene::HasModel() const { return impl->hasModel; }
ID3D11Texture2D* LiveScene::Draw(const LivePoseVR* poses,int count,std::optional<float> floor,
                                std::vector<LiveLabelVR>& labels) {
    return impl->render(poses,count,floor,labels);
}
