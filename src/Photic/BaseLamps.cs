using System;
using System.Collections.Generic;
using UnityEngine;

namespace Photic
{
    /// Which glowing things are lamps of a base, and their own glow by *Base Lights Inside* and *Base Lights Outside*: lamp and light go together, at 0 a lamp is dark.
    /// Screens, machines, signs and plants in a base are no lamps. Rooms and hull share materials, so the glow is set on each object and only for the materials that are lamps. At 1 nothing is set.
    public static class BaseLamps
    {
        private static readonly string[] No = { "screen", "terminal", "fabricator", "reactor", "planter", "ivy", "plant", "hull_decals", "interior_decals", "interior_04_decal", "upgradeconsole", "camtarget" }; // glowing parts of a base that are no lamps
        private static readonly int Day = Shader.PropertyToID("_GlowStrength"), Night = Shader.PropertyToID("_GlowStrengthNight"), OwnDay = Shader.PropertyToID("_EmissionLM"), OwnNight = Shader.PropertyToID("_EmissionLMNight"), Sig = Shader.PropertyToID("_SIGstr");
        private static readonly List<Material> _worn = new List<Material>(); private static readonly Dictionary<int, Renderer> _dimmed = new Dictionary<int, Renderer>(); private static bool _on = true;

        /// Whether a thing is part of a base itself, or a lamp the player put up: floodlight, spotlight, a light stick in a room.
        internal static bool Holds(Component c)
        {
            if (c.GetComponentInParent<TechLight>() != null || c.GetComponentInParent<BaseSpotLight>() != null) return true;
            var stick = c.GetComponentInParent<LEDLight>(); if (stick != null) return stick.deployed && RayLamps.InBase(stick);
            return c.GetComponentInParent<Base>() != null && c.GetComponentInParent<Constructable>() == null;
        }
        public static bool Is(Material m) => m != null && !Array.Exists(No, n => m.name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0);
        /// Whether one of its glowing parts is a lamp of a base.
        private const string Name = "AbandonedBase"; private static readonly string[] Main = { "wallmods_01", "submarine_wallmods_06_03_light", "Foundation_Platform_01" }; // long strips of halls, round lamps, strips along the foundation
        /// The bases that the Degasi's crew left behind: nobody keeps the main lights on, so these lamps are dark there, the glow as well as its light. Small lights stay as in the original: the yellow emergency lamps, buttons, screens, PDAs, data boxes, machines.
        public static bool IsMain(Material m) => m != null && Array.Exists(Main, n => m.name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0);
        /// By place as well, as the player's bases are made of the same materials.
        internal static bool Left(Component c)
        {
            if (c.GetComponentInParent<Pickupable>() != null || c.GetComponentInParent<Creature>() != null || c.GetComponentInParent<Constructable>() != null) return false;
            for (var t = c.transform; t != null; t = t.parent) if (t.name.IndexOf(Name, StringComparison.OrdinalIgnoreCase) >= 0) return true; return false;
        }
        internal static bool Dead(Renderer r) { r.GetSharedMaterials(_worn); return _worn.Exists(m => RayMaterials.Glows(m) && IsMain(m)) && Left(r); }
        /// The game lights some of these rooms with lamps that hang free in them. Those of things stand in an object of their own.
        internal static bool Dead(Light l) => l.transform.parent != null && l.transform.parent.name == "BaseCell" && Left(l);
        private static readonly List<Transform> _left = new List<Transform>(); private static MaterialPropertyBlock _block; private static bool _dark; private static float _again;
        /// Without power, now and with these settings. With *Glow* off the picture is the game's.
        internal static bool Dark => _on && Settings.GlowOn.On;
        /// Darkens the whole base around a thing, soon: also what the rays leave out, such as the simpler shapes the game draws from far away, and glass.
        internal static void Leave(Renderer r) { Transform top = null; for (var t = r.transform; t != null; t = t.parent) if (t.name.IndexOf(Name, StringComparison.OrdinalIgnoreCase) >= 0) top = t; if (top == null) return; if (!_left.Contains(top)) _left.Add(top); if (_again == 0) _again = Time.unscaledTime + 0.5f; }
        private static void Darken()
        {
            bool dark = Dark; if (dark == _dark && (_again == 0 || Time.unscaledTime < _again)) return; _dark = dark; _again = 0; _left.RemoveAll(t => t == null); _block = _block ?? new MaterialPropertyBlock();
            foreach (var t in _left) foreach (var r in t.GetComponentsInChildren<Renderer>(true)) if (Dead(r)) { r.GetPropertyBlock(_block); Set(r, _block, dark ? 0 : 1, true); }
        }
        internal static bool Any(Renderer r) { if (!Holds(r)) return false; r.GetSharedMaterials(_worn); return _worn.Exists(m => RayMaterials.Glows(m) && Is(m)); }

        /// from: what the game has set on the object. It is copied, as Unity takes for a material either its own block or the object's.
        internal static void Set(Renderer r, MaterialPropertyBlock from, float by, bool dead = false)
        {
            int id = r.GetInstanceID(); if (!_on) by = 1; if (by == 1) { if (_dimmed.Count > 0 && _dimmed.Remove(id)) Free(r); return; }
            _dimmed[id] = r; r.GetSharedMaterials(_worn);
            for (int i = 0; i < _worn.Count; i++)
            {
                var m = _worn[i]; if (m == null || !(dead ? IsMain(m) : Is(m)) || !RayMaterials.Glows(m)) continue; void F(int what) { if (m.HasProperty(what)) from.SetFloat(what, m.GetFloat(what) * by); }
                F(Day); F(Night); F(OwnDay); F(OwnNight); if (m.HasProperty(Sig)) { var s = m.GetVector(Sig); s.y *= by; s.w *= by; from.SetVector(Sig, s); }
                r.SetPropertyBlock(from, i);
            }
        }
        private static void Free(Renderer r) { r.GetSharedMaterials(_worn); for (int i = 0; i < _worn.Count; i++) r.SetPropertyBlock(null, i); }
        /// With the original picture the lamps shine as the game made them.
        internal static void Show(bool on) { if (on != _on) { _on = on; if (!on) { foreach (var r in _dimmed.Values) if (r != null) Free(r); _dimmed.Clear(); } } Darken(); }
    }
}
