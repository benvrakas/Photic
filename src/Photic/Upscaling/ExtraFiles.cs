using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Photic
{
    /// Files that are not in Photic's download: those of NVIDIA and AMD, and our own pictures of the 2D effects, which are large. The player ticks what they want, and Photic leads them through the pages, one file after the other.
    /// Photic never downloads anything itself: Nexus Mods doesn't allow it, and the player should see where a file comes from.
    public static class ExtraFiles
    {
        public class Extra { public string Name, Page, Sub; public float Megabytes; public bool Nvidia, Ours; public string Path => Sub == null ? Name : Sub + "/" + Name; }
        private const string NvidiaPage = "https://github.com/NVIDIA/DLSS/blob/main/lib/Windows_x86_64/rel/", AmdPage = "https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK/blob/main/Kits/FidelityFX/signedbin/";
        private static Extra Nv(string name, float size) => new Extra { Name = name, Megabytes = size, Nvidia = true, Page = NvidiaPage + name };
        private static Extra Amd(string name, float size) => new Extra { Name = name, Megabytes = size, Page = AmdPage + name };
        private static readonly Extra Dlss = Nv("nvngx_dlss.dll", 56), Rebuild = Nv("nvngx_dlssd.dll", 46), Frames = Nv("nvngx_dlssg.dll", 7), Fsr = Amd("amd_fidelityfx_upscaler_dx12.dll", 55), Loader = Amd("amd_fidelityfx_loader_dx12.dll", 0.04f), Drawn = new Extra { Name = Flat.FileName, Megabytes = 18, Ours = true, Page = "https://www.nexusmods.com/subnautica/mods/4724?tab=files" };

        // The older network for ray reconstruction. NVIDIA's part finds files by name and both have the same one, so this lies in a folder of its own.
        private static readonly Extra Light = new Extra { Name = "nvngx_dlssd.dll", Sub = "DLSS 310.2", Megabytes = 70, Nvidia = true, Page = "https://github.com/NVIDIA/DLSS/blob/v310.2.1/lib/Windows_x86_64/rel/nvngx_dlssd.dll" };
        /// What can be ticked. DLSS frame generation needs the file of DLSS upscaling too.
        public class Choice { public string Name, For; public Extra[] Files; public Func<bool> Fits; public bool Here => Files.All(f => Has(f.Path)); public Func<string> Wrong = () => null; }
        public static readonly Choice[] All =
        {
            new Choice { Name = "2D effects: splashes, smoke, fire, blood", For = "Every card. Drawn anew in place of the game's small pictures", Files = new[] { Drawn }, Fits = () => true, Wrong = () => EffectsWrong },
            new Choice { Name = "DLSS upscaling", For = "GeForce RTX cards. Looks best", Files = new[] { Dlss }, Fits = () => RtxCard },
            new Choice { Name = "DLSS ray reconstruction, network Detailed", For = "GeForce RTX cards. Finer traced light, but heavy on RTX 20 and 30", Files = new[] { Dlss, Rebuild }, Fits = () => Rtx >= 40 },
            new Choice { Name = "DLSS ray reconstruction, network Light", For = "GeForce RTX cards. An older network that takes half the time", Files = new[] { Dlss, Light }, Fits = () => Slow, Wrong = () => LightWrong },
            new Choice { Name = "DLSS frame generation, 2x", For = "GeForce RTX 40 and 50. Not tested yet", Files = new[] { Dlss, Frames }, Fits = () => Rtx >= 40 },
            new Choice { Name = "DLSS multi frame generation", For = "GeForce RTX 50. 3x and 4x, not tested yet", Files = new[] { Dlss, Frames }, Fits = () => Rtx >= 50 },
            new Choice { Name = "FSR 4 upscaling", For = "Radeon RX 6000 and newer. Not tested yet", Files = new[] { Fsr, Loader }, Fits = () => Radeon >= 6 },
        };
        public static string Folder => Path.GetDirectoryName(typeof(ExtraFiles).Assembly.Location);
        /// The graphics card's name. The test plays other cards.
        public static string Card = SystemInfo.graphicsDeviceName;
        public static bool NvidiaCard => SystemInfo.graphicsDeviceVendorID == 0x10DE;
        public static bool RtxCard => Card.IndexOf("RTX", StringComparison.OrdinalIgnoreCase) >= 0;
        private static int Series(string pattern) { var m = Regex.Match(Card, pattern, RegexOptions.IgnoreCase); return m.Success ? int.Parse(m.Groups[1].Value) : 0; }
        private static int Rtx => Series(@"GeForce RTX\s*(\d\d)\d\d\b"); // 20 to 50
        /// A card with 3x and 4x frame generation, by its name.
        internal static bool Multi => Rtx >= 50;
        private static int Radeon => Series(@"RX\s*(\d)\d{3}\b");        // 5 = RX 5000

        private static readonly Dictionary<string, bool> _here = new Dictionary<string, bool>(); private static float _at = -10;
        /// Looks again every second, so a file counts as soon as it is in the folder. One that is still being copied can't be opened yet, and a saved web page is no program.
        public static bool Has(string name)
        {
            if (Time.unscaledTime - _at > 1) { _at = Time.unscaledTime; _here.Clear(); }
            if (_here.TryGetValue(name, out bool here)) return here;
            if (name == Flat.FileName) return _here[name] = Effects == Pictures.Ready; try { string path = Path.Combine(Folder, name); if (File.Exists(path)) using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) here = f.Length > 10000 && f.ReadByte() == 'M' && f.ReadByte() == 'Z'; } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return _here[name] = here;
        }
        public enum Pictures { Missing, Old, New, Ready }
        private static Pictures _effects; private static float _effectsAt = -10;
        /// The pictures of the 2D effects, and whether they are made for this version of Photic. Looked at again every second.
        public static Pictures Effects
        {
            get
            {
                if (Time.unscaledTime - _effectsAt < 1) return _effects; _effectsAt = Time.unscaledTime; _effects = Pictures.Missing;
                try
                {
                    string path = Path.Combine(Folder, Flat.FileName); if (!File.Exists(path)) return _effects; var head = new byte[10]; using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) if (f.Length < 10000 || f.Read(head, 0, 10) < 10) return _effects;
                    int version = System.Text.Encoding.ASCII.GetString(head, 0, 6) == Flat.Mark ? BitConverter.ToInt32(head, 6) : 1; _effects = version < Flat.FileVersion ? Pictures.Old : version > Flat.FileVersion ? Pictures.New : Pictures.Ready;
                }
                catch (IOException) { } catch (UnauthorizedAccessException) { } // still being copied
                return _effects;
            }
        }
        /// What is wrong with a file that is there, or null.
        public static string EffectsWrong => Effects == Pictures.Old ? "Please update the 2D effects file: this one is too old" : Effects == Pictures.New ? "Please update Photic: this file is made for a newer one" : null;
        /// What the switch in the menu says, or null.
        public static string EffectsNote => Effects == Pictures.Ready ? null : (EffectsWrong ?? "The picture file is missing (\"Photic 2D Effects\", 18 MB)") + ". See the page Extra Files. Until then most effects keep the game's own pictures.";
        public static bool HasDlss => Has(Dlss.Name);
        // ---- Ray reconstruction: two networks, see Dlss.Light ----
        /// Cards on which NVIDIA's newer kind of network is slow.
        public static bool Slow => Rtx == 20 || Rtx == 30;
        public static bool HasDetailed => Has(Rebuild.Name);
        public static bool HasLight => Has(Light.Path) && LightWrong == null;
        private static string _lightWrong; private static bool _lightRead;
        /// NVIDIA took the older network out of later files, which still accept the wish for it and use the newer one instead.
        public static string LightWrong
        {
            get
            {
                if (!Has(Light.Path)) { _lightRead = false; return null; } if (_lightRead) return _lightWrong; _lightRead = true;
                try { var v = FileVersionInfo.GetVersionInfo(Path.Combine(Folder, Light.Path)); _lightWrong = v.FileMajorPart > 310 || v.FileMajorPart == 310 && v.FileMinorPart > 2 ? $"This file is version {v.FileMajorPart}.{v.FileMinorPart}, which no longer has the network. It has to be 310.2.1" : null; } catch (Exception e) { _lightWrong = e.Message; }
                return _lightWrong;
            }
        }
        /// What the player's choice comes to with the files that are there.
        public static bool WantsLight => HasLight && (!HasDetailed || Settings.RebuildNetwork.Int == 2 || Settings.RebuildNetwork.Int == 0 && Slow);
        /// AMD's own files. Without them the built-in FSR 3 is used.
        public static bool HasSignedFsr => Has(Fsr.Name) && Has(Loader.Name);
        /// What the menu says to a player whose card could do better than the built-in FSR, or null.
        public static string Note => RtxCard && !HasDlss && Settings.UpscalingMethod.Int == 0 ? "Upscaling works with the built-in FSR. NVIDIA's DLSS looks better on your card, but needs a file from NVIDIA." : null;

        // ---- Ticks: at first what suits the card. Ray reconstruction and what is there already are left to the player. ----
        private static readonly Dictionary<Choice, bool> _ticks = new Dictionary<Choice, bool>();
        public static bool Ticked(Choice c) => _ticks.TryGetValue(c, out bool on) ? on : c.Fits() && !c.Here && !c.Files.Contains(Rebuild) && !c.Files.Contains(Light);
        public static void Tick(Choice c, bool on) => _ticks[c] = on;
        public static void Untick() => _ticks.Clear();
        /// The files of all ticked choices that are not there yet.
        public static List<Extra> Wanted => All.Where(Ticked).SelectMany(c => c.Files).Distinct().Where(f => !Has(f.Path)).ToList();

        // ---- The way through the pages ----
        private static List<Extra> _way = new List<Extra>(); private static int _step;
        /// The file whose page is open, or null. Step and Steps: "file 1 of 2".
        public static Extra Now => _step < _way.Count ? _way[_step] : null;
        public static int Step => _step + 1; public static int Steps => _way.Count;
        /// All files of the last way have arrived, or were skipped.
        public static bool Done => _way.Count > 0 && Now == null;
        public static bool Skipped { get; private set; }
        public static bool OnlyOurs => _way.All(f => f.Ours);
        public static void Lead() { _way = Wanted; _step = 0; Skipped = false; if (Now != null) OpenPage(); }
        public static void Skip() { Skipped = true; _step++; Next(); }
        public static void Stop() { _way.Clear(); _step = 0; }
        /// Every frame: as soon as a file has arrived, the page of the next one opens.
        internal static void Follow() { if (Now != null && Has(Now.Path)) Next(); }
        private static void Next()
        {
            while (Now != null && Has(Now.Path)) _step++;
            if (Now != null) OpenPage(); else if (Settings.Upscaling.On || Settings.FrameGeneration.On) Upscaler.Follow(); // what has arrived is used at once, if it can start now
        }

        /// The test puts its own in place of the browser.
        public static Action<string> Browser = Application.OpenURL;
        public static void OpenPage() => Browser(Now.Page);
        /// Where the file belongs whose page is open.
        public static string Target => Now?.Sub == null ? Folder : Path.Combine(Folder, Now.Sub);
        public static void OpenFolder() { try { Directory.CreateDirectory(Target); Process.Start("explorer.exe", "\"" + Target + "\""); } catch (Exception e) { Plugin.Log.LogWarning("could not open the folder: " + e.Message); } }
    }
}
