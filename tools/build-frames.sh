#!/bin/bash
# Builds native/PhoticFrames/bin/PhoticFrames.dll: AMD's open-source FSR 3 upscaling and frame generation (FidelityFX SDK 1.1.4, MIT licence), changed to make up to three frames between two real ones.
# AMD's sources are in sdk/fidelityfx-source, our changes in native/PhoticFrames/multi-frame.patch ("get" fetches the one and puts the other on top). "shaders" also builds the shaders again.
set -e; cd "$(dirname "$0")/.."; root="$(cygpath -m "$PWD")"; src="$root/sdk/fidelityfx-source"; out="$root/native/PhoticFrames/bin"; mkdir -p "$out/shaders"
if [ "$1" = get ]; then
  mkdir -p "$src"; git -C "$src" clone -q --depth 1 --branch v1.1.4 --filter=blob:none --sparse https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK.git .
  printf '%s\n' /LICENSE.txt /sdk/include/ /sdk/src/ /ffx-api/ /sdk/tools/binary_store/ | MSYS_NO_PATHCONV=1 git -C "$src" sparse-checkout set --no-cone --stdin; git -C "$src" apply "$root/native/PhoticFrames/multi-frame.patch"
fi
gpu="$src/sdk/include/FidelityFX/gpu"
one(){ # effect, shader file, "", _wave64, _16bit or _wave64_16bit
  local name; name=$(basename "$2" .hlsl); local a=(-reflection -deps=gcc -DFFX_GPU=1 -E CS -Wno-for-redefinition -Wno-ambig-lit-shift -DFFX_HLSL=1)
  if [ "$1" = opticalflow ]; then a+=("-DFFX_OPTICALFLOW_OPTION_HDR_COLOR_INPUT={0,1}")
  # {1,1}: Photic always gives HDR colours, small motion pictures without jitter and turned-round depth. The other kinds would only add 2 MB of shaders nobody uses.
  elif [ "$1" = fsr3upscaler ]; then a+=(-DFFX_FSR3UPSCALER_OPTION_UPSAMPLE_SAMPLERS_USE_DATA_HALF=0 -DFFX_FSR3UPSCALER_OPTION_ACCUMULATE_SAMPLERS_USE_DATA_HALF=0 -DFFX_FSR3UPSCALER_OPTION_REPROJECT_SAMPLERS_USE_DATA_HALF=1 -DFFX_FSR3UPSCALER_OPTION_POSTPROCESSLOCKSTATUS_SAMPLERS_USE_DATA_HALF=0 -DFFX_FSR3UPSCALER_OPTION_UPSAMPLE_USE_LANCZOS_TYPE=2
    "-DFFX_FSR3UPSCALER_OPTION_REPROJECT_USE_LANCZOS_TYPE={0,1}" "-DFFX_FSR3UPSCALER_OPTION_HDR_COLOR_INPUT={1,1}" "-DFFX_FSR3UPSCALER_OPTION_LOW_RESOLUTION_MOTION_VECTORS={1,1}" "-DFFX_FSR3UPSCALER_OPTION_JITTERED_MOTION_VECTORS={0,0}" "-DFFX_FSR3UPSCALER_OPTION_INVERTED_DEPTH={1,1}" "-DFFX_FSR3UPSCALER_OPTION_APPLY_SHARPENING={0,1}")
  else a+=(-DFFX_FRAMEINTERPOLATION_OPTION_UPSAMPLE_SAMPLERS_USE_DATA_HALF=0 -DFFX_FRAMEINTERPOLATION_OPTION_ACCUMULATE_SAMPLERS_USE_DATA_HALF=0 -DFFX_FRAMEINTERPOLATION_OPTION_REPROJECT_SAMPLERS_USE_DATA_HALF=1 -DFFX_FRAMEINTERPOLATION_OPTION_POSTPROCESSLOCKSTATUS_SAMPLERS_USE_DATA_HALF=0 -DFFX_FRAMEINTERPOLATION_OPTION_UPSAMPLE_USE_LANCZOS_TYPE=2
    "-DFFX_FRAMEINTERPOLATION_OPTION_LOW_RES_MOTION_VECTORS={0,1}" "-DFFX_FRAMEINTERPOLATION_OPTION_JITTER_MOTION_VECTORS={0,1}" "-DFFX_FRAMEINTERPOLATION_OPTION_INVERTED_DEPTH={0,1}"); fi
  case "$3" in *16bit) a+=(-DFFX_HALF=1 -enable-16bit-types);; *) a+=(-DFFX_HALF=0);; esac
  case "$3" in *wave64*) a+=("-DFFX_PREFER_WAVE64=[WaveSize(64)]" -DFFX_HLSL_SM=66 -T cs_6_6);; *) a+=(-DFFX_HLSL_SM=62 -T cs_6_2);; esac
  local log; log=$("$src/sdk/tools/binary_store/FidelityFX_SC.exe" "${a[@]}" -name="$name$3" -I "$gpu" -I "$gpu/$1" -output="$out/shaders" -num-threads=2 "$2" 2>&1) || true
  [ -s "$out/shaders/$name${3}_permutations.h" ] && ! echo "$log" | grep -qi "error" || { echo "FAILED $name$3"; echo "$log" | head -12; return 1; }
}
export -f one; export src out gpu
if [ "$1" = shaders ] || [ "$1" = get ] || [ ! -s "$out/shaders/ffx_frameinterpolation_pass_permutations.h" ] || [ ! -s "$out/shaders/ffx_fsr3upscaler_accumulate_pass_permutations.h" ]; then
  rm -f "$out/shaders/"*
  { for e in frameinterpolation opticalflow fsr3upscaler; do for f in "$src/sdk/src/backends/dx12/shaders/$e/"*.hlsl; do for v in "" _wave64 _16bit _wave64_16bit; do printf '%s\0%s\0%s\0' "$e" "$f" "$v"; done; done; done; } | xargs -0 -n3 -P 6 bash -c 'one "$@"' _ || exit 1
  echo "shaders ok: $(ls "$out/shaders/"*_permutations.h | wc -l)"
fi
git -C "$src" add --sparse -N sdk/include/antilag2 2>/dev/null || true # a file of AMD.s own repository that the selection above leaves out
git -C "$src" diff > "$root/native/PhoticFrames/multi-frame.patch"
cmd //c 'tools\build-frames.cmd'
