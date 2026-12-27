#pragma once
#include <d3d11.h>
#include <filesystem>
#include <memory>

// Native and SteamVR previews use the same texture and input path.
void Report(const char* text);

class Panel {
    struct Impl;
    std::unique_ptr<Impl> impl;
public:
    static constexpr int Width = 1920, Height = 1200;
    Panel(ID3D11Device* device, const std::filesystem::path& home, const std::filesystem::path& photo,
          const std::filesystem::path& modelPath);
    ~Panel();
    void Visible(bool showing);
    void Pointer(const char* action, int x, int y);
    void Scroll(float steps);
    ID3D11Texture2D* Frame(bool force = false);
};
