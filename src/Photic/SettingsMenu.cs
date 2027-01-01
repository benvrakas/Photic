using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Photic
{
    /// The settings window. While it is open the game gives it the mouse, the same way it does for its own menus.
    public unsafe class SettingsMenu : uGUI_InputGroup
    {
        public static SettingsMenu Main { get; private set; }
        public static void Create()
        {
            if (Main != null) return;
            var go = new GameObject("Photic settings", typeof(RectTransform)) { hideFlags = HideFlags.HideAndDontSave };
            DontDestroyOnLoad(go); go.AddComponent<SceneCleanerPreserve>();
            Main = go.AddComponent<SettingsMenu>(); Main.Recall();
        }

        public bool Open { get; private set; }
        public string Tab = "Start"; // the page
        public Vector2 Scroll;
        private uGUI_InputGroup _before;
        private bool _pause = true, _asked, _paused;
        private float _speed = 1;
        private string _help = "", _name = "", _said = "", _toDelete = ""; private float _saidAt;
        private Rect _window; private float _scale = -1; private float _fps = 60; private readonly float[] _ms = new float[7]; private static readonly string[] MsNames = { "Light", "Water", "Sea", "Sky", "Glass", "Upscaling", "Air" }; // what each part costs the graphics card
        private float _nextThings;
        // Glowing materials seen lately. The list on the page is made when the page opens, so no row moves under the mouse.
        private class Source { public string Material, Name; public Setting Kind; public float Seen; }
        private readonly Dictionary<string, Source> _sources = new Dictionary<string, Source>(); private List<Source> _listed;
        private string _hint = "Press F9 for graphics settings"; private float _hintUntil;

        public void SetOpen(bool open)
        {
            if (open == Open) return;
            Open = open;
            if (open)
            {
                _before = Select(true); _looks = null; _at = null; _last = null; _mouse = Input.mousePosition;
                if (!_asked) { _asked = true; _pause = !System.AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "NitroxClient"); } // in co-op the others play on
                if (_pause) Freeze(true);
            }
            else
            {
                Answer(false); Freeze(false); GUIUtility.keyboardControl = 0; _typing = ""; _toDelete = "";
                Deselect(_before != null && _before == uGUI_MainMenu.main && _before.isActiveAndEnabled ? _before : null); _before = null; // the main menu gets the mouse back, or its next click would only wake it up
                Settings.Tick(true); Remember();
            }
        }
        private void Freeze(bool on)
        {
            if (on == _paused) return;
            if (on) { if (Player.main == null || Time.timeScale == 0) return; _speed = Time.timeScale; Time.timeScale = 0; }
            else if (Time.timeScale == 0) Time.timeScale = _speed;
            _paused = on;
        }
        public override void OnDeselect() { base.OnDeselect(); if (Open) SetOpen(false); } // another of the game's menus took over
        // Under the mouse lies this window. If it said "nothing", the game would take a click as leaving the menu (FPSInputModule.ProcessMousePress).
        public override bool Raycast(PointerEventData eventData, List<RaycastResult> results) { results.Add(new RaycastResult { gameObject = gameObject }); return true; }
        public override void OnReselect(bool lockMovement) => base.OnReselect(true); // a click selects the window again, without the lock

        protected override void Update()
        {
            bool number = _typing != "" || Time.frameCount <= _quiet;
            if (Plugin.MenuKey != null && !number && Plugin.MenuKey.Value.IsDown()) SetOpen(!Open);
            else if (Open && !number && Input.GetKeyDown(KeyCode.Escape)) Back();
            if (Open) Watch(); WatchHdr(); if (Typing) GameIgnores() = Time.frameCount + 1;
            if (Open) Keys();
            Settings.Tick(); MenuButton.Tick(); ExtraFiles.Follow();
            if (Open && GUIUtility.hotControl != 0 && _used != null) _usedAt = Time.unscaledTime; if (!Open || Tab != "HDR" || Time.unscaledTime > _usedAt + 3) _used = null; HdrOutput.Pattern = !HdrOutput.On ? 0 : _used == Settings.HdrPeak ? 1 : _used == Settings.HdrDark ? 2 : 0;
            if (!Open) ViewDistance.Follow();
            if (_hintUntil == 0 && Player.main != null && !WaitScreen.IsWaiting) _hintUntil = Time.unscaledTime + 12;
            if (Time.unscaledTime >= _nextThings) { _nextThings = Time.unscaledTime + 1; Look(); }
            if (!Open) { _listed = null; return; }
            _fps = Mathf.Lerp(_fps, 1 / Mathf.Max(Time.unscaledDeltaTime, 1e-4f), 0.05f);
            var s = NativeRays.GetStats(); float Of(NativeRays.Part p) => NativeRays.Ms(s, p);
            void Blend(int i, float ms) => _ms[i] = _ms[i] == 0 ? ms : Mathf.Lerp(_ms[i], ms, 0.05f);
            Blend(0, Of(NativeRays.Part.Rays) + Of(NativeRays.Part.Smoothing) + Of(NativeRays.Part.LightDrawing) + (float)s.BuildMs); Blend(1, (float)s.VolumeMs); Blend(2, Of(NativeRays.Part.SeaRays) + Of(NativeRays.Part.Waves) + Of(NativeRays.Part.Wet) + Of(NativeRays.Part.Rain));
            Blend(3, Of(NativeRays.Part.Sky)); Blend(4, Of(NativeRays.Part.GlassRays) + Of(NativeRays.Part.GlassDrawing) + Of(NativeRays.Part.WetGlass)); Blend(5, Upscaler.Ms); Blend(6, Of(NativeRays.Part.Air));
        }
        private void Look()
        {
            if (Illumination.Main == null || Illumination.Main.Scene == null) return;
            var s = NativeRays.GetStats();
            for (int i = 0; i < 12; i++)
            {
                if (s.StrongLight[i] <= 0) continue;
                int at = (int)s.StrongMaterial[i]; string n = Illumination.Main.Scene.MaterialAt(at); if (n == "?") continue;
                if (!_sources.TryGetValue(n, out var o)) _sources[n] = o = new Source { Material = n, Name = Readable(n), Kind = Illumination.Main.Scene.KindAt(at) };
                o.Seen = Time.unscaledTime;
            }
        }
        private void LateUpdate() { if (Open) { Cursor.lockState = CursorLockMode.None; Cursor.visible = true; } }
        private void OnApplicationQuit() { Settings.Tick(true); }

        // ---- Drawing ----
        private GUIStyle _box, _title, _groupStyle, _label, _small, _button, _tab, _tabOn, _field, _track, _thumb, _bar, _smallButton, _page, _pageOn, _off, _findStyle, _faint, _right, _under, _link, _later, _laterNow;
        private static Texture2D Plain(float r, float g, float b, float a) { var t = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave }; t.SetPixel(0, 0, new Color(r, g, b, a)); t.Apply(); return t; }
        private Texture2D _back, _backThin, _fill, _mark, _chosen, _over;
        private void MakeStyles()
        {
            _back = Plain(0.03f, 0.07f, 0.1f, 0.93f); _backThin = Plain(0.03f, 0.07f, 0.1f, 0.35f); _fill = Plain(0.2f, 0.62f, 0.75f, 1); _mark = Plain(1, 1, 1, 0.35f); _chosen = Plain(0.2f, 0.62f, 0.75f, 0.28f); _over = Plain(1, 1, 1, 0.05f);
            var white = new Color(0.9f, 0.95f, 0.97f); var button = Plain(0.1f, 0.2f, 0.27f, 1); var hover = Plain(0.15f, 0.33f, 0.42f, 1); var on = Plain(0.13f, 0.46f, 0.58f, 1); var field = Plain(0.06f, 0.12f, 0.16f, 1);
            _box = new GUIStyle(); _box.padding = new RectOffset(16, 16, 12, 12);
            _label = new GUIStyle(GUI.skin.label) { fontSize = 16, margin = new RectOffset(0, 0, 0, 0), alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip }; _label.normal.textColor = white;
            _small = new GUIStyle(_label) { fontSize = 14, wordWrap = true, alignment = TextAnchor.UpperLeft }; _small.normal.textColor = new Color(0.65f, 0.75f, 0.8f);
            _title = new GUIStyle(_label) { fontSize = 20, fontStyle = FontStyle.Bold };
            _groupStyle = new GUIStyle(_label) { fontSize = 16, fontStyle = FontStyle.Bold }; _groupStyle.normal.textColor = new Color(0.4f, 0.8f, 0.92f);
            _button = new GUIStyle(GUI.skin.button) { fontSize = 14, border = new RectOffset(0, 0, 0, 0), margin = new RectOffset(0, 0, 0, 0), padding = new RectOffset(2, 2, 2, 2) };
            void Paint(GUIStyle s, Texture2D n, Texture2D h) { s.normal.background = n; s.hover.background = h; s.active.background = on; s.focused.background = h; s.normal.textColor = s.hover.textColor = s.active.textColor = s.focused.textColor = white; }
            Paint(_button, button, hover); _tab = new GUIStyle(_button); _tabOn = new GUIStyle(_tab); Paint(_tabOn, on, on);
            _smallButton = new GUIStyle(_button) { fontSize = 13 };
            _field = new GUIStyle(GUI.skin.textField) { fontSize = 14, alignment = TextAnchor.MiddleCenter, border = new RectOffset(0, 0, 0, 0), margin = new RectOffset(0, 0, 0, 0), padding = new RectOffset(2, 2, 2, 2) }; Paint(_field, field, hover);
            _page = new GUIStyle(_tab) { fontSize = 16, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(12, 6, 2, 2) }; _pageOn = new GUIStyle(_page); Paint(_pageOn, on, on);
            _off = new GUIStyle(_label) { fontSize = 14, alignment = TextAnchor.MiddleCenter }; _off.normal.textColor = new Color(0.5f, 0.6f, 0.65f);
            _findStyle = new GUIStyle(_field) { fontSize = 15, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(10, 10, 2, 2) }; Paint(_findStyle, button, hover); _faint = new GUIStyle(_label); _faint.normal.textColor = new Color(0.55f, 0.65f, 0.7f);
            _right = new GUIStyle(_label) { alignment = TextAnchor.MiddleRight }; _laterNow = new GUIStyle(_right) { fontSize = 13 }; _laterNow.normal.textColor = Color.white; _later = new GUIStyle(_laterNow); _later.normal.textColor = new Color(0.65f, 0.75f, 0.8f); _under = new GUIStyle(_label) { fontSize = 12, alignment = TextAnchor.UpperCenter }; _link = new GUIStyle(_groupStyle); _link.hover.textColor = Color.white;
            _track = new GUIStyle(); _thumb = new GUIStyle(); _bar = GUI.skin.verticalScrollbar;
        }

        // For the test that clicks with the real mouse: where a page, a button or the handle of a slider was last drawn, in the window's own units.
        private readonly Dictionary<string, Vector2> _places = new Dictionary<string, Vector2>(), _inList = new Dictionary<string, Vector2>(); private Vector2 _list;
        public Vector2 PlaceOf(string name) => _inList.TryGetValue(name, out var at) ? _list + at : _places.TryGetValue(name, out at) ? at : Vector2.zero;
        public List<string> Rows => _listed == null ? new List<string>() : _listed.Select(o => "thing " + o.Material).ToList(); // in the order shown, for the test
        /// How high the page is and how much of it shows at once; and texts too wide for their place. For the test.
        public Vector2 Heights => new Vector2(_high, _shown); private float _high, _shown; public readonly HashSet<string> Tight = new HashSet<string>(); public bool Checking;
        private const float HelpHigh = 72; /// Whether a help text is higher than its place. For the test.
        public bool HelpCut(Setting s) => _small.CalcHeight(new GUIContent(Help(s)), Width - 32) > HelpHigh + 0.5f;
        private void Fits(string text, GUIStyle style, float width) { if (Checking && Event.current.type == EventType.Repaint && style.CalcSize(new GUIContent(text)).x > width + 0.5f) Tight.Add(text); }

        private const float RowHeight = 31, Width = 880, Side = 140, Wide = Width - Side - 32 - 18; // the window, the list of pages, and what is left for a page
        /// Screen pixels for each unit of the window. The player's own size never makes it wider than the screen.
        public float Scale { get { float usual = Mathf.Max(0.75f, Screen.height / 1080f); return Zoom == 1 ? usual : Mathf.Max(usual, Mathf.Min(usual * Zoom, Screen.width / (Width + 48))); } }
        public float Zoom = 1; private static readonly float[] Sizes = { 1, 1.25f, 1.5f };
        private void OnGUI()
        {
            if (_back == null) MakeStyles();
            float scale = Scale; GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1));
            float wide = Screen.width / scale, high = Screen.height / scale;
            if (!Open)
            {
                if (Time.unscaledTime < _hintUntil && Event.current.type == EventType.Repaint)
                { GUI.DrawTexture(new Rect(20, 20, 330, 34), _back); GUI.Label(new Rect(34, 20, 316, 34), _hint, _label); }
                return;
            }
            GUI.depth = -1000;
            // A text field keeps the keyboard until it is taken away, and that works only in here. A click elsewhere takes it; so do Esc and a change of page.
            TypingKeys(); if (_unfocus || Event.current.type == EventType.MouseDown && _typing == "" && !_findBox.Contains(Event.current.mousePosition)) { GUIUtility.keyboardControl = 0; _unfocus = false; }
            if (HdrOutput.Pattern != 0 && Event.current.type == EventType.Repaint) { var r = new Rect(wide * 0.3f - 190, high * 0.65f, 380, 34); GUI.DrawTexture(r, _back); GUI.Label(new Rect(r.x + 14, r.y, r.width - 20, 34), HdrOutput.Pattern == 1 ? "Pull up until the inner square just disappears" : "Pull up until the inner square can just be seen", _label); }
            if (_scale != scale) { _scale = scale; _window = new Rect(wide - Width - 24, 24, Width, high - 48); }
            GUI.DrawTexture(_window, GUIUtility.hotControl != 0 && _used != null && Time.unscaledTime < _usedAt + 0.2f ? _backThin : _back); // see the picture while pulling a slider
            bool ask = Asking; GUI.enabled = !ask; GUILayout.BeginArea(_window, _box); // the question keeps everything else out of reach
            if (Event.current.type == EventType.Repaint) { _help = ""; _stops.Clear(); _numbers.Clear(); }
            Head();
            GUILayout.Space(8); GUILayout.BeginHorizontal();
            GUILayout.BeginVertical(GUILayout.Width(Side - 12));
            float each = Mathf.Min(34, (_window.height - 185 - 20) / Tabs.Length - 3); // all of them fit at every Menu Size
            foreach (var t in Tabs)
            {
                if (t == "Lighting" || t == "Presets") GUILayout.Space(10);
                bool hit = GUILayout.Button(t, t == Tab && !Listing ? _pageOn : _page, GUILayout.Height(each));
                if (Event.current.type == EventType.Repaint) _places[t] = _window.position + GUILayoutUtility.GetLastRect().center;
                GUILayout.Space(3); if (hit) { bool again = t == Tab && !Listing; Go(t); if (!again) Return(); }
            }
            GUILayout.EndVertical(); GUILayout.Space(12); GUILayout.BeginVertical();
            Scroll = GUILayout.BeginScrollView(Scroll, false, false, GUIStyle.none, _bar); GUILayout.BeginVertical();
            if (Listing) Found(); else if (Tab == "Start") StartPage(); else if (Tab == "Presets") Presets(); else if (Tab == "Glow Sources") Things(); else if (Tab == "Extra Files") Files(); else Sliders(Tab);
            GUILayout.EndVertical(); if (Event.current.type == EventType.Repaint) _high = GUILayoutUtility.GetLastRect().yMax;
            GUILayout.EndScrollView();
            if (Event.current.type == EventType.Repaint) { var r = GUILayoutUtility.GetLastRect(); _shown = r.height; if (_at == null && GameInput.IsPrimaryDeviceGamepad()) _at = _stops.Find(s => !s.Fixed && s.At.y >= Scroll.y)?.Id; Reveal(); if (!Listing) _left[Tab] = Scroll.y; _list = _window.position + r.position - Scroll; }
            GUILayout.EndVertical(); GUILayout.EndHorizontal(); GUILayout.Space(6);
            GUILayout.Label(_help.Length > 0 ? _help : Time.unscaledTime < _saidAt + 5 ? _said : GameInput.IsPrimaryDeviceGamepad() ? "Up / down: choose   Left / right: change   Confirm: switch, open   Shoulder buttons: pages   Up from the first row: Undo, Changed   Back: close" : "Point at a setting to read what it does.   F9 / Esc: close   F10: Photic on or off   Also: arrow keys, Enter, Page Up / Down, Ctrl+Z", _small, GUILayout.Height(HelpHigh));
            GUILayout.EndArea(); GUI.enabled = true; if (ask) Question();
        }
        // ---- HDR may make this window unreadable on some screens: unless the player says it is fine, it goes off again by itself. ----
        private float _asking; private bool _hdr; private float _hdrAt = -100; private int _hdrWas; private const float AskFor = 15;
        public bool Asking => _asking > 0; public void Ask() { _asking = Time.unscaledTime + AskFor; _typing = ""; _unfocus = true; }
        private void WatchHdr()
        {
            if (Settings.Hdr.Int != _hdrWas) { _hdrWas = Settings.Hdr.Int; _hdrAt = Open ? Time.unscaledTime : -100; } // only what was changed in this window
            if (HdrOutput.On != _hdr) { _hdr = HdrOutput.On; if (_hdr && Open && Time.unscaledTime < _hdrAt + 5) Ask(); }
            if (Asking && Time.unscaledTime > _asking) Answer(false);
        }
        public void Answer(bool keep) { if (!Asking) return; _asking = 0; if (!keep) Settings.Hdr.Value = 0; Say(keep ? "HDR stays on." : "HDR is off again."); }
        private void Question()
        {
            var r = new Rect(_window.center.x - 230, _window.center.y - 70, 460, 140); GUI.DrawTexture(new Rect(r.x - 2, r.y - 2, r.width + 4, r.height + 4), _fill); GUI.DrawTexture(r, _back); GUI.DrawTexture(r, _back);
            GUI.Label(new Rect(r.x + 20, r.y + 14, r.width - 40, 26), "Is the picture fine in HDR?", _title); GUI.Label(new Rect(r.x + 20, r.y + 46, r.width - 40, 26), $"HDR goes off again in {Mathf.CeilToInt(_asking - Time.unscaledTime)} s.", _label);
            if (GUI.Button(new Rect(r.x + 20, r.y + 88, 205, 34), "Keep HDR (Enter)", _tabOn)) Answer(true); if (GUI.Button(new Rect(r.x + 235, r.y + 88, 205, 34), "Switch Off (Esc)", _tab)) Answer(false);
        }

        // ---- Undo: one step for each pull of a slider, click or loaded preset. What follows within a moment, such as a held arrow key, belongs to the same step. ----
        private readonly List<Settings.Moment> _undo = new List<Settings.Moment>(); private Settings.Moment _last; private int _seen; private bool _going; private float _goneAt;
        public int Undos => _undo.Count; // for the test
        private void Watch()
        {
            if (_last == null) { _last = Settings.Now(); _seen = Settings.Version; _going = false; }
            else if (Settings.Version != _seen) { if (!_going) { _undo.Add(_last); if (_undo.Count > 50) _undo.RemoveAt(0); } _going = true; _goneAt = Time.unscaledTime; _last = Settings.Now(); _seen = Settings.Version; }
            else if (_going && GUIUtility.hotControl == 0 && Time.unscaledTime > _goneAt + 0.3f) _going = false;
        }
        public void Undo()
        {
            Watch(); if (_undo.Count == 0) return; Settings.Back(_undo[_undo.Count - 1]); _undo.RemoveAt(_undo.Count - 1); _last = null; Watch(); Say("The last change was taken back.");
        }
        // The buttons at the top, for the controller and the arrow keys too: they lie above the page.
        private bool Top(string id, Rect r, System.Action press, string help)
        {
            if (Event.current.type != EventType.Repaint) return false; bool at = _at == id;
            _stops.Add(new Stop { Id = id, At = new Rect(_window.position + r.position - _list, r.size), Press = press, Fixed = true }); if (at) GUI.DrawTexture(new Rect(r.x - 3, r.y - 3, r.width + 6, r.height + 6), _chosen);
            if (at || _at == null && r.Contains(Event.current.mousePosition)) _help = help; return at;
        }
        private void Head()
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Photic", _title, GUILayout.Width(80), GUILayout.Height(30));
            GUILayout.Label($"{_fps:0} FPS   Photic {_ms.Sum():0.0} ms{(FrameGen.On && FrameGen.Works && FrameGen.Shown.y > 0 ? $" (real: {FrameGen.Shown.x:0}, shown: {FrameGen.Shown.y:0})" : "")}{(Settings.Upscaling.Int == 5 && Upscaler.Working ? "   Auto: " + Upscaler.Auto.Names[Upscaler.Auto.Step] : "")}", _small, GUILayout.Height(24)); GUILayout.FlexibleSpace();
            bool on = Check(!Settings.Off, "Photic On"); if (on == Settings.Off) Settings.Off = !on; Top("top on", GUILayoutUtility.GetLastRect(), () => Settings.Off = !Settings.Off, "<b>Photic On</b>   Off: the original game, to compare. Your settings stay. Also with F10.");
            if (Player.main != null) { bool pause = Check(_pause, "Pause Game"); if (pause != _pause) { _pause = pause; Freeze(pause); } Top("top pause", GUILayoutUtility.GetLastRect(), () => { _pause = !_pause; Freeze(_pause); }, "<b>Pause Game</b>   Whether the game stands still while this window is open."); }
            if (GUILayout.Button("X", _button, GUILayout.Width(30), GUILayout.Height(26))) SetOpen(false); Top("top close", GUILayoutUtility.GetLastRect(), () => SetOpen(false), "Closes this window. Everything is kept.");
            GUILayout.EndHorizontal(); GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            GUI.SetNextControlName(Finder); string find = GUILayout.TextField(_find, 40, _findStyle, GUILayout.Width(250), GUILayout.Height(28)); var box = GUILayoutUtility.GetLastRect();
            if (find != _find) { _find = find; Fresh(); }
            if (_find.Length == 0 && GUI.GetNameOfFocusedControl() != Finder) GUI.Label(new Rect(box.x + 10, box.y, box.width, box.height), "Search all settings (Ctrl+F)", _faint);
            if (Event.current.type == EventType.Repaint) { _places["Search"] = _window.position + box.center; _findBox = new Rect(_window.position + box.position, box.size); if (_toFinder) { _toFinder = false; GUI.FocusControl(Finder); } }
            GUILayout.Space(6); if (GUILayout.Button("Changed", _moved ? _tabOn : _tab, GUILayout.Width(90), GUILayout.Height(28))) { _moved = !_moved; Fresh(); }
            if (Event.current.type == EventType.Repaint) { var r = GUILayoutUtility.GetLastRect(); _places["Changed"] = _window.position + r.center; Top("top changed", r, () => { _moved = !_moved; Fresh(); }, "Shows only what you changed: what differs from the preset or from the quality level in use."); }
            GUILayout.Space(6); { var was = GUI.color; if (_undo.Count == 0) GUI.color = new Color(1, 1, 1, 0.35f); if (GUILayout.Button("Undo", _tab, GUILayout.Width(60), GUILayout.Height(28))) Undo(); GUI.color = was; }
            if (Event.current.type == EventType.Repaint) { var r = GUILayoutUtility.GetLastRect(); _places["Undo"] = _window.position + r.center; Top("top undo", r, Undo, _undo.Count == 0 ? "Takes back the last change, one after the other (Ctrl+Z). Nothing was changed yet." : "Takes back the last change, one after the other (Ctrl+Z). Also a preset, a level or a reset."); }
            GUILayout.Space(10); GUILayout.Label($"Look: {Settings.Current}{(Differs ? " (changed)" : "")}      Quality: {(Settings.Level < 0 ? "Custom" : Settings.Levels[Settings.Level])}", _label, GUILayout.Height(28));
            GUILayout.EndHorizontal();
        }
        private int _differsAt = -1; private bool _differs; // the flag of Settings stays on when a slider is put back; this looks at the numbers
        private bool Differs { get { if (_differsAt != Settings.Version) { _differsAt = Settings.Version; _differs = GlowStrengths.Own.Count > 0 || Settings.All.Any(s => !s.Local && !s.IsSpeed && Settings.Moved(s)); } return _differs && Settings.Changed; } }
        private bool Check(bool on, string text)
        {
            var r = GUILayoutUtility.GetRect(130, 26, GUILayout.Width(130));
            var b = new Rect(r.x, r.y + 5, 16, 16); GUI.DrawTexture(b, _mark); if (on) GUI.DrawTexture(new Rect(b.x + 3, b.y + 3, 10, 10), _fill);
            GUI.Label(new Rect(r.x + 24, r.y, r.width - 24, 26), text, _label);
            return GUI.Button(r, GUIContent.none, GUIStyle.none) ? !on : on;
        }
        private void Say(string s) { _said = s; _saidAt = Time.unscaledTime; }

        // ---- Pages ----
        private static readonly string[] Tabs = { "Start", Settings.Speed, "HDR", "Lighting", "Glow Sources", "Water", "Effects", "Glass", "Sky", "View Distance", "Image", "Presets", "Extra Files" }; // how well and how fast; how it looks; files
        public bool Searching => Listing; // for the test
        public void Go(string page, string find = "", bool moved = false) { Tab = page; _find = find; _moved = moved; _unfocus = true; Fresh(); }
        // Coming back to a page, by its button or out of the search, finds it scrolled as it was left. Its button pressed once more goes to the top.
        private readonly Dictionary<string, float> _left = new Dictionary<string, float>(); private void Return() { if (_left.TryGetValue(Tab, out float y)) Scroll.y = y; }
        private void Fresh() { Scroll = Vector2.zero; _toDelete = ""; _typing = ""; _listed = null; _hits = null; _at = null; }
        // A page's groups whose fine sliders show too. Kept in a small file of its own, because it is no setting.
        private readonly HashSet<string> _open = new HashSet<string>(); private bool _openChanged; private static string OpenFile => System.IO.Path.Combine(Settings.Folder, "menu.txt");
        public void Unfold(string page, string group, bool open) { if (open ? _open.Add(page + "/" + group) : _open.Remove(page + "/" + group)) _openChanged = true; }
        private void Remember()
        {
            if (!_openChanged || !Settings.Kept) return; _openChanged = false;
            try { System.IO.Directory.CreateDirectory(Settings.Folder); System.IO.File.WriteAllLines(OpenFile, _open.Concat(new[] { "size=" + Zoom.ToString(CultureInfo.InvariantCulture) })); } catch (System.Exception e) when (e is System.IO.IOException || e is System.UnauthorizedAccessException) { Plugin.Log.LogWarning(e.Message); }
        }
        private void Recall()
        {
            if (!Settings.Kept) return;
            try { if (System.IO.File.Exists(OpenFile)) foreach (var l in System.IO.File.ReadAllLines(OpenFile)) if (!l.StartsWith("size=")) _open.Add(l); else if (float.TryParse(l.Substring(5), NumberStyles.Float, CultureInfo.InvariantCulture, out float size) && System.Array.IndexOf(Sizes, size) >= 0) Zoom = size; } catch (System.Exception e) when (e is System.IO.IOException || e is System.UnauthorizedAccessException) { Plugin.Log.LogWarning(e.Message); }
        }

        // ---- Without a mouse: every row of the page is a stop for the controller or the arrow keys ----
        private class Stop { public bool Fixed; public string Id; public Rect At; public System.Action<int> Side; public System.Action Press, Clear; }
        private readonly List<Stop> _stops = new List<Stop>(); private string _at, _show; private float _nextStep; private Vector2 _mouse;
        public string At => _at; // for the test
        private bool Add(string id, Rect r, System.Action<int> side, System.Action press, System.Action clear = null)
        {
            if (Event.current.type != EventType.Repaint) return false;
            _stops.Add(new Stop { Id = id, At = r, Side = side, Press = press, Clear = clear }); _inList[id] = r.center;
            if (_at == id || _at == null && r.Contains(Event.current.mousePosition)) GUI.DrawTexture(new Rect(r.x - 4, r.y, r.width + 4, r.height), _at == id ? _chosen : _over);
            return _at == id || _at == null && r.Contains(Event.current.mousePosition);
        }
        private void Reveal() // scrolls to the stop just reached
        {
            var s = _show == null ? null : _stops.Find(x => x.Id == _show); if (s == null) return; _show = null; if (s.Fixed) return;
            if (s.At.y < Scroll.y + 40) Scroll.y = Mathf.Max(0, s.At.y - 40); else if (s.At.yMax > Scroll.y + _shown - 20) Scroll.y = s.At.yMax - _shown + 20;
        }
        /// One press on the controller or an arrow key: x left and right, y up (-1) and down (1).
        public void Step(int x, int y)
        {
            var now = _stops.Find(s => s.Id == _at); if (_stops.Count == 0) return;
            if (now == null) { now = _stops.Find(s => s.At.y >= Scroll.y) ?? _stops[0]; _at = _show = now.Id; return; }
            if (x != 0 && now.Side != null) { now.Side(x); return; }
            Stop best = null; float least = float.MaxValue;
            foreach (var s in _stops)
            {
                var d = s.At.center - now.At.center; float ahead = x != 0 ? d.x * x : d.y * y, aside = Mathf.Abs(x != 0 ? d.y : s.At.x < now.At.xMax && s.At.xMax > now.At.x ? 0 : d.x);
                if (ahead < 8 || x != 0 && aside > 8) continue; float far = ahead + aside * 0.05f; if (far < least) { least = far; best = s; }
            }
            if (best != null) _at = _show = best.Id;
        }
        public void Press() { _stops.Find(s => s.Id == _at)?.Press?.Invoke(); }
        private void Keys()
        {
            if (_typing != "" || Time.frameCount <= _quiet) return;
            if (Asking) { if (Input.GetKeyDown(KeyCode.Return) || GameInput.IsPrimaryDeviceGamepad() && GameInput.GetButtonDown(GameInput.Button.UISubmit)) Answer(true); else if (GameInput.IsPrimaryDeviceGamepad() && GameInput.GetButtonDown(GameInput.Button.UICancel)) Answer(false); return; }
            if (Input.GetKey(KeyCode.LeftControl) && Input.GetKeyDown(KeyCode.F)) _toFinder = true;
            if (Input.GetKey(KeyCode.LeftControl) && Input.GetKeyDown(KeyCode.Z) && GUIUtility.keyboardControl == 0) Undo();
            if ((Vector2)Input.mousePosition != _mouse) { _mouse = Input.mousePosition; _at = null; }
            if (GUIUtility.keyboardControl != 0) return; bool pad = GameInput.IsPrimaryDeviceGamepad();
            bool Held(KeyCode k, GameInput.Button b) => Input.GetKey(k) || pad && GameInput.GetButtonHeld(b); bool Down(KeyCode k, GameInput.Button b) => Input.GetKeyDown(k) || pad && GameInput.GetButtonDown(b);
            int x = (Held(KeyCode.RightArrow, GameInput.Button.UIRight) ? 1 : 0) - (Held(KeyCode.LeftArrow, GameInput.Button.UILeft) ? 1 : 0), y = (Held(KeyCode.DownArrow, GameInput.Button.UIDown) ? 1 : 0) - (Held(KeyCode.UpArrow, GameInput.Button.UIUp) ? 1 : 0);
            if (x == 0 && y == 0) _nextStep = 0;
            else if (Time.unscaledTime >= _nextStep) { Step(y != 0 ? 0 : x, y); _nextStep = Time.unscaledTime + (_nextStep == 0 ? 0.35f : 0.06f); }
            if (Down(KeyCode.Return, GameInput.Button.UISubmit)) Press();
            if (Down(KeyCode.Delete, GameInput.Button.UIClear)) _stops.Find(s => s.Id == _at)?.Clear?.Invoke();
            int turn = (Down(KeyCode.PageDown, GameInput.Button.UINextTab) ? 1 : 0) - (Down(KeyCode.PageUp, GameInput.Button.UIPrevTab) ? 1 : 0);
            if (turn != 0) { Go(Tabs[(System.Array.IndexOf(Tabs, Tab) + turn + Tabs.Length) % Tabs.Length]); Return(); }
            if (pad && GameInput.GetButtonDown(GameInput.Button.UICancel)) Back();
        }
        // Esc or "back": first out of the search, then out of the window.
        private void Back() { if (Asking) Answer(false); else if (Listing) { Go(Tab); Return(); } else SetOpen(false); }

        // ---- Pieces of a page ----
        private void Heading(string text) { GUILayout.Space(6); GUILayout.Label(text, _groupStyle, GUILayout.Height(24)); }
        // A button that the controller reaches too.
        private void Do(string text, System.Action what, bool on = false, float width = 180, string id = null, string help = null)
        {
            if (GUILayout.Button(text, on ? _tabOn : _button, GUILayout.Width(width), GUILayout.Height(28))) what();
            if (Event.current.type == EventType.Repaint && Add(id ?? text, GUILayoutUtility.GetLastRect(), null, what) && help != null) _help = help;
        }
        // A name, some choices beside it, and what it costs right now.
        private void Choose(string id, string name, string help, string[] choices, int now, System.Action<int> set, System.Func<int, bool> barred = null, string cost = null)
        {
            var r = GUILayoutUtility.GetRect(Wide, RowHeight); int n = choices.Length;
            void Move(int by) { int i = now + by; while (i >= 0 && i < n && barred != null && barred(i)) i += by; if (i >= 0 && i < n) set(i); }
            if (Add(id, r, Move, () => { if (n == 2) set(1 - now); else Move(1); })) _help = help.StartsWith("<b>") ? help : $"<b>{name}</b>   {help}";
            Fits(name, _label, 200); GUI.Label(new Rect(r.x, r.y, 200, RowHeight), name, _label); float w = (r.width - 205 - (cost != null ? 85 : 0)) / n;
            if (choices.Any(c => _tab.CalcSize(new GUIContent(c)).x > (Wide - 290) / n - 3)) // too many to stand side by side, as in Row
            {
                float all = w * n - 3; if (GUI.Button(new Rect(r.x + 205, r.y + 2, 30, 26), "<", _tab)) Move(-1); if (GUI.Button(new Rect(r.x + 205 + all - 30, r.y + 2, 30, 26), ">", _tab)) Move(1); if (GUI.Button(new Rect(r.x + 238, r.y + 2, all - 66, 26), choices[now], _tabOn)) { if (now == n - 1) set(0); else Move(1); } n = 0;
            }
            for (int i = 0; i < n; i++)
            {
                bool no = barred != null && barred(i); var was = GUI.color; if (no) GUI.color = new Color(1, 1, 1, 0.35f);
                Fits(choices[i], _tab, w - 3); if (GUI.Button(new Rect(r.x + 205 + i * w, r.y + 2, w - 3, 26), choices[i], i == now ? _tabOn : _tab) && !no) set(i); GUI.color = was;
            }
            if (cost != null) GUI.Label(new Rect(r.xMax - 80, r.y, 80, RowHeight), cost, _right);
        }
        private static readonly string[] OffOn = { "Off", "On" };
        private void ChooseOf(Setting s, string cost) => Choose(s.Key, s.Name, Help(s), s.Choices ?? OffOn, s.Choices != null ? s.Here : s.Value > 0.5f ? 1 : 0, i => s.Value = i, s.Idle ? i => true : s.Barred, cost);
        // Always in the same order: whose text it is, why it does nothing now, what it does, and where "Reset" leads.
        private static string Help(Setting s) => $"<b>{s.Name}</b>   {(s.Idle ? $"<color=#ffcc73>{s.WhyIdle}</color> " : "")}{s.Help}{(!s.Idle && s.Cannot?.Invoke() is string no ? $" <color=#ffcc73>{no}</color>" : "")}   Default: {s.TextOf(Settings.Normal(s))}.";
        private string Cost(params int[] parts) { float ms = parts.Sum(i => _ms[i]); return ms < 0.005f ? "-" : ms.ToString("0.0", CultureInfo.InvariantCulture) + " ms"; }

        // ---- Start ----
        // ---- Extra Files ----
        private void MissingNote() // stands at the top of the pages where upscaling is chosen
        {
            if (!(ExtraFiles.Note is string none)) return;
            GUI.color = new Color(1, 0.8f, 0.45f); GUILayout.Label(none, _small); GUI.color = Color.white; Do("Get DLSS...", () => Go("Extra Files"), help: "Opens the page that leads you to the file and to the folder it belongs in.");
        }
        private void Files()
        {
            if (ExtraFiles.Now is ExtraFiles.Extra now)
            {
                Heading($"File {ExtraFiles.Step} of {ExtraFiles.Steps}:  {now.Name}  ({Size(now.Megabytes)})");
                GUILayout.Label((now.Ours ? "Your browser shows Photic's own files on Nexus Mods.\n1. Download \"Photic 2D Effects\" there.\n2. Unpack it into the game folder, or press Open Folder and move photic.pictures out of it into that one.\n" : $"Your browser shows the official page of {(now.Nvidia ? "NVIDIA" : "AMD")}.\n1. Press \"Download raw file\" there: the arrow at the top right of the file.\n2. Press Open Folder and move the file from your downloads into it.{(now.Sub != null ? " It is a folder of its own, because the other network's file has the same name." : "")}\n") + $"{(ExtraFiles.Step < ExtraFiles.Steps ? "As soon as it is there, the page of the next file opens by itself." : "As soon as it is there, you are done.")}", _small);
                GUILayout.Space(6); GUILayout.BeginHorizontal(); Do("Open Folder", ExtraFiles.OpenFolder, width: 160, help: ExtraFiles.Target); GUILayout.Space(6); Do("Page Again", ExtraFiles.OpenPage, width: 160, help: now.Page); GUILayout.Space(6);
                Do("Skip This File", ExtraFiles.Skip, width: 160); GUILayout.Space(6); Do("Stop", ExtraFiles.Stop, width: 160); GUILayout.EndHorizontal();
            }
            else if (ExtraFiles.Done)
            {
                GUI.color = new Color(0.5f, 1, 0.6f); GUILayout.Label((ExtraFiles.Skipped ? "That was the last file." : "All files are there.") + (ExtraFiles.OnlyOurs ? " The new effects show from now on." : " Choose Upscaling and Frame Generation on the page Quality. If something doesn't switch on, restart the game."), _small); GUI.color = Color.white;
                GUILayout.Space(6); if (ExtraFiles.OnlyOurs) Do("Fine", ExtraFiles.Stop); else Do("To the Page Quality", () => { ExtraFiles.Stop(); Go(Settings.Speed); });
            }
            else GUILayout.Label("Photic runs without any of these files. The 2D effects are a download of their own because they are large. The others belong to NVIDIA and AMD and may not be part of Photic, so you get them from the official pages. Tick what you want, and Photic opens the right pages one after the other.", _small);
            Heading("Built In");
            foreach (var (name, what) in new[] { ("FSR 3 upscaling", "Every card with DirectX 12"), ("FSR frame generation, 2x to 4x", "Every card with DirectX 12") })
            { var r = GUILayoutUtility.GetRect(Wide, 46); GUI.Label(new Rect(r.x + 32, r.y, 440, 24), name, _label); GUI.Label(new Rect(r.x + 32, r.y + 22, 560, 24), what, _small); GUI.color = new Color(0.5f, 1, 0.6f); GUI.Label(new Rect(r.xMax - 100, r.y + 6, 100, 28), "Built in", _right); GUI.color = Color.white; }
            Heading("Extra Files");
            foreach (var c in ExtraFiles.All)
            {
                var r = GUILayoutUtility.GetRect(Wide, 66); bool on = ExtraFiles.Ticked(c), here = c.Here; var one = c; System.Action flip = () => ExtraFiles.Tick(one, !ExtraFiles.Ticked(one)); string files = string.Join(" and ", c.Files.Select(f => $"{f.Name} ({Size(f.Megabytes)})"));
                if (!here && Add("extra " + c.Name, r, x => ExtraFiles.Tick(one, x > 0), flip)) _help = $"{c.Name}: {(on ? "ticked" : "not ticked")}. {(c.Fits() ? "Made for your card." : $"Your card is a {ExtraFiles.Card}.")}";
                string about = c.Wrong() ?? c.For; Fits(about, _small, 570); Fits(files, _small, 650);
                GUI.Label(new Rect(r.x + 32, r.y, 440, 24), c.Name, _label); GUI.Label(new Rect(r.x + 32, r.y + 22, 570, 24), about, _small); GUI.Label(new Rect(r.x + 32, r.y + 40, 650, 24), files, _small);
                GUI.color = here ? new Color(0.5f, 1, 0.6f) : c.Fits() ? new Color(1, 0.8f, 0.45f) : new Color(1, 1, 1, 0.35f); GUI.Label(new Rect(r.xMax - 100, r.y + 6, 100, 28), here ? "Installed" : c.Wrong() != null ? "Outdated" : "Missing", _right); GUI.color = Color.white;
                if (here) continue; GUI.Box(new Rect(r.x + 2, r.y + 3, 20, 20), GUIContent.none, _button); if (on) GUI.DrawTexture(new Rect(r.x + 6, r.y + 7, 12, 12), _fill);
                if (GUI.Button(r, GUIContent.none, GUIStyle.none)) flip();
            }
            var wanted = ExtraFiles.Wanted; if (ExtraFiles.Now != null) return; GUILayout.Space(6);
            if (wanted.Count > 0) Do($"Get {(wanted.Count == 1 ? "1 File" : wanted.Count + " Files")}, {Size(wanted.Sum(f => f.Megabytes))}", ExtraFiles.Lead, width: 220, id: "extra get", help: "Opens the page of the first file in your browser.");
            else Do("Open Folder", ExtraFiles.OpenFolder, help: ExtraFiles.Folder);
        }
        private static string Size(float megabytes) => megabytes < 0.1f ? "under 0.1 MB" : megabytes.ToString("0", CultureInfo.InvariantCulture) + " MB";

        private void StartPage()
        {
            MissingNote();
            Heading("Quality"); LevelRow();
            Heading("Look");
            const int Across = 6; float side = (Wide - (Across - 1) * 6) / Across; int at = 0; if (_looks == null) _looks = Settings.OwnPresets.Concat(Settings.SavedPresets()).ToList();
            foreach (string p in _looks)
            {
                if (at % Across == 0) GUILayout.BeginHorizontal();
                var r = GUILayoutUtility.GetRect(side, side * 0.5f + 22, GUILayout.Width(side)); string look = p; System.Action load = () => { Settings.LoadLook(look); Say("Loaded: " + look); };
                if (Add("look " + p, r, null, load)) _help = p + ". A look never changes the quality settings." + (Settings.Changed ? " Your own changes go; Undo brings them back." : "");
                if (p == Settings.Current) GUI.DrawTexture(new Rect(r.x - 2, r.y - 2, side + 4, side * 0.5f + 4), _fill);
                GUI.DrawTexture(new Rect(r.x, r.y, side, side * 0.5f), LookPicture.Of(p)); GUI.Label(new Rect(r.x, r.y + side * 0.5f, side, 20), p, _under);
                if (GUI.Button(r, GUIContent.none, GUIStyle.none)) load();
                at++; if (at % Across == 0) { GUILayout.EndHorizontal(); GUILayout.Space(4); } else GUILayout.Space(6);
            }
            if (at % Across != 0) { GUILayout.FlexibleSpace(); GUILayout.EndHorizontal(); }
            Heading("What Costs Most, and How Much Right Now");
            var s = Settings.Mode; Choose("start rays", "Ray Tracing", "Off: no ray is traced at all. Light comes from coarse blocks (Voxel), glass and reflections are the game's own, and all other effects stay. By far the biggest gain in speed." + (NativeRays.Rays ? "" : " This graphics card has no ray tracing."), OffOn, s.Here == 1 ? 1 : 0, i => { if (i == 1) s.Value = 1; else if (s.Here == 1) s.Value = 2; }, i => i == 1 && !NativeRays.Rays, "");
            ChooseOf(s, Cost(0));
            ChooseOf(Settings.GlassOn, Cost(4));
            Choose("start bend", Settings.BendOn.Name, "How the view bends in windows, tanks and vehicle glass. Off: seen straight. Fast: only from the picture. Traced: with rays for what the picture doesn't show. The cost is part of " + Settings.GlassOn.Name + ".", new[] { "Off", "Fast", "Traced" }, !Settings.BendOn.On || Settings.Panes.All(p => p.Value == 0) ? 0 : Settings.Panes.All(p => p.Value <= 1) ? 1 : 2, i =>
                { Settings.BendOn.Value = i > 0 ? 1 : 0; if (i > 0) foreach (var p in Settings.Panes) p.Value = i == 1 ? 1 : p.Default; }, Settings.BendOn.Idle ? i => true : (System.Func<int, bool>)null, "");
            Choose("start fog", Settings.FogOn.Name, "Cloudy water, light beams, shadows and silt. Finer: sharper beams, but slower. Off: the game's own fog, without Photic's marine snow and silt.", new[] { "Off", "Low", "Medium", "High" }, Settings.FogOn.Value < 0.5f ? 0 : 1 + Mathf.RoundToInt(Settings.FogFine.Value), i => { Settings.FogOn.Value = i > 0 ? 1 : 0; if (i > 0) Settings.FogFine.Value = i - 1; }, null, Cost(1));
            ChooseOf(Settings.SeaOn, Cost(2)); ChooseOf(Settings.SkyOn, Cost(3)); ChooseOf(Settings.AirOn, Cost(6));
            ChooseOf(Settings.Upscaling, Cost(5)); ChooseOf(Settings.FrameGeneration, ""); Later(Settings.FrameGeneration, GUILayoutUtility.GetLastRect());
            Heading("Reporting a Fault"); GUILayout.BeginHorizontal();
            Do("Create Report", Report.Create, help: "Puts the logs, your settings and the game's newest crash report into one zip file and opens its folder. Your Windows name is taken out. Nothing is sent by itself. The file crash.dmp stays out, because it holds parts of the game's memory; the text in the zip says where it lies.");
            GUILayout.Space(10); GUILayout.Label(Report.Busy ? "The report is being made..." : Report.Made != null ? "Ready: " + System.IO.Path.GetFileName(Report.Made) : Report.Failed != null ? "It could not be made: " + Report.Failed : "For a crash, a freeze or anything else that goes wrong", _label, GUILayout.Height(28)); GUILayout.EndHorizontal();
            Heading("This Window"); Choose("menu size", "Menu Size", "How large the text and the buttons of this window are. Larger ones are for a TV or a small screen; long pages then scroll.", new[] { "100%", "125%", "150%" }, System.Array.IndexOf(Sizes, Zoom), i => { Zoom = Sizes[i]; _openChanged = true; }, null, "");
        }
        private List<string> _looks;
        // One switch for everything that costs time, and the upscaling that goes with it. That one is only offered: it belongs to the screen, and the player may not want it.
        private void LevelRow()
        {
            GUILayout.BeginHorizontal(); int level = Settings.Level; float w = (Wide - 12) / 5;
            for (int i = 0; i < Settings.Levels.Length; i++) { int to = i; Do(Settings.Levels[i], () => Settings.Level = to, level == i, w, "level " + i, LevelHelp[i]); GUILayout.Space(3); }
            GUILayout.Label("Custom", level < 0 ? _tabOn : _off, GUILayout.Width(w), GUILayout.Height(28)); GUILayout.EndHorizontal();
            if (level < 0) { GUILayout.Space(4); GUILayout.Label($"Your own mix, closest to {Settings.Levels[Settings.Nearest]}", _label, GUILayout.Height(28)); return; } // as high as the row below, or the page would jump
            int with = Settings.LevelUpscaling[level]; string name = Settings.Upscaling.Choices[with]; bool on = Settings.Upscaling.Int == with; GUILayout.Space(4);
            GUILayout.BeginHorizontal(); GUILayout.Label($"Recommended upscaling for {Settings.Levels[level]}: {name}{(on ? " (in use)" : "")}", _label, GUILayout.Height(28)); GUILayout.FlexibleSpace();
            if (!on) Do("Use " + name, () => Settings.Upscaling.Value = with, id: "level upscaling", help: "Draws the 3D world at a lower resolution and enlarges it. Together with this level it gives the frame rate the level is meant for. The level alone never changes your upscaling.");
            GUILayout.EndHorizontal();
        }
        private static readonly string[] LevelHelp =
        {
            "Low: Path Traced lighting from fewer points, further bounces from a coarser memory of the light, silt in every second frame, and glass that doesn't bend.",
            "Medium: Path Traced lighting with further bounces from a coarser memory of the light, silt in every second frame, and simpler refraction in glass.",
            "High: Path Traced lighting with four bounces. What Photic is made for.",
            "Highest: a ray for every pixel, finer light beams and more bounces. For pictures and very fast cards.",
        };

        // ---- Settings ----
        // The slider that was moved last: some have a picture to adjust by, drawn by hdr.hlsl for as long as they are used.
        private Setting _used; private float _usedAt; public void Using(Setting s) { _used = s; _usedAt = Time.unscaledTime; }
        private void HdrNotes()
        {
            GUILayout.Label(HdrOutput.Info, _small); string wrong = HdrOutput.State; if (wrong != null) { GUI.color = new Color(1, 0.8f, 0.45f); GUILayout.Label(wrong, _small); GUI.color = Color.white; }
            if (!HdrOutput.On && HdrOutput.WindowsStretches) GUILayout.Label("Windows' Auto HDR is switched on for this game: it may stretch the ordinary picture, which makes color bands easier to see. With HDR Output running it stays out of the way.", _small);
            GUILayout.Label("Nits measure brightness. White on an ordinary screen has 100 to 250. These settings belong to your screen: presets never change them.", _small);
        }
        private void Sliders(string tab)
        {
            if (tab == "HDR") HdrNotes();
            if (tab == Settings.Speed) { MissingNote(); LevelRow(); GUILayout.Space(6); }
            if (tab == Settings.Speed) { string times = ""; for (int i = 0; i < _ms.Length; i++) if (_ms[i] >= 0.05f) times += $"{MsNames[i]} {_ms[i]:0.0}    "; GUILayout.Label("Milliseconds on the graphics card right now:  " + (times == "" ? "not measured yet" : times), _small); }
            foreach (var g in Settings.All.Where(s => s.Tab == tab).GroupBy(s => s.Group))
            {
                string id = tab + "/" + g.Key; bool open = _open.Contains(id); int more = g.Count(s => !s.Leading), moved = open ? 0 : g.Count(s => !s.Leading && Settings.Moved(s));
                GUILayout.Space(6); var r = GUILayoutUtility.GetRect(Wide, 26); GUI.Label(new Rect(r.x, r.y, 400, 26), g.Key, _groupStyle);
                if (more > 0)
                {
                    System.Action flip = () => Unfold(tab, g.Key, !open); var b = new Rect(r.xMax - 180, r.y + 1, 180, 24);
                    if (Add("More " + id, b, null, flip)) _help = open ? "Hides the fine settings of this group." : "Shows the fine settings: " + string.Join(", ", g.Where(s => !s.Leading).Select(s => s.Name)) + ".";
                    if (GUI.Button(b, open ? "Less" : $"More ({more}){(moved > 0 ? $", {moved} changed" : "")}", _smallButton)) flip();
                }
                foreach (var s in g) if (s.Leading || open) Row(s);
            }
            GUILayout.Space(10); Do("Reset This Page", () => { foreach (var s in Settings.All) if (s.Tab == tab) s.Value = Settings.Normal(s); }, help: "Puts every setting of this page back to what the preset and the quality level say.");
        }
        private void Row(Setting s)
        {
            var r = GUILayoutUtility.GetRect(Wide, RowHeight);
            if (Add(s.Key, r, by => Nudge(s, by), () => { if (s.Choices != null) s.Value = (s.Here + 1) % s.Choices.Length; else if (s.Switch) s.Value = s.Value > 0.5f ? 0 : 1; }, () => s.Value = Settings.Normal(s))) _help = Help(s);
            GUI.color = s.Idle || s.Tab == "HDR" && s != Settings.Hdr && !HdrOutput.On ? new Color(1, 1, 1, 0.35f) : Color.white;
            string name = (s.Now != null ? s.Now() : s.Color) is string now0 ? $"{s.Name}: {now0}" : s.Name; Fits(name, _label, 265); GUI.Label(new Rect(r.x, r.y, 265, RowHeight), name, _label);
            Later(s, new Rect(r.x, r.y, 260, RowHeight));
            var body = new Rect(r.x + 270, r.y + 1, r.width - 270, 28); float usual = Settings.Normal(s);
            if (s.Choices != null && Long(s))
            {
                float w = body.width - Right - 3; if (GUI.Button(new Rect(body.x, body.y + 2, 30, 24), "<", _tab)) Nudge(s, -1); if (GUI.Button(new Rect(body.x + w - 30, body.y + 2, 30, 24), ">", _tab)) Nudge(s, 1);
                Fits(s.Text, _tab, w - 66); if (GUI.Button(new Rect(body.x + 33, body.y + 2, w - 66, 24), s.Text, _tabOn)) s.Value = (s.Here + 1) % s.Choices.Length;
                GUI.Label(new Rect(body.xMax - Right + 8, body.y, NumberWide - 4, 28), $"{s.Here + 1} of {s.Choices.Length}", _later); Reset(s, body); GUI.color = Color.white; return;
            }
            if (s.Choices != null)
            {
                float w = (body.width - 4) / s.Choices.Length;
                for (int i = 0; i < s.Choices.Length; i++)
                {
                    bool barred = s.Barred != null && s.Barred(i); var was = GUI.color; if (barred) GUI.color = new Color(1, 1, 1, 0.35f);
                    Fits(s.Choices[i], _tab, w - 3); if (GUI.Button(new Rect(body.x + i * w, body.y + 2, w - 3, 24), s.Choices[i], i == s.Here ? _tabOn : _tab) && !barred) s.Value = i; GUI.color = was;
                    if (Event.current.type == EventType.Repaint && i == Mathf.RoundToInt(usual) && Settings.Moved(s)) GUI.DrawTexture(new Rect(body.x + i * w, body.y + 26, w - 3, 2), _mark); // the usual choice, as the mark on a slider
                }
                GUI.color = Color.white; return;
            }
            if (s.Switch)
            {
                float w = (body.width - Right) / 2; int on = s.Value > 0.5f ? 1 : 0; for (int i = 0; i < 2; i++) if (GUI.Button(new Rect(body.x + i * w, body.y + 2, w - 3, 24), OffOn[i], i == on ? _tabOn : _tab)) s.Value = i;
                int part = s == Settings.FogOn ? 1 : s == Settings.SeaOn ? 2 : s == Settings.SkyOn ? 3 : s == Settings.GlassOn ? 4 : s == Settings.AirOn ? 6 : -1; if (part >= 0) GUI.Label(new Rect(body.xMax - Right + 8, body.y, NumberWide - 4, 28), Cost(part), _right); // as on Start
                Reset(s, body); GUI.color = Color.white; return; }
            float t = Mathf.InverseLerp(0, 1, s.Slide), normal = Mathf.Pow(Mathf.InverseLerp(s.Min, s.Max, usual), 1 / s.Curve);
            if (Event.current.type == EventType.Repaint) _inList[s.Key] = new Vector2(body.x + (body.width - Right) * t, body.center.y);
            float now = Bar(new Rect(body.x, body.y, body.width - Right, 28), t, normal); if (now != t) { if (Mathf.Abs(now - normal) < 0.008f) s.Value = usual; else s.Drag(now); Using(s); } // the mark holds the handle a little
            Fits(s.Text, _field, NumberWide); Number(new Rect(body.xMax - Right + 8, body.y + 3, NumberWide, 22), s.Key, s.Text, text => { if (s.Type(text)) Using(s); });
            Reset(s, body); GUI.color = Color.white;
        }
        private readonly Dictionary<Setting, bool> _long = new Dictionary<Setting, bool>();
        private bool Long(Setting s) { float width = (Wide - 274) / s.Choices.Length - 3; /* not from the row: while Unity lays out, that has no width yet */ if (!_long.TryGetValue(s, out bool l)) _long[s] = l = s.Choices.Any(c => _tab.CalcSize(new GUIContent(c)).x > width + 0.5f); return l; }
        // "needs restart" or "on closing" beside the name, before anything is changed; orange while a change waits for it.
        private void Later(Setting s, Rect r)
        {
            int waits = s.Waits?.Invoke() ?? 0; if (waits == 0) return; var was = GUI.color; if (waits == 2) GUI.color = new Color(1, 0.75f, 0.35f); GUI.Label(r, s.Later, waits == 2 ? _laterNow : _later); GUI.color = was;
        }
        private void Reset(Setting s, Rect body) { if (Settings.Moved(s) && GUI.Button(new Rect(body.xMax - 56, body.y + 3, 52, 22), "Reset", _smallButton)) s.Value = Settings.Normal(s); }
        // One step with the controller or an arrow key.
        private void Nudge(Setting s, int by)
        {
            if (s.Choices != null) { int i = s.Here + by; while (i >= 0 && i < s.Choices.Length && s.Barred != null && s.Barred(i)) i += by; if (i >= 0 && i < s.Choices.Length) s.Value = i; }
            else if (s.Switch) s.Value = by > 0 ? 1 : 0;
            else { s.Step(by); Using(s); }
        }

        // ---- Search, and "Changed" ----
        private const string Finder = "search"; private string _find = ""; private bool _moved, _toFinder, _unfocus; private Rect _findBox; private List<Setting> _hits; private string _hitsFor;
        private bool Listing => _moved || _find.Trim().Length > 0;
        /// What people call things that are named differently here.
        private static readonly Dictionary<string, string> Also = new Dictionary<string, string>
        {
            ["light.mode"] = "rtx rt raytracing ray tracing path tracing gi global illumination voxel fps performance", ["sea.rays.on"] = "sunbeams sun shafts light shafts crepuscular volumetric", ["sea.rays"] = "sunbeams sun shafts light shafts", ["sun"] = "sunlight day brightness", ["night"] = "moon dark",
            ["least"] = "too dark gamma brighter caves black", ["openwater"] = "ambient dark brighter", ["brightness"] = "too dark bright light", ["gamma"] = "too dark bright", ["air.bank"] = "island haze", ["fog.amount"] = "fog density murky visibility see farther clear water", ["fog.scatter"] = "fog brightness", ["fog.regions"] = "biome fog density per region plateaus shallows", ["fog.edge"] = "distance haze pop-in", ["fog.edge.before"] = "distance haze start", ["fog.near"] = "turbidity start distance clear zone visibility see farther", ["fog.near.inside"] = "clear zone", ["fog.near.edge"] = "clear zone soft", ["fog.lamps"] = "headlights flashlight cone volumetric", ["fog"] = "volumetric fog",
            ["sea.caustics.on"] = "light patterns net ripples", ["sea.caustics"] = "light patterns net ripples", ["sea.caustics.depth"] = "light patterns fade", ["sea.caustics.deep"] = "light patterns seabed sand", ["sea"] = "water waves surface sea fft", ["sea.height"] = "swell rough", ["sea.wake"] = "waves ripples trail boat", ["glass.worn"] = "dirt dirty scratches", ["reflect.bend"] = "glass bends light refraction distortion", ["glass.bend.craft"] = "refraction distortion cockpit seamoth cyclops prawn", ["glass.bend.base"] = "refraction distortion windows", ["glass.bend.base.in"] = "refraction distortion windows", ["glass.bend.craft.in"] = "refraction distortion cockpit seamoth cyclops prawn", ["glass.bend.tank.out"] = "refraction distortion containment", ["glass.bend.tank.in"] = "refraction distortion aquarium containment", ["glass.bend.pod.out"] = "refraction distortion escape pod", ["glass.bend.pod.in"] = "refraction distortion escape pod", ["glass.mirror.pod.out"] = "reflection rocket escape pod", ["glass.mirror.pod.in"] = "reflection rocket escape pod",
            ["reflect"] = "mirror gloss shiny ssr rtx", ["reflect.glass"] = "mirror windows", ["bloom"] = "glow glare blur halo", ["edges"] = "dark corners", ["grain"] = "noise film", ["sharpen"] = "blurry blur sharpness", ["dither"] = "banding bands", ["tonemap"] = "aces agx filmic", ["saturation"] = "colorful grey gray", ["temperature"] = "white balance warm cold", ["tint"] = "white balance",
            ["upscaling"] = "dlss fsr fps resolution performance blurry blur taa antialiasing anti-aliasing dlaa", ["upscaler"] = "nvidia amd dlss fsr", ["framegen"] = "fps smooth nvidia amd dlss fsr fluid", ["upscaling.target"] = "fps dynamic resolution", ["rebuild"] = "dlss denoiser rtx nvidia", ["memory.pool"] = "stutter hitch lag fps", ["dx12"] = "directx dx11 d3d api", ["rays.grid"] = "noise resolution fps", ["rays"] = "samples per pixel spp noise fps", ["bounces"] = "fps depth", ["smoothing"] = "denoiser strength denoising noise blur",
            ["view.distance"] = "draw distance render distance lod pop-in detail fps", ["view.far"] = "draw distance render distance lod pop-in", ["view.fade"] = "pop-in popping", ["view.map"] = "draw distance render distance", ["hdr"] = "nits display monitor", ["eyes"] = "eyes glow reaper", ["scales"] = "sparkle fish", ["dust.on"] = "dust particles plankton specks", ["dust"] = "dust particles plankton specks", ["plumes"] = "blood ink gas vents", ["silt"] = "sand mud dirt", ["kick"] = "dust kicked-up sand mud dirt",
            ["brightest"] = "firefly clamp fireflies sparkles",
            ["reflect.matte"] = "matte limit roughness",
            ["glow.on"] = "emissive lighting",
            ["glow.all"] = "emissive intensity",
            ["fog.glow"] = "emissive glow",
            ["fog.fine"] = "volumetric resolution froxel",
            ["memory.cache"] = "temporal accumulation",
            ["memory.fog"] = "temporal accumulation",
            ["memory.grid"] = "temporal accumulation",
            ["flat.mask.on"] = "drops lens screen visor blur", ["flat.mask"] = "drops lens", ["flat.mask.clear"] = "drops lens duration", ["flat.mask.rain"] = "drops lens storm weather visor", ["flat.mask.sway"] = "drops lens visor turning head", ["pools"] = "moonpool caves flooded waves inside", ["sea.float.back"] = "dive surface",
            ["relief"] = "tessellation displacement parallax rocks", ["ground.vary"] = "tiling texture repetition", ["sky"] = "clouds atmosphere", ["cloud.cover"] = "weather overcast", ["weather.storms"] = "bad weather rain", ["sky.lightning"] = "flash epilepsy thunder", ["air.mist"] = "fog", ["air.amount"] = "fog distance", ["air.bank.amount"] = "fog islands hide", ["memory.light"] = "temporal accumulation ghosting lag noise", ["memory.shine"] = "temporal accumulation ghosting lag noise", ["memory.direct"] = "temporal accumulation ghosting trails noise",
        };
        // The everyday words for what has an exact name here, by the first part of the key.
        private static readonly Dictionary<string, string> Everyday = new Dictionary<string, string> { ["fog"] = "fog haze murky", ["dust"] = "dust particles particulate detritus", ["kick"] = "dust kicked-up sediment", ["silt"] = "dust sediment", ["air"] = "fog mist haze" };
        /// All settings that fit the words, best first: by name, then by other words for it, then by page, group and help text.
        public static List<Setting> Find(string words)
        {
            string all = words.Trim().ToLowerInvariant(); var parts = all.Split(new[] { ' ' }, System.StringSplitOptions.RemoveEmptyEntries); if (parts.Length == 0) return new List<Setting>();
            bool Begins(string text, string part) { for (int i = text.IndexOf(part, System.StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + 1, System.StringComparison.Ordinal)) if (i == 0 || !char.IsLetterOrDigit(text[i - 1])) return true; return false; }
            int Rank(Setting s)
            {
                string name = s.Name.ToLowerInvariant(), also = Also.TryGetValue(s.Key, out var a) ? a : "", plain = Everyday.TryGetValue(s.Key.Split('.')[0], out var e) ? e : "", place = (s.Tab + " " + s.Group).ToLowerInvariant(), help = s.Help.ToLowerInvariant();
                if (name == all) return 0; if (name.StartsWith(all, System.StringComparison.Ordinal)) return 1; if (Begins(name, all)) return 2; if (Begins(also, all)) return 3; int worst = 0;
                foreach (string p in parts) { int n = Begins(name, p) ? 4 : Begins(also, p) || Begins(plain, p) ? 5 : name.Contains(p) ? 6 : Begins(place, p) ? 7 : Begins(help, p) ? 8 : 99; worst = Mathf.Max(worst, n); }
                return worst;
            }
            return Settings.All.Select(s => (s, r: Rank(s))).Where(x => x.r < 99).OrderBy(x => x.r).Select(x => x.s).ToList();
        }
        // The list is made once for each search, so that no row moves away under the mouse when it is put back.
        private void Found()
        {
            string key = _find + "|" + _moved + "|" + Settings.Current;
            if (_hits == null || _hitsFor != key && Event.current.type == EventType.Layout) { _hitsFor = key; _hits = _find.Trim().Length > 0 ? Find(_find) : Settings.All.ToList(); if (_moved) _hits = _hits.Where(s => Settings.Moved(s)).ToList(); }
            string count = _hits.Count == 0 ? _moved ? "Nothing differs from the preset and the quality level." : "No setting fits. Try another word." : _hits.Count == 1 ? "1 setting" : $"{_hits.Count} settings{(_hits.Count > Most ? $", the best {Most} are shown" : "")}";
            GUILayout.Label(count + (_moved && GlowStrengths.Own.Count > 0 ? $"  Also changed: {GlowStrengths.Own.Count} on the page Glow Sources." : ""), _small); string place = "";
            foreach (var s in _hits.Take(Most))
            {
                string here = s.Tab + "  >  " + s.Group; var to = s;
                if (here != place) { place = here; GUILayout.Space(4); var r = GUILayoutUtility.GetRect(Wide, 24); System.Action go = () => Show(to); if (Add("place " + s.Key, r, null, go)) _help = "Opens the page " + s.Tab + " at this setting."; if (GUI.Button(r, here, _link)) go(); }
                Row(s);
            }
        }
        private const int Most = 40;
        /// Opens the page of a setting and scrolls to it.
        public void Show(Setting s) { Go(s.Tab); if (!s.Leading) Unfold(s.Tab, s.Group, true); _at = _show = s.Key; _mouse = Input.mousePosition; }

        private const float NumberWide = 88, Right = NumberWide + 70; // room for the number and the reset button
        // A slider with a mark at the default value.
        private float Bar(Rect r, float t, float normal)
        {
            float to = GUI.HorizontalSlider(r, t, 0, 1, _track, _thumb); // draws nothing by itself, but follows the mouse
            if (Event.current.type == EventType.Repaint)
            {
                float y = r.y + r.height / 2 - 2; GUI.DrawTexture(new Rect(r.x, y, r.width, 4), _mark); GUI.DrawTexture(new Rect(r.x, y, r.width * t, 4), _fill);
                GUI.DrawTexture(new Rect(r.x + r.width * normal - 1, y - 5, 2, 14), _mark); GUI.DrawTexture(new Rect(r.x + (r.width - 8) * t, r.y + 5, 8, 18), _fill);
            }
            return to;
        }
        // ---- Typing a number ----
        // One click selects all of it, so that what is typed takes its place; a second click sets the cursor. Enter, Tab (which goes on to the next number) and a click elsewhere take it over, Esc puts the old one back.
        private string _typing = "", _typed = "", _old = "", _next; private System.Action<string> _take; private Rect _typedIn; private int _select, _quiet = -1;
        private readonly List<string> _numbers = new List<string>(); // those on the page, from top to bottom
        private static readonly AccessTools.FieldRef<int> GameIgnores = AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(GameInput), "clearInputFrame")); // up to this frame the game sees no key; its own ClearInput would also take the mouse from us
        /// A text field has the keyboard: no key means anything else.
        public static bool Typing => Main != null && Main.Open && (Main._typing != "" || GUIUtility.keyboardControl != 0 || Time.frameCount <= Main._quiet);
        public string Selected { get; private set; } = ""; public string TypingIn => _typing; // for the test
        private void Number(Rect r, string key, string text, System.Action<string> take)
        {
            bool paint = Event.current.type == EventType.Repaint; if (paint) { _numbers.Add(key); _inList["number " + key] = r.center; }
            GUI.SetNextControlName(key); string got = GUI.TextField(r, _typing == key ? _typed : text, 16, _field);
            if (paint && _next == key) { _next = null; GUI.FocusControl(key); }
            if (GUI.GetNameOfFocusedControl() != key) { if (_typing == key) _typing = ""; return; }
            if (_typing != key) { _typing = key; _old = text; _select = Time.frameCount + 2; } else if (got != _typed) _select = 0;
            _typed = got; _take = take; if (paint) _typedIn = new Rect(_list + r.position, r.size);
            var editor = (TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl);
            if (_select > 0) { editor.cursorIndex = got.TakeWhile(c => char.IsDigit(c) || c == '.' || c == '-').Count(); if (editor.cursorIndex == 0) editor.cursorIndex = got.Length; editor.selectIndex = 0; if (Time.frameCount > _select && GUIUtility.hotControl == 0) _select = 0; } // until the button is up again: Unity's field moves its cursor with the mouse
            if (paint) Selected = editor.SelectedText;
        }
        private void Typed(bool take)
        {
            string text = _typed; var to = _take; bool other = text != _old; _typing = ""; _select = 0; _take = null; GUIUtility.keyboardControl = 0; _quiet = Time.frameCount + 1;
            if (take && other) to(text); // left as it was, it isn't rounded to the places one sees
        }
        // Before anything else sees the key or the click.
        private void TypingKeys()
        {
            var e = Event.current; if (e.type == EventType.KeyDown && _typing == "" && Time.frameCount <= _quiet) { e.Use(); return; } // the same key comes a second time, as a character
            if (_typing == "") return;
            if (e.type == EventType.MouseDown) { if (!_typedIn.Contains(e.mousePosition)) Typed(true); return; }
            if (e.type != EventType.KeyDown) return;
            if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter || e.character == '\n') { Typed(true); e.Use(); }
            else if (e.keyCode == KeyCode.Escape) { Typed(false); e.Use(); }
            else if (e.keyCode == KeyCode.Tab || e.character == '\t')
            {
                int i = _numbers.IndexOf(_typing), n = _numbers.Count; Typed(true); e.Use(); if (i >= 0) _next = _show = _numbers[(i + (e.shift ? n - 1 : 1)) % n];
            }
        }

        // Single materials that glow: those that gave the most light around the player lately, and those the player changed.
        private void Things()
        {
            if (_listed == null) List();
            Row(Settings.BaseInside); Row(Settings.BaseOutside); GUILayout.Space(6);
            GUILayout.Label("Adjust single glowing objects near you. Swim around to find more.", _small);
            if (_listed.Count == 0) { GUILayout.Space(6); GUILayout.Label("No glowing objects nearby.", _label); }
            Setting kind = null;
            foreach (var o in _listed)
            {
                if (o.Kind != kind) { kind = o.Kind; GUILayout.Space(6); GUILayout.Label(kind.Name, _groupStyle, GUILayout.Height(24)); }
                var r = GUILayoutUtility.GetRect(Wide, RowHeight); string n = o.Material, key = "thing " + n;
                float normal = GlowStrengths.Normal(n), unit = normal > 0 ? normal : 1, v = GlowStrengths.Of(n) / unit, t = Mathf.Clamp01(Mathf.Pow(v / 10, 1 / 3.32f));
                if (Add(key, r, by => GlowStrengths.SetOwn(n, 10 * Mathf.Pow(Mathf.Clamp01(t + by * 0.02f), 3.32f) * unit), null, () => GlowStrengths.DropOwn(n))) _help = o.Name + ". Internal name: " + n;
                GUI.Label(new Rect(r.x, r.y, 265, RowHeight), o.Name, _label);
                var body = new Rect(r.x + 270, r.y + 1, r.width - 270, 28);
                if (Event.current.type == EventType.Repaint) _inList[key] = new Vector2(body.x + (body.width - Right) * t, body.center.y);
                float now = Bar(new Rect(body.x, body.y, body.width - Right, 28), t, Mathf.Pow(normal / unit / 10, 1 / 3.32f)); if (Mathf.Abs(now - t) > 1e-5f) { GlowStrengths.SetOwn(n, 10 * Mathf.Pow(now, 3.32f) * unit); }
                Number(new Rect(body.xMax - Right + 8, body.y + 3, NumberWide, 22), key, v.ToString("0.00", CultureInfo.InvariantCulture) + "x", text => { if (Setting.Read(text, out float typed)) GlowStrengths.SetOwn(n, Mathf.Clamp(typed, 0, 10) * unit); });
                if (GlowStrengths.Own.ContainsKey(n) && GUI.Button(new Rect(body.xMax - 56, body.y + 3, 52, 22), "Reset", _smallButton)) GlowStrengths.DropOwn(n);
            }
            GUILayout.Space(10);
            GUILayout.BeginHorizontal();
            Do("Reset This Page", () => { GlowStrengths.ClearOwn(); }); GUILayout.Space(8); Do("Refresh List", () => _listed = null);
            GUILayout.EndHorizontal();
        }
        private void List()
        {
            Look();
            foreach (string n in GlowStrengths.Own.Keys) if (!_sources.ContainsKey(n)) _sources[n] = new Source { Material = n, Name = Readable(n), Kind = Settings.GlowOther, Seen = -1000 };
            var order = new List<Setting> { Settings.BaseInside, Settings.BaseOutside, Settings.GlowVehicle, Settings.GlowPlant, Settings.GlowCreature, Settings.GlowHologram, Settings.GlowOther };
            _listed = _sources.Values.Where(o => Time.unscaledTime - o.Seen < 60 || GlowStrengths.Own.ContainsKey(o.Material)).OrderBy(o => order.IndexOf(o.Kind)).ThenBy(o => o.Name).ThenBy(o => o.Material, System.StringComparer.Ordinal).ToList();
        }
        /// The game's own names look like "Base_interior_01_wallmods_01". Makes that "Interior Wall Panel (1-1)": the numbers stay, or several would be called the same.
        private static readonly Dictionary<string, string> Words = new Dictionary<string, string>
        {
            ["wallmods"] = "Wall Panel", ["ceilingmods"] = "Ceiling Panel", ["floormods"] = "Floor Panel", ["submersible"] = "", ["seamoth"] = "Seamoth", ["exosuit"] = "Prawn Suit", ["precursor"] = "Alien",
            ["coral"] = "", ["reef"] = "", ["indoor"] = "Interior", ["alpha"] = "", ["mat"] = "", ["generic"] = "", ["opacity"] = "", ["shoker"] = "Shocker", ["tex"] = "", ["base"] = "", ["submarine"] = "", ["starship"] = "Aurora", ["exploded"] = "", ["exterrior"] = "Exterior",
        };
        public static string Readable(string material)
        {
            var words = new List<string>(); var numbers = new List<string>();
            foreach (string w in material.Split('_', ' ', '-'))
            {
                if (w.Length == 0) continue;
                if (w.All(char.IsDigit)) { numbers.Add(w.TrimStart('0').Length > 0 ? w.TrimStart('0') : "0"); continue; }
                string word = Words.TryGetValue(w.ToLowerInvariant(), out var better) ? better : char.ToUpperInvariant(w[0]) + w.Substring(1);
                if (word.Length > 0) words.Add(word);
            }
            if (words.Count == 0) return material.Replace('_', ' ');
            return string.Join(" ", words) + (numbers.Count > 0 ? " (" + string.Join("-", numbers) + ")" : "");
        }

        private readonly HashSet<string> _parts = new HashSet<string>(Settings.Parts.Where(p => p != Settings.Speed));
        private void Presets()
        {
            void Keep(string name) { string e = Settings.Save(name); Say(e ?? "Saved: " + Settings.CleanName(name)); if (e == null) { LookPicture.Forget(Settings.CleanName(name)); _looks = null; } }
            void Load(string p) { Settings.Load(p, _parts); Say(_parts.Count == 0 ? "Nothing to load: all parts are turned off." : (_parts.Count >= Settings.Parts.Length - 1 ? "Loaded: " : "Loaded parts of: ") + p); }
            Heading("Save Current Settings");
            GUILayout.BeginHorizontal();
            _name = GUILayout.TextField(_name, 40, _field, GUILayout.Width(330), GUILayout.Height(28)); GUILayout.Space(8);
            string clean = Settings.CleanName(_name); var saved = Settings.SavedPresets();
            bool there = saved.Any(p => p.Equals(clean, System.StringComparison.OrdinalIgnoreCase));
            Do(there ? "Overwrite" : "Save", () => { Keep(_name); _name = ""; GUIUtility.keyboardControl = 0; }, width: 120, id: "save");
            GUILayout.EndHorizontal();
            Heading("Share Presets");
            GUILayout.BeginHorizontal();
            Do("Import from Clipboard", () => { string e = Settings.Import(GUIUtility.systemCopyBuffer, out string got); Say(e ?? "Imported: " + got); _looks = null; }, width: 200); GUILayout.Space(8);
            Do("Export Current Settings", () => Share(null), width: 200);
            GUILayout.EndHorizontal();
            GUILayout.Label("Export copies a code to the clipboard. Paste it anywhere to share it.", _small);
            Heading("Mix Presets");
            GUILayout.BeginHorizontal();
            foreach (string part in Settings.Parts) { Do(part, () => { if (!_parts.Remove(part)) _parts.Add(part); }, _parts.Contains(part), 92, "part " + part); GUILayout.Space(3); }
            GUILayout.EndHorizontal();
            GUILayout.Label("Loading a preset below only changes the parts that are highlighted. Save the result as your own preset.", _small);
            Heading("Your Presets");
            if (saved.Count == 0) GUILayout.Label("None yet.", _label);
            foreach (string p in saved)
            {
                GUILayout.BeginHorizontal();
                Do(p, () => Load(p), p == Settings.Current, 330); GUILayout.Space(4);
                Do("Share", () => Share(p), width: 70, id: "share " + p); GUILayout.Space(4);
                Do("Overwrite", () => Keep(p), width: 100, id: "overwrite " + p); GUILayout.Space(4);
                Do(_toDelete == p ? "Confirm" : "Delete", () => { if (_toDelete == p) { Settings.Delete(p); LookPicture.Forget(p); _looks = null; _toDelete = ""; Say("Deleted: " + p); } else _toDelete = p; }, width: 80, id: "delete " + p);
                GUILayout.EndHorizontal(); GUILayout.Space(3);
            }
            Heading("Built-in Presets"); int at = 0;
            foreach (string p in Settings.OwnPresets) { if (at % 4 == 0) GUILayout.BeginHorizontal(); Do(p, () => Load(p), p == Settings.Current, (Wide - 18) / 4); if (++at % 4 == 0) { GUILayout.EndHorizontal(); GUILayout.Space(4); } else GUILayout.Space(6); }
            if (at % 4 != 0) GUILayout.EndHorizontal();
            GUILayout.Space(10); Do("Reset All Settings", () => { Settings.Load("Standard"); Say("All settings were reset."); }, help: "Everything back to Standard and the quality level High. What belongs to your screen and graphics card stays.");
        }
        private void Share(string preset)
        {
            string code = Settings.Export(preset); if (code == null) { Say("The preset could not be read."); return; }
            GUIUtility.systemCopyBuffer = code; Say("Preset code copied to the clipboard.");
        }
    }
}
