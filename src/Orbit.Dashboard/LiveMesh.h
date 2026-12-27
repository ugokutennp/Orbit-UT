#pragma once
#include <DirectXMath.h>
#include <wincodec.h>
#include <winrt/base.h>
#include <array>
#include <cmath>
#include <filesystem>
#include <fstream>
#include <sstream>
#include <stdexcept>
#include <vector>

namespace live_mesh {
using namespace DirectX;
using winrt::check_hresult;
using winrt::com_ptr;
namespace fs = std::filesystem;
constexpr UINT side = 1024;

struct Vertex { XMFLOAT3 position, normal; XMFLOAT2 uv; };
static_assert(sizeof(Vertex) == 32);
struct Mesh {
    std::vector<Vertex> vertices;
    std::vector<BYTE> color, gloss;
};

inline void verify(bool condition) {
    if (!condition) throw std::runtime_error("Unsupported tracker model");
}

inline std::vector<BYTE> bytes(const fs::path& file, size_t limit) {
    std::ifstream stream(file,std::ios::binary | std::ios::ate);
    const std::streamoff size=stream.tellg();
    verify(size > 0 && size <= static_cast<std::streamoff>(limit));
    std::vector<BYTE> data(static_cast<size_t>(size));
    stream.seekg(0);
    verify(bool(stream.read(reinterpret_cast<char*>(data.data()),size)));
    return data;
}

// The installed HTC model uses indexed textured triangles and quads. Match
// TrackerMesh.Load's bounds and UV convention. Never follow material paths.
inline std::vector<Vertex> geometry(const fs::path& file) {
    auto data=bytes(file,8u<<20);
    std::istringstream obj(std::string(reinterpret_cast<char*>(data.data()), data.size()));
    std::vector<XMFLOAT3> positions, normals;
    std::vector<XMFLOAT2> uvs;
    std::vector<Vertex> out;
    std::string line;
    while (std::getline(obj,line)) {
        verify(line.size() <= 4096);
        std::istringstream fields(line.substr(0,line.find('#')));
        std::string kind;
        if (!(fields>>kind)) continue;
        auto scalar=[&](){
            float value{};
            verify(bool(fields>>value) && std::isfinite(value) && std::abs(value) <= 10000.f);
            return value;
        };
        if (kind == "v" || kind == "vn") {
            auto& values=kind == "v" ? positions : normals;
            verify(values.size()<150000);
            const XMFLOAT3 v{scalar(),scalar(),scalar()};
            if (kind=="vn") verify(v.x || v.y || v.z);
            values.push_back(v);
        } else if (kind == "vt") {
            verify(uvs.size()<150000);
            uvs.push_back({scalar(),1.f-scalar()});
        } else if (kind == "f") {
            auto index=[&](size_t size, bool slash){
                int n{};
                verify(bool(fields>>n) && n && n>=-int(size) && n<=int(size));
                if (slash) verify(fields.get()=='/');
                return n>0 ? size_t(n-1) : size_t(int(size)+n);
            };
            auto vertex=[&](){
                auto p=index(positions.size(),true);
                auto uv=index(uvs.size(),true);
                auto n=index(normals.size(),false);
                return Vertex{positions[p],normals[n],uvs[uv]};
            };
            const auto a=vertex(), b=vertex(), c=vertex();
            auto triangle=[&](const Vertex& second,const Vertex& third) {
                const auto origin=XMLoadFloat3(&a.position);
                auto cross=XMVector3Cross(XMLoadFloat3(&second.position)-origin,XMLoadFloat3(&third.position)-origin);
                verify(out.size()<600000 && XMVectorGetX(XMVector3LengthSq(cross))>0.f);
                out.insert(out.end(),{a,second,third});
            };
            triangle(b,c);
            if (!(fields>>std::ws).eof()) triangle(c,vertex());
        } else {
            verify(kind=="g" || kind=="o" || kind=="s" || kind=="mtllib" || kind=="usemtl");
            continue;
        }
        verify((fields>>std::ws).eof());
    }
    verify(!out.empty());
    return out;
}

inline std::vector<BYTE> texture(IWICImagingFactory* wic, const fs::path& file) {
    auto data=bytes(file,16u<<20);
    com_ptr<IWICStream> stream;
    check_hresult(wic->CreateStream(stream.put()));
    check_hresult(stream->InitializeFromMemory(data.data(),DWORD(data.size())));
    com_ptr<IWICBitmapDecoder> decoder;
    check_hresult(wic->CreateDecoder(GUID_ContainerFormatPng,&GUID_VendorMicrosoft,decoder.put()));
    check_hresult(decoder->Initialize(stream.get(),WICDecodeMetadataCacheOnDemand));
    com_ptr<IWICBitmapFrameDecode> frame;
    check_hresult(decoder->GetFrame(0,frame.put()));
    UINT w{},h{};
    check_hresult(frame->GetSize(&w,&h));
    verify(w==side && h==side);
    com_ptr<IWICFormatConverter> converter;
    check_hresult(wic->CreateFormatConverter(converter.put()));
    check_hresult(converter->Initialize(frame.get(),GUID_WICPixelFormat32bppBGRA,
        WICBitmapDitherTypeNone,nullptr,0,WICBitmapPaletteTypeCustom));
    std::vector<BYTE> pixels(side*side*4);
    check_hresult(converter->CopyPixels(nullptr,side*4,UINT(pixels.size()),pixels.data()));
    return pixels;
}

// Only the CPU reads files and decodes textures on this worker. GPU resources
// are created by the render loop when the complete mesh becomes available.
inline Mesh load(const fs::path& file) {
    verify(file.is_absolute() && !file.native().starts_with(L"\\\\") &&
           _wcsicmp(file.filename().c_str(),L"Vive_Ultimate_Tracker.obj")==0);
    Mesh result;
    result.vertices=geometry(file);
    check_hresult(CoInitializeEx(nullptr,COINIT_MULTITHREADED));
    struct Cleanup { ~Cleanup(){ CoUninitialize(); } } cleanup;
    com_ptr<IWICImagingFactory> wic;
    check_hresult(CoCreateInstance(CLSID_WICImagingFactory,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(wic.put())));
    auto stem=(file.parent_path()/file.stem()).wstring();
    result.color=texture(wic.get(),stem+L"_BaseColor.png");
    try { result.gloss=texture(wic.get(),stem+L"_Specular.png"); }
    catch (...) { result.gloss.resize(result.color.size()); }
    return result;
}
} // namespace live_mesh
