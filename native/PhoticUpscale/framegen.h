// FSR frame generation: takes over the game's swap chain when it is made, and shows one to three made-up frames before every real one.
#pragma once
#include <d3d12.h>
#include <cstdint>
#include "frame_hooks.h"

// Must match FrameGen.cs.
struct FrameJob
{
    ID3D12Resource *depth, *motion, *noHud, *black, *white; // the first three with the top of the picture first, like the screen. black, white: the HUD drawn onto these, half floats, bottom first; null = the HUD stands still with what is behind it
    float jitterX, jitterY, deltaMs, nearest, farthest, tall;   // tall: vertical angle of view in radians
    uint32_t smallW, smallH, reset, debug;      // debug: 1 = show only made-up frames, 2 = AMD's own debug view, 3 = without the picture without HUD, 4 = coloured bars at the top when it starts anew
    float at[3], up[3], right[3], forward[3], motionX, motionY, gamma, hudWhite; // gamma: 1 / the game's Gamma option, where it is in the picture; hudWhite: in nits, for HDR
    uint32_t extra, nvidia;                     // made frames for every real one: 1 to 3; 1 = let NVIDIA's network make them
    float viewToClip[16], clipToView[16], clipToPrev[16], prevToClip[16]; // for NVIDIA only: vector times matrix, row by row, without jitter
};
struct FrameStats { uint32_t taken, made, prepared, failed, lastError, on, width, height, format, buffers, resized, extra, resetChain, resetGame; };

namespace framegen
{
    void Log(const char* f, ...);               // in upscale.cpp
    bool Take(const wchar_t* folder);           // loads AMD's part
    bool MakeChain(const hooks::SwapChainRequest& q, IDXGISwapChain1** result); // when the game asks for its swap chain
    void Drop();                                // before the screen buffers change: lets go of everything made for the old ones
    void Next(const FrameJob& j);               // render thread: the settings the next marker uses
    void AtMarker(ID3D12GraphicsCommandList* list, ID3D12Device* device);   // this list holds the frame's finished picture
    FrameStats Get();
    bool Dump(int pictures); int Dumped(const wchar_t* file); // for tests
}

namespace fsr
{
    struct Settings { ID3D12Resource *color, *depth, *motion, *output; float jitterX, jitterY, deltaMs, motionX, motionY, nearest, farthest, tall, sharpness; uint32_t smallW, smallH, fullW, fullH; bool reset, own; };  // own: the built-in FSR 3, even if AMD's signed files are there
    bool Load(const wchar_t* folder, bool withSigned); bool Ready();
    uint32_t Draw(ID3D12GraphicsCommandList* list, ID3D12Device* device, const Settings& s, bool& made);   // 0 = fine
}
