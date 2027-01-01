using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// The other half of Photic.EarlyStart. On DirectX 12: notes that the start went well once the main menu is there. Otherwise: says why Photic is off, and F9 asks for DirectX 12 again.
    internal class StartCheck : MonoBehaviour
    {
        private static string Tries => Path.Combine(Settings.Folder, "dx12-tries.txt"); private static string Used => Path.Combine(Settings.Folder, "last-used.txt");
        private float _menuSince; private bool _asked, _done; private string _why; private GUIStyle _style; internal static bool Says { get; private set; }

        public static void Create()
        {
            var o = new GameObject("Photic start check"); DontDestroyOnLoad(o); o.hideFlags = HideFlags.HideAndDontSave; o.AddComponent<StartCheck>();
        }
        private void Start()
        {
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12)
                _why = Running.NoEarlyStart ? "The file Photic.EarlyStart.dll is missing in BepInEx\\patchers, so the game runs with its original graphics. Unpack Photic again; if the file goes away by itself, look into your antivirus program." : File.Exists(Tries) ? "DirectX 12 did not start properly the last times, so the game runs with its original graphics." : "The game runs on DirectX 11, so it has its original graphics.";
            else if (Illumination.Main == null) _why = "This graphics card or its driver is too old for Photic (DirectX 12 with Shader Model 6 is needed), so the game runs with its original graphics.";
            Says = _why != null; if (Says) Plugin.Log.LogWarning(_why);
        }
        private void Update()
        {
            bool menu = uGUI_MainMenu.main != null; if (!menu) { _menuSince = 0; return; }
            _menuSince += Time.unscaledDeltaTime;
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12) { if (!_done && _menuSince > 3) { _done = true; if (File.Exists(Tries)) File.Delete(Tries); } }
            else if (!_asked && Input.GetKeyDown(KeyCode.F9))
            {
                _asked = true; if (File.Exists(Tries)) File.Delete(Tries);
                if (File.Exists(Used)) File.WriteAllLines(Used, File.ReadAllLines(Used).Where(l => !l.Replace(" ", "").StartsWith("dx12=")).ToArray()); // on is the default
            }
        }
        private void OnGUI()
        {
            if (_why == null || uGUI_MainMenu.main == null) return;
            _style = _style ?? new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(14, Screen.height / 60), wordWrap = true };
            string more = SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D12 ? "" : Running.NoEarlyStart ? "" : _asked ? "\nThe next start of the game will use DirectX 12." : "\nPress F9 to use DirectX 12 from the next start on.";
            GUI.Label(new Rect(20, 20, Screen.width * 0.4f, Screen.height * 0.2f), "Photic: " + _why + more, _style);
        }
    }
}
