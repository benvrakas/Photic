// HDR output. The game believes it draws into an ordinary 8-bit screen; what it gets are pictures of ours. At the end of each frame we put them onto the real screen buffers:
// copied as they are while Windows shows this monitor in SDR, or turned into HDR10 (10 bits, PQ curve, BT.2020 colours), together with the 3D picture that Photic hands over in full brightness.
// Windows keeps its Auto HDR away from a screen buffer that is HDR already. Sits in front of AMD's frame generation when that is on.
#pragma once
#include "frame_hooks.h"
#include "framegen.h"

// Must match HdrOutput.cs.
struct HdrJob { ID3D12Resource *picture, *noHud, *plain; float white, peak; uint32_t seed; float gamma; }; // half floats, bottom of the picture first, 1 = this many nits. plain: what the game's own screen buffer got, 8 bits, top first. gamma: 1 / the Gamma of the game's own options
struct HdrStats { uint32_t taken, on, screenHdr, switched, shown, plain, failed, lastError; float screenPeak, screenWhole, screenDark, screenWhite; uint32_t width, height, format, pad; };

namespace hdr
{
    bool Take(const wchar_t* folder, bool frames, bool wanted);     // before the game makes its swap chain
    int Ask();                                                      // what the settings window tells: 2 = this screen is in HDR, 1 = some screen could be, 0 = none. Takes some milliseconds
    void Look(uint32_t want, float paper, float peak, float dark, uint32_t pattern); // want: 0 = always SDR. dark, pattern: see hdr.hlsl. paper: nits of white in menus, films and loading screens
    void Next(const HdrJob& j);                                     // render thread: what the next marker stands for
    void AtMarker(ID3D12GraphicsCommandList* list);
    void Submitted(ID3D12CommandQueue* q, UINT n, ID3D12CommandList* const* lists);
    bool Possible();                                                // some monitor can do HDR, on or not
    bool On();                                                      // the screen buffers are HDR10 now
    ID3D12Resource* NoHud();                                        // the picture without HUD exactly as the screen gets it, for frame generation. Null in SDR
    float Dark();                                                   // how far the darkest parts are raised, in nits
    HdrStats Get();
}
