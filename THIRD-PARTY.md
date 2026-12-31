# Third-party parts

None of these are in this repository. You download them yourself, under their own terms.

| Part | Used for | Where |
|---|---|---|
| Subnautica's own assemblies | Building against the game | Your own copy of the game |
| BepInEx 5 and Harmony | Loading the mod and hooking into the game | [BepInEx](https://github.com/BepInEx/BepInEx) |
| NVIDIA DLSS SDK | Upscaling, ray reconstruction, DLSS frame generation | [NVIDIA/DLSS](https://github.com/NVIDIA/DLSS), NVIDIA's license |
| AMD FidelityFX SDK 2.x | FSR 4 upscaling, optional | [FidelityFX SDK](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK), AMD's license |
| AMD FidelityFX SDK 1.1.4 | FSR 3 upscaling and frame generation, built from source | Same place, MIT license |

`native/PhoticFrames/multi-frame.patch` is a change to AMD's FidelityFX SDK 1.1.4. The lines of AMD's code in it are Copyright (C) Advanced Micro Devices, Inc., under the MIT license.
