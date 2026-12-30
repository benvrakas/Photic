using System.Collections.Generic;
using UnityEngine;

namespace Photic
{
    /// Traced light is an average over many frames, so it lags when the light suddenly changes: a power cut, headlights, night within seconds. This works out once per frame how much of the light around the
    /// camera has changed, and shortens every such average while that lasts. Where nothing changes they keep their full length, so there is no extra grain.
    /// Not noticed, on purpose: lamps that only move, and lamps that flicker. Each lamp has a range it was in lately, and only what leaves that range counts.
    public static class LightChange
    {
        private class Lamp { public float Low, High; public int Seen; }
        private static readonly Dictionary<int, Lamp> _lamps = new Dictionary<int, Lamp>(); private static readonly List<int> _gone = new List<int>(); private static readonly Lamp _day = new Lamp();
        private static float _recent, _rate, _until; private static int _tick, _done = -1;
        private static float _since = 1e6f, _size, _react; // frames since the last sudden change, and how much of the light it was
        /// Panels may be going dark or coming on: the scene looks at the glowing things near the camera again at once.
        internal static bool Watching => Time.unscaledTime < _until;
        /// For tests: the share of the light that changed in this frame.
        public static float Rate => _rate;

        /// The length an average may have now. every: in how many frames that average gets each of its parts anew.
        internal static float Short(float frames, int every = 1)
        {
            float quick = Mathf.Max(1, Settings.QuickLight), most = 1e6f;
            if (_react > 0) most = 0.1f / Mathf.Max(_rate * every * quick, 1e-6f) / _react; // light that changes steadily, such as at nightfall
            // After a sudden change: only what is new, until every part has had its turn once. Then half of the time since, so that what came late is forgotten as well.
            float sure = Mathf.SmoothStep(0, 1, (_size - 0.08f) / 0.2f) * Mathf.Min(1, Settings.QuickLight); if (sure > 0) most = Mathf.Min(most, (1.5f + Mathf.Max(0, _since - every) * 0.5f / every) / (sure * quick));
            return Mathf.Clamp(most, Mathf.Min(1.5f, frames), frames);
        }

        /// A panel nearby went dark or came on by this much, while we were watching.
        internal static void Panel(float by) { if (by > 0.02f && Watching) { _rate = Mathf.Max(_rate, 0.05f); _recent = Mathf.Max(_recent, 0.3f); if (by > 0.3f) { _since = 0; _size = Mathf.Max(_size, 0.3f); } } }

        private static float Left(Lamp l, float now, float ease)
        {
            if (l.Seen != _tick - 1) { l.Low = l.High = now; l.Seen = _tick; return 0; } l.Seen = _tick;
            float by = now > l.High ? now - l.High : now < l.Low ? l.Low - now : 0; l.High = now > l.High ? now : Mathf.Lerp(l.High, now, ease); l.Low = now < l.Low ? now : Mathf.Lerp(l.Low, now, ease); return by;
        }
        private static float Bright(Vector4 c) => c.x * 0.3f + c.y * 0.6f + c.z * 0.1f;

        internal static void Tick(RayLamps lamps, Vector3 eye)
        {
            if (_done == Time.frameCount) return; _done = Time.frameCount; _tick++; float time = Time.unscaledDeltaTime; if (time > 0.25f) { _tick += 5; } // after a long stop everything counts as new
            float ease = 1 - Mathf.Exp(-time / 2), all = 1e-5f, changed = 0;
            foreach (var l in lamps.Near)
            {
                if (l == null) continue; int id = l.GetInstanceID(); if (!_lamps.TryGetValue(id, out var mine)) _lamps[id] = mine = new Lamp { Seen = -9 };
                float now = l.isActiveAndEnabled && l.intensity > 0 ? Bright(l.color.linear) * Mathf.GammaToLinearSpace(l.intensity) : 0, was = Mathf.Max(mine.High, now), left = Left(mine, now, ease);
                float far = (l.transform.position - eye).magnitude / Mathf.Max(l.range, 0.1f); if (far > 2) continue; float weight = 1 / (1 + 12 * far * far); all += was * weight; changed += left * weight;
            }
            // Sun, moon and sky, as much as gets down to the camera.
            var fade = lamps.SunFade; float deep = Mathf.Max(0, fade.w - eye.y), lets = Mathf.Exp(-deep * Mathf.Min(fade.x, Mathf.Min(fade.y, fade.z))); float day = Bright(lamps.SunColor) + Bright((Vector4)(Color)Heavens.Average) * 3 * Settings.Now(Settings.OpenWater, lamps.Night);
            float dayWas = Mathf.Max(_day.High, day), dayLeft = Left(_day, day, ease); all += dayWas * lets; changed += dayLeft * lets;
            // The first frame of a change is one frame late for things that glow, and the light cache hands on what it knew, so a change is felt a little longer than it lasts.
            float share = Mathf.Clamp01(changed / all); _rate = Mathf.Max(share, _rate * Mathf.Pow(0.6f, time * 60)); _recent = Mathf.Min(1, _recent * Mathf.Exp(-time / 0.3f) + share); if (_recent > 0.1f) _until = Time.unscaledTime + 3;
            _react = Mathf.SmoothStep(0, 1, (_recent - 0.08f) / 0.2f) * Mathf.Min(1, Settings.QuickLight);
            if (share > 0.08f) { _size = Mathf.Max(share, _since > 60 ? 0 : _size); _since = 0; } else if ((_since += 1) > 500) _size = 0;
            if (_lamps.Count > 500) { _gone.Clear(); foreach (var l in _lamps) if (l.Value.Seen < _tick - 600) _gone.Add(l.Key); foreach (int id in _gone) _lamps.Remove(id); }
        }
    }
}
