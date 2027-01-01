// NVIDIA's own frame generation, used in place of AMD's inside the same swap chain, on cards that have it (RTX 40 and newer).
#pragma once
#include "framegen.h"

namespace dlssg
{
    bool Started(); // NVIDIA has been asked for it, whatever the answer was
    /// Asked after NGX has started: made pictures for every real one, 1 to 3. 0 = this card or driver can't, or the file is missing.
    uint32_t Start();
    /// Writes the picture between the last shown one and "now" to "made". 0 = fine. "now" has to be readable for compute shaders, "made" writable.
    uint32_t Make(ID3D12GraphicsCommandList* list, ID3D12Resource* now, ID3D12Resource* made, const FrameJob& j, uint32_t index, uint32_t count, bool reset);
}
