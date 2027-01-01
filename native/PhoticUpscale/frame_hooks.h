// Two things a plugin in Unity 2019.4 cannot get from Unity's own interface:
//  1. A place in the middle of Unity's own command list, in the right order, in the same frame ("marker").
//     Unity runs a compute shader with a size nothing else uses. We see that call pass by and record our own work there instead.
//     Unity has then already put the textures bound to that shader into the states DLSS and FSR ask for.
//  2. A say in how the game's swap chain is made, which FSR frame generation needs.
#pragma once
#include <windows.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <cstdint>

namespace hooks
{
    // The marker is Dispatch(kMarkerX, kMarkerY, id). id is 1 to 64. PhoticNative.dll has a copy of this with a size of its own.
#ifndef PHOTIC_MARKER_X
#define PHOTIC_MARKER_X 61
#endif
    constexpr UINT kMarkerX = PHOTIC_MARKER_X, kMarkerY = 53, kMaxId = 64;

    // Called on whichever thread records the list. The list is open. Anything may be recorded in it, except render passes and Close.
    // The heaps, compute signature, compute arguments and pipeline are put back afterwards.
    using MarkerFn = void (*)(ID3D12GraphicsCommandList* list, UINT id);
    bool InstallMarker(ID3D12Device* device, MarkerFn fn);

    // Called instead of the game's own swap chain creation. Return false to let the original go ahead.
    // For D3D12 "queue" is the command queue that will present.
    struct SwapChainRequest
    {
        IDXGIFactory* factory; IUnknown* queue; HWND window;
        DXGI_SWAP_CHAIN_DESC1 desc; DXGI_SWAP_CHAIN_FULLSCREEN_DESC fullscreen; bool hasFullscreen;
    };
    using SwapChainFn = bool (*)(const SwapChainRequest& request, IDXGISwapChain1** result);
    // Must run before the game creates its swap chain: from a BepInEx preloader patcher, not from a normal plugin.
    bool InstallSwapChain(SwapChainFn fn);
    // Called with the swap chain that a SwapChainFn got from Windows, and its queue.
    using MadeFn = void (*)(IDXGISwapChain1* chain, IUnknown* queue);
    void WhenMade(MadeFn fn);

    // Called right after the game hands lists to the card, and right before a swap chain presents.
    using SubmitFn = void (*)(ID3D12CommandQueue* queue, UINT count, ID3D12CommandList* const* lists);
    using PresentFn = void (*)(IDXGISwapChain* chain);
    bool InstallSubmit(ID3D12CommandQueue* queue, SubmitFn fn);
    bool InstallPresent(IDXGISwapChain1* chain, PresentFn fn);


    // For finding hitches only: clocks the calls that can hold a frame up. Totals since the last call of ReadClock, one entry per kind.
    enum ClockKind { ClockPipelines, ClockCompute, ClockMemory, ClockPlaced, ClockExecute, ClockKinds };
    struct Clock { double ms, worst; uint32_t calls, pad; };
    bool InstallClock(ID3D12Device* device, ID3D12CommandQueue* queue);
    void ReadClock(Clock* all);

    // Buffers in large pieces of memory. Unity asks the driver for memory of its own for every small mesh, thousands a minute while the world loads, and each time takes 0.4 ms.
    // Here a few large blocks are asked for ahead, on a thread of our own, and buffers are put into them. Only plain buffers up to 4 MB; anything else goes the usual way.
    bool InstallMemory(ID3D12Device* device);
    void UseMemory(bool on);   // off: new buffers go the usual way again, those that are there stay
    struct MemoryUse { uint32_t blocks, placed, passed, live; uint64_t bytes; }; // blocks there are, buffers put into them so far, small plain buffers that found no room, buffers in them now and what they take up
    MemoryUse GetMemoryUse();

    // Keeps every table of samplers off the card's last sampler, which reads as nothing. Told: tables made since then, and how many were taken anew.
    bool GuardSamplers(ID3D12Device* device, uint32_t* made, uint32_t* swapped);

    // Keeps Unity from taking memory away from its textures while the card is over its budget: it crashes doing so. Told: how often it asked while over the budget.
    bool GuardBudget(ID3D12Device* device, uint32_t* over);

    struct Counts { uint32_t markers, swapChains, swapChainsReplaced, listsWithoutState; };
    Counts GetCounts();
    void RemoveAll();   // only safe when no other thread is recording
}
