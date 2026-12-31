# Building Photic

Windows only. The parts are built one after the other, and the scripts find each other by folder.

## What you need
- Subnautica (Steam) with BepInEx 5
- .NET SDK 8 or newer
- Visual Studio 2022 with C++ and the Windows SDK 10.0.26100
- Unity 2019.4.36f1, for the shaders and for the headers of its plugin interface
- Git Bash, for frame generation
- Python with `numpy`, `scipy` and `etcpak`, only for the effect pictures

The scripts expect Visual Studio Community, the Windows SDK and Unity in their usual folders under `C:\Program Files`. If yours are elsewhere, change the paths at the top of the scripts in `tools`.

## 1. Downloads
Only for upscaling and frame generation. Put them here:

| Folder | Content |
|---|---|
| `sdk/dlss` | [NVIDIA DLSS SDK](https://github.com/NVIDIA/DLSS) |
| `sdk/fidelityfx` | [AMD FidelityFX SDK](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK) 2.x |
| `sdk/fidelityfx-source` | Filled by `build-frames.sh get` |

## 2. Build
```
tools\build-native.cmd
tools\build-start.cmd
powershell -ExecutionPolicy Bypass -File tools\build-shaders.ps1
bash tools/build-frames.sh get
tools\build-upscale.cmd
dotnet build src\Photic -c Release
dotnet build src\Photic.EarlyStart -c Release
```
- `build-shaders.ps1` opens Unity in a normal window. The result is `unity\PhoticShaders\Bundles\photic.shaders`.
- If the game or BepInEx is in another folder, add `-p:GameDir="..."` and `-p:BepInExCore="..."` to the two `dotnet` lines.
- The pictures for the new splashes and smoke (`photic.pictures`) are made by `tools/effect-pictures`: `water.py` and `smoke.py` make the series, and `pack.py` puts them into one file.

## 3. Install
Back up your saves first.

| To | Files |
|---|---|
| `BepInEx\plugins` | `Photic.dll`, `src\Photic\photic.glow.txt`, `photic.shaders`, `photic.pictures`, `PhoticNative.dll`, `PhoticStart.dll`, `PhoticUpscale.dll`, `PhoticFrames.dll` |
| `BepInEx\plugins`, for FSR 4 (optional) | `amd_fidelityfx_loader_dx12.dll` and `amd_fidelityfx_upscaler_dx12.dll` from the FidelityFX SDK |
| `BepInEx\plugins`, for DLSS (optional) | `nvngx_dlss.dll`, `nvngx_dlssd.dll` and `nvngx_dlssg.dll` from the DLSS SDK |
| `BepInEx\patchers` | `Photic.EarlyStart.dll` |

Start the game through Steam. F9 opens the menu. If starting on DirectX 12 fails twice, the game goes back to DirectX 11 by itself.
