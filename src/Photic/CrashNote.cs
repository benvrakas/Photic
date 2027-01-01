using UnityEngine;

namespace Photic
{
    /// After a start or a load that ended in a crash: a short note in the main menu, which says where the logs are and makes a report. It goes with "Close", or once a world is loaded.
    public class CrashNote : MonoBehaviour
    {
        public static CrashNote Main { get; private set; } public bool Shown { get; private set; }
        public Rect Place { get; private set; } // for the test
        private GUIStyle _text, _button; private Texture2D _back; private string _said;

        internal static void Create()
        {
            string how = Running.EndedWhile; if (how == null || !how.StartsWith("starting") && !how.StartsWith("loading")) return; // while playing one knows it anyway, and the log says it too
            var o = new GameObject("Photic crash note") { hideFlags = HideFlags.HideAndDontSave }; DontDestroyOnLoad(o); o.AddComponent<SceneCleanerPreserve>(); Main = o.AddComponent<CrashNote>();
            Main._said = $"<b>The game crashed or was closed by force the last time, while {how}.</b>\nIf you want to report it, press Create Report. It puts the logs into one zip file and opens its folder. Nothing is sent by itself.\n<size=13>The logs: {Report.Short(Report.ModLog)} (only of this start)\n{Report.Short(Report.Folder)}: Player.log (this start), Player-prev.log (the one before)\n{Report.Short(Report.Crashes)}</size>";
        }
        private void Update() { if (Player.main != null) Destroy(gameObject); }
        private void OnGUI()
        {
            Shown = uGUI_MainMenu.main != null && !(SettingsMenu.Main != null && SettingsMenu.Main.Open); if (!Shown) return;
            if (_back == null)
            {
                _back = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave }; _back.SetPixel(0, 0, new Color(0.03f, 0.07f, 0.1f, 0.93f)); _back.Apply();
                _text = new GUIStyle(GUI.skin.label) { fontSize = 16, wordWrap = true, richText = true }; _text.normal.textColor = new Color(0.9f, 0.95f, 0.97f); _button = new GUIStyle(GUI.skin.button) { fontSize = 15 };
            }
            float scale = Mathf.Max(0.75f, Screen.height / 1080f); GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1)); const float wide = 720; string text = _said + (Report.Busy ? "\nThe report is being made..." : Report.Made != null ? $"\n<color=#80ff99>The report is ready: {Report.Short(Report.Made)}</color>" : Report.Failed != null ? "\n<color=#ffcc73>The report could not be made: " + Report.Failed + "</color>" : "");
            float high = _text.CalcHeight(new GUIContent(text), wide - 32); var r = new Rect(20, StartCheck.Says ? 130 : 20, wide, high + 64); Place = new Rect(r.position * scale, r.size * scale); GUI.DrawTexture(r, _back); GUI.Label(new Rect(r.x + 16, r.y + 10, wide - 32, high), text, _text);
            if (GUI.Button(new Rect(r.x + 16, r.yMax - 42, 160, 30), "Create Report", _button)) Report.Create();
            if (GUI.Button(new Rect(r.x + 186, r.yMax - 42, 100, 30), "Close", _button)) Destroy(gameObject);
        }
    }
}
