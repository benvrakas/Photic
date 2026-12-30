// The sun's shadow in the air above the water, see air.hlsl. Included by plugin.cpp. C# (AirFog.cs) says where the maps lie; nothing is done while it does not ask.
#pragma once
#include "airshadow.h"
struct AirParams { float u[4], v[4], w[4]; int32_t first[4]; float size[2], sea; uint32_t side, parts, pad; void* map; };
namespace air
{
    static std::mutex g_guard; static AirParams g_want; static bool g_asked, g_broken; static uint32_t g_turn;
    static ComPtr<ID3D12RootSignature> g_layout; static ComPtr<ID3D12PipelineState> g_pso[2]; // with rays, and without
    static bool Make(int k)
    {
        if (g_pso[k]) return true; if (g_broken) return false; g_broken = true;
        D3D12_ROOT_PARAMETER p[3] = {}; for (auto& x : p) x.ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;
        p[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS; p[0].Constants = { 0, 0, 21 }; p[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE_SRV; p[2].ParameterType = D3D12_ROOT_PARAMETER_TYPE_UAV;
        D3D12_VERSIONED_ROOT_SIGNATURE_DESC d = {}; d.Version = D3D_ROOT_SIGNATURE_VERSION_1_0; d.Desc_1_0 = { 3, p, 0, nullptr, D3D12_ROOT_SIGNATURE_FLAG_NONE };
        auto serialize = (PFN_D3D12_SERIALIZE_VERSIONED_ROOT_SIGNATURE)GetProcAddress(GetModuleHandleW(L"d3d12.dll"), "D3D12SerializeVersionedRootSignature"); ComPtr<ID3DBlob> blob, err;
        if (!serialize || FAILED(serialize(&d, &blob, &err)) || FAILED(g_dev->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(), IID_PPV_ARGS(&g_layout)))) { Log("no layout for the shadows in the air"); return false; }
        D3D12_COMPUTE_PIPELINE_STATE_DESC c = {}; c.pRootSignature = g_layout.Get(); if (k) c.CS = { nr_airShadow, sizeof nr_airShadow }; else c.CS = { g_airShadow, sizeof g_airShadow };
        if (FAILED(g_dev->CreateComputePipelineState(&c, IID_PPV_ARGS(g_pso[k].ReleaseAndGetAddressOf())))) { Log("no shader for the shadows in the air"); return false; }
        g_broken = false; return true;
    }
    // Goes last into the frame's rays, because it changes the layout.
    static void Cast(ID3D12GraphicsCommandList4* l, D3D12_GPU_VIRTUAL_ADDRESS scene, bool rays)
    {
        AirParams a; { std::lock_guard<std::mutex> hold(g_guard); if (!g_asked || !g_want.map) return; a = g_want; g_asked = false; }
        const int k = rays ? 0 : 1; if (!Make(k)) return; budget::Scope b(l, budget::AirRays); uint32_t turn = g_turn; g_turn += a.parts;
        l->SetComputeRootSignature(g_layout.Get()); l->SetPipelineState(g_pso[k].Get()); l->SetComputeRoot32BitConstants(0, 20, &a, 0); l->SetComputeRoot32BitConstants(0, 1, &turn, 20);
        l->SetComputeRootShaderResourceView(1, scene); l->SetComputeRootUnorderedAccessView(2, ((ID3D12Resource*)a.map)->GetGPUVirtualAddress());
        l->Dispatch(a.side / 32, a.side / 32, 2 * a.parts);
    }
}
API void SNM_Air(const AirParams* p)
{
    std::lock_guard<std::mutex> hold(air::g_guard); if (!p) { air::g_want.map = nullptr; air::g_asked = false; return; }
    uint32_t more = air::g_asked ? air::g_want.parts : 0; air::g_want = *p; if (more > p->parts) air::g_want.parts = more; air::g_asked = true; // a frame that cast no rays does not lose a full renewal
}
