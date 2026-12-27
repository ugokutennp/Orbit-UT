#pragma once

#include <windows.h>
#include <d3d11.h>
#include <filesystem>

class Panel;
int RunPreview(HWND source, ID3D11Device* device, Panel& ui, const std::filesystem::path& iconPath);
