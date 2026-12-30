// What really reaches the screen: follows the swap chain that Windows shows, behind frame generation and HDR output. Counting costs nothing worth mentioning and is always on;
// Start() also writes down every picture with its times and, if wanted, a strip of the picture itself. For tests.
#pragma once
#include <d3d12.h>
#include <dxgi1_6.h>
#include <cstdint>

// What PhoticFrames.dll (our change to AMD's code) hangs onto the swap chain before each picture. Times are QueryPerformanceCounter.
struct FrameNote { uint32_t kind, made; int64_t begun, ready, target; };   // kind: 0 to 2 = the first to third made one, 3 = real. begun: its copy to the screen was sent off. ready: the card had done it. target: when it should go out

namespace watch
{
    void Follow(IDXGISwapChain1* chain, IUnknown* queue);   // the real swap chain, right after Windows made it
    void GameFrame();                                       // the game hands over a finished frame
    struct Counts { uint32_t real, made, plain, seen; };    // pictures given to the screen so far. plain: while nothing makes frames. seen: refreshes of the screen that brought a new picture
    Counts Get();
    bool Start(int strips);                                 // strips: how many pictures to keep a strip of
    bool Stop(const wchar_t* file);                         // writes <file>.csv and <file>.raw
}
