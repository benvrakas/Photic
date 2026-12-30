using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Photic
{
    /// A "Graphics" button in the main menu and in the pause menu, right below the game's own "Options". It opens the same window as F9, also for players with a controller.
    internal static class MenuButton
    {
        private static uGUI_MainMenu _done; private static IngameMenu _donePause; private static int _open;

        internal static void Tick()
        {
            if (_open > 0 && Time.frameCount >= _open) { _open = 0; if (SettingsMenu.Main != null) SettingsMenu.Main.SetOpen(true); } // not during the click: right after it, the game gives the mouse to its own menu
            if (IngameMenu.main != null && IngameMenu.main != _donePause)
            {
                _donePause = IngameMenu.main; var there = _donePause.transform.Find("Main/ButtonLayout/ButtonOptions");
                if (there != null) Copy(there); else Plugin.Log.LogWarning("no Options button in the pause menu, so no Graphics button either");
            }
            var menu = uGUI_MainMenu.main; if (menu == null || menu == _done || menu.primaryOptions == null) return;
            _done = menu; Transform options = Row(menu, "OnButtonOptions"), next = Row(menu, "OnButtonCredits");
            if (options == null) { Plugin.Log.LogWarning("no Options button in the main menu, so no Graphics button either"); return; }
            // The whole row, not only the part that takes the click: everything up to where the rows part.
            while (next != null && options.parent != menu.transform && !next.IsChildOf(options.parent)) options = options.parent;
            var row = Copy(options);
            if (options.parent.GetComponent<LayoutGroup>() != null || next == null) return;
            while (next.parent != options.parent && next.parent != null) next = next.parent;
            // No automatic layout: this row and all above it move up by one.
            Vector3 step = options.localPosition - next.localPosition;
            foreach (Transform o in options.parent) if (o != row.transform && Vector3.Dot(o.localPosition - options.localPosition, step) > -1 && o.GetComponentInChildren<Button>(true) != null) o.localPosition += step;
        }
        private static GameObject Copy(Transform options)
        {
            var row = Object.Instantiate(options.gameObject, options.parent); row.name = "Photic graphics"; row.transform.SetSiblingIndex(options.GetSiblingIndex() + 1);
            foreach (var b in row.GetComponentsInChildren<Button>(true)) { b.onClick = new Button.ButtonClickedEvent(); b.onClick.AddListener(() => _open = Time.frameCount + 1); }
            foreach (var t in row.GetComponentsInChildren<TranslationLiveUpdate>(true)) t.translationKey = "Graphics"; // the game's own word, so it is there in every language
            foreach (var t in row.GetComponentsInChildren<TextMeshProUGUI>(true)) t.text = Language.main != null ? Language.main.Get("Graphics") : "Graphics";
            // Where the game names the neighbours of a button for the controller, ours goes in between.
            Button above = options.GetComponentInChildren<Button>(true), ours = row.GetComponentInChildren<Button>(true);
            if (above.navigation.mode == Navigation.Mode.Explicit)
            {
                var up = above.navigation; var mine = up; mine.selectOnUp = above; ours.navigation = mine; if (up.selectOnDown != null) { var down = up.selectOnDown.navigation; down.selectOnUp = ours; up.selectOnDown.navigation = down; }
                up.selectOnDown = ours; above.navigation = up;
            }
            return row;
        }
        private static Transform Row(uGUI_MainMenu menu, string does)
        {
            foreach (var b in menu.primaryOptions.GetComponentsInChildren<Button>(true)) for (int i = 0; i < b.onClick.GetPersistentEventCount(); i++) if (b.onClick.GetPersistentMethodName(i) == does) return b.transform;
            return null;
        }
    }
}
