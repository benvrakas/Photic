using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildShaders
{
    // Run by tools/build-shaders.ps1. Writes the shader bundle the mod loads.
    public static void Build()
    {
        PlayerSettings.colorSpace = ColorSpace.Linear;
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D12, GraphicsDeviceType.Direct3D11 });
        var files = Directory.GetFiles("Assets/Shaders").Where(f => !f.EndsWith(".meta") && !f.EndsWith(".hlsl")).Select(f => f.Replace('\\', '/')).ToArray();
        // Unity keeps shaders compiled for the previous graphics APIs unless each one is imported again.
        foreach (var f in files) AssetDatabase.ImportAsset(f, ImportAssetOptions.ForceUpdate | ImportAssetOptions.ForceSynchronousImport);
        foreach (var f in files) Debug.Log("[photic] " + f + " -> " + AssetDatabase.GetMainAssetTypeAtPath(f));
        Directory.CreateDirectory("Bundles");
        var m = BuildPipeline.BuildAssetBundles("Bundles", new[] { new AssetBundleBuild { assetBundleName = "photic.shaders", assetNames = files } },
            BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.ForceRebuildAssetBundle | BuildAssetBundleOptions.StrictMode, BuildTarget.StandaloneWindows64);
        Debug.Log("[photic] bundle " + (m == null ? "FAILED" : "ok"));
        EditorApplication.Exit(m == null ? 1 : 0);
    }
}
