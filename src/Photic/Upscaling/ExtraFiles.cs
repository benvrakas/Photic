using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Photic
{
    /// Files of NVIDIA and AMD that are not in Photic's download: which are missing, the official page of each, and the folder they belong in.
    /// Photic never downloads anything itself: Nexus Mods doesn't allow it, and the player should see where a file comes from.
    public static class ExtraFiles
    {
        public class Extra { public string Name, For, Page; public bool Nvidia; public string Size; }
        private const string Dlss = "https://github.com/NVIDIA/DLSS/blob/main/lib/Windows_x86_64/rel/", Fsr = "https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/blob/main/Kits/FidelityFX/signedbin/";
        public static readonly Extra[] All =
        {
            new Extra { Name = "nvngx_dlss.dll", For = "DLSS upscaling", Size = "56 MB", Nvidia = true, Page = Dlss + "nvngx_dlss.dll" },
            new Extra { Name = "nvngx_dlssd.dll", For = "DLSS ray reconstruction (optional)", Size = "46 MB", Nvidia = true, Page = Dlss + "nvngx_dlssd.dll" },
            new Extra { Name = "nvngx_dlssg.dll", For = "DLSS frame generation, RTX 40 or newer (optional)", Size = "7 MB", Nvidia = true, Page = Dlss + "nvngx_dlssg.dll" },
            new Extra { Name = "amd_fidelityfx_upscaler_dx12.dll", For = "FSR upscaling, first of two files", Size = "55 MB", Page = Fsr + "amd_fidelityfx_upscaler_dx12.dll" },
            new Extra { Name = "amd_fidelityfx_loader_dx12.dll", For = "FSR upscaling, second of two files", Size = "0.04 MB", Page = Fsr + "amd_fidelityfx_loader_dx12.dll" },
        };
        public static string Folder => Path.GetDirectoryName(typeof(ExtraFiles).Assembly.Location);
        public static bool NvidiaCard => SystemInfo.graphicsDeviceVendorID == 0x10DE;

        private static readonly Dictionary<string, bool> _here = new Dictionary<string, bool>(); private static float _at = -10;
        /// Looks again every second, so a file counts as soon as it is in the folder. One that is still being copied can't be opened yet.
        public static bool Has(string name)
        {
            if (Time.unscaledTime - _at > 1) { _at = Time.unscaledTime; _here.Clear(); }
            if (_here.TryGetValue(name, out bool here)) return here;
            try { string path = Path.Combine(Folder, name); if (File.Exists(path)) using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) here = f.Length > 10000; } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return _here[name] = here;
        }
        public static bool HasDlss => Has("nvngx_dlss.dll");
        public static bool HasFsr => Has("amd_fidelityfx_upscaler_dx12.dll") && Has("amd_fidelityfx_loader_dx12.dll");
        /// True if this card has nothing to upscale with.
        public static bool NoUpscaler => !HasFsr && !(NvidiaCard && HasDlss);
        /// What the menu says about it, or null if nothing is missing.
        public static string Note => !NoUpscaler ? null : NvidiaCard ? "Upscaling is not installed yet: NVIDIA's DLSS files and AMD's FSR files are both missing." : "Upscaling is not installed yet: AMD's FSR files are missing.";

        public static void OpenPage(Extra f) => Application.OpenURL(f.Page);
        public static void OpenFolder() { try { Process.Start("explorer.exe", "\"" + Folder + "\""); } catch (Exception e) { Plugin.Log.LogWarning("could not open the folder: " + e.Message); } }
    }
}
