#pragma once
#include <d3d11.h>
#include <filesystem>
#include <memory>
#include <optional>
#include <vector>

struct LivePoseVR { int number; float x,y,z,qx,qy,qz,qw; };
struct LiveLabelVR { int number; float x,y,radius; };

class LiveScene {
    struct Impl;
    std::unique_ptr<Impl> impl;
public:
    static constexpr int Width = 1776, Height = 770;
    LiveScene(ID3D11Device* device, const std::filesystem::path& home, const std::filesystem::path& modelPath);
    ~LiveScene();
    void Fit();
    void Top();
    void Rotate(float dx, float dy);
    void Zoom(float steps);
    bool HasModel() const;

    // Coordinates refer to the top left of this texture. The caller may copy
    // the returned image on the same device before the next call to Draw.
    ID3D11Texture2D* Draw(const LivePoseVR* poses, int count, std::optional<float> floor,
                          std::vector<LiveLabelVR>& labels);
};
