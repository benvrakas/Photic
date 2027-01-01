using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// Dust that moves with the water: a box of flowing water around the player on the card (native/PhoticNative/silt.hlsl). Whatever swims stirs it up, drags it along and leaves it swirling, so that a cave fills up.
    /// This hands over what moves, and how loose the ground is. KickedUp.cs keeps its simple clouds for what happens outside the box, and for everything when this is switched off.
    public static class Silt
    {
        private const int Most = 16; private const float Cell = 0.5f; private static readonly Vector3 Half = new Vector3(20, 20, 20);
        private struct Mover { public Vector3 At, Speed; public float Size, Loose, Thrown, Rank; }
        private static readonly List<Mover> _movers = new List<Mover>(), _thrown = new List<Mover>(); private static readonly Dictionary<Component, Vector3> _was = new Dictionary<Component, Vector3>();
        private static Vector3 _playerWas, _way, _eye; private static bool _known; private static int _frame = -1;
        private static readonly AccessTools.FieldRef<Exosuit, bool> JetsOn = AccessTools.FieldRefAccess<Exosuit, bool>("_jetsActive"), JetsBetter = AccessTools.FieldRefAccess<Exosuit, bool>("jumpJetsUpgraded"); private static readonly AccessTools.FieldRef<Exosuit, float> JetsPower = AccessTools.FieldRefAccess<Exosuit, float>("thrustPower");
        private static float _stir; // 1 while something swims, then less: water that was stirred up comes to rest, or its eddies would thin a cloud out within seconds
        internal static bool On => Settings.Silt.On && Settings.Kick > 0 && Settings.FogOn.On; public static string State => $"{_movers.Count} things stir the water, fastest {_top:0.0} m/s; diver {_way.magnitude:0.0} m/s{_why}"; private static float _top; private static string _why = "";
        /// Tests: 1 = it rests, 2 = it never does.
        public static int Force; public static bool Rests => _rested; public static float InBox => EffectLight.AllSilt;
        // Where dust was stirred up, and when. Far from all of these the card has nothing to do but to keep the ground up to date.
        private struct Spot { public Vector3 At; public float When; } private static readonly List<Spot> _spots = new List<Spot>(); private static bool _rested; private static int _turn; private static float _empty;
        private static void Mark(Vector3 at) { for (int i = 0; i < _spots.Count; i++) if ((_spots[i].At - at).sqrMagnitude < 64) { _spots[i] = new Spot { At = _spots[i].At, When = Time.time }; return; } if (_spots.Count > 200) _spots.RemoveAt(0); _spots.Add(new Spot { At = at, When = Time.time }); }
        private static bool Rest(Vector3 eye, float dt)
        {
            if (Force > 0) return Force == 1; if (dt <= 0) return _rested;
            // Two of last frame's movers per frame: is there ground that they reach? The player also stirs what lies on wrecks and trunks; vehicles would find their own hulls there.
            for (int k = 0; k < 2 && _movers.Count > 0; k++) { int i = k == 0 ? 0 : ++_turn % _movers.Count; var m = _movers[i]; if (m.Thrown > 0 || Physics.CheckSphere(m.At, m.Size * 3.8f + 0.5f, m.Rank == 100 ? 1 << LayerID.TerrainCollider | 1 : 1 << LayerID.TerrainCollider, QueryTriggerInteraction.Ignore)) Mark(m.At); }
            foreach (var t in _thrown) Mark(t.At);
            // Hardly anything left in the box: what was stirred up here has settled.
            _empty = !_rested && EffectLight.AllSilt < 8 ? _empty + dt : 0; if (_empty > 5) _spots.RemoveAll(s => (s.At - eye).sqrMagnitude < 15 * 15 && Time.time - s.When > 5);
            _spots.RemoveAll(s => Time.time - s.When > 1200 || s.When > Time.time); foreach (var s in _spots) if ((s.At - eye).sqrMagnitude < 45 * 45) return false; return true;
        }
        /// Switched on, and the water is being drawn by us.
        internal static bool Works => On && _frame >= Time.frameCount - 5;
        /// Whether something there belongs to the moving water and not to the simple clouds.
        internal static bool Takes(Vector3 at) { if (!Works) return false; var d = at - _eye; return Mathf.Abs(d.x) < Half.x - 2 && Mathf.Abs(d.y) < Half.y - 1.5f && Mathf.Abs(d.z) < Half.z - 2; }
        /// A puff of dust from something that hits the ground. mass as in KickedUp.Add.
        internal static void Throw(Vector3 at, float size, float mass, Vector3 speed) { if (_thrown.Count < 8) _thrown.Add(new Mover { At = at, Speed = speed, Size = Mathf.Max(0.6f, size * 0.7f), Loose = 1, Thrown = mass / (size * size * size * 0.8f), Rank = 1000 }); }

        /// Silt that is simply there from now on, whirled up by something. much: light it takes per metre in the middle.
        internal static void Puff(Vector3 at, float wide, float much, Vector3 speed) { if (_thrown.Count < 8) _thrown.Add(new Mover { At = at, Speed = speed, Size = wide, Loose = 1, Thrown = much, Rank = 1000 }); }

        /// Water that is pushed for a moment: a dive into the sand, a heavy foot. What it raises is up to the ground, like the wake of whatever swims.
        internal static void Jolt(Vector3 at, Vector3 speed, float size, float loose, float seconds) { if (_jolts.Count >= 8) _jolts.RemoveAt(0); _jolts.Add((new Mover { At = at, Speed = speed, Size = size, Loose = loose, Rank = 500 }, Time.time + seconds)); Mark(at); }
        private static readonly List<(Mover it, float until)> _jolts = new List<(Mover, float)>();

        private static float _owed; // seconds that the next step makes up for, when only every second frame has one
        internal static unsafe void Fill(ref NativeRays.Volume v, Vector3 eye)
        {
            _eye = eye; float dt = Time.deltaTime + _owed; _owed = 0; if (Settings.WaterRate.On && (Time.frameCount & 1) != 0) { _owed = dt; dt = 0; } bool on = On && (Player.main == null || !Player.main.precursorOutOfWater); /* one walks in the dry here, though the map says water. The steps of the player stirred up silt in the air */ fixed (int* box = v.Silt) fixed (float* step = v.SiltStep) fixed (float* to = v.Movers)
            {
                for (int i = 0; i < Most * 12; i++) to[i] = 0; to[9] = Settings.SiltGround; to[10] = Settings.SiltBillows; to[11] = Settings.SiltFine; /* free places in the first of them */ for (int i = 0; i < 8; i++) { box[i] = 0; step[i] = 0; }
                v.NewSediment = IntPtr.Zero; v.SiltLook = new Vector4(3 / Mathf.Max(0.5f, Settings.SiltSight), 0, 0, Mathf.Max(0.05f, Settings.SiltThick)); if (!on) { _known = false; _movers.Clear(); _was.Clear(); _thrown.Clear(); _jolts.Clear(); _spots.Clear(); _empty = 0; _frame = -1; return; }
                box[0] = Mathf.FloorToInt(eye.x / Cell) - 40; box[1] = Mathf.FloorToInt(eye.y / Cell) - 40; box[2] = Mathf.FloorToInt(eye.z / Cell) - 40; box[3] = 1; _frame = Time.frameCount;
                float life = Mathf.Max(5, Settings.KickTime); step[0] = Mathf.Min(dt, 0.05f); step[1] = 0.6f * Settings.Kick; Sediment.Fill(ref v, eye); step[2] = life * 10; step[3] = life * 1.6f; _stir = Mathf.Max(_stir * Mathf.Exp(-dt / 6), Mathf.Clamp01(_top / 2 - 0.4f)); float calm = Mathf.Lerp(0.3f, 1, _stir); step[4] = Settings.SiltSwirl * calm; step[5] = Mathf.Repeat(Time.time, 3600); step[6] = Settings.SiltRise * calm; step[7] = KickedUp.Endless ? 1 + Settings.SiltWisps : -Settings.SiltWisps; bool rest = Rest(eye, dt); box[3] = rest ? 3 : _rested ? 9 : 1; if (dt > 0) _rested = rest;
                _movers.Clear(); _top = 0; if (dt <= 0) return; // Rest has looked at those of the last frame
                var p = Player.main; if (p != null)
                {
                    var at = p.transform.position; var way = (at - _playerWas) / dt; bool jumped = !_known || way.sqrMagnitude > 40 * 40; _playerWas = at; _known = true; _way = jumped ? Vector3.zero : Vector3.Lerp(way, _way, Mathf.Exp(-dt * 12));
                    _why = p.GetVehicle() != null ? ", in a vehicle" : p.IsInside() ? ", indoors" : !p.IsUnderwaterForSwimming() ? ", not swimming" : jumped ? ", jumped" : "";
                    if (p.GetVehicle() == null && !p.IsInside() && p.IsUnderwaterForSwimming() && _way.sqrMagnitude > 1) _movers.Add(new Mover { At = at, Speed = _way, Size = 1.1f, Loose = 1, Rank = 100 });
                }
                foreach (var m in KickedUp.Movers)
                {
                    if (m == null) continue; var now = m.transform.position; bool seen = _was.TryGetValue(m, out var was); _was[m] = now; if (!seen || !Takes(now)) continue; var way = (now - was) / dt; float speed = way.magnitude; bool walks = false; if (speed > 60) continue;
                    if (m is Exosuit suit)
                    {
                        // Its jets blast straight down. Water spreads out where they hit the ground, and takes the dust with it.
                        if (Physics.Raycast(now + Vector3.up, Vector3.down, out var hit, 11, 1 << LayerID.TerrainCollider, QueryTriggerInteraction.Ignore))
                        {
                            float high = Mathf.Max(0, hit.distance - 1); walks = high < 0.6f;
                            if (Settings.SiltJets > 0 && JetsOn(suit) && JetsPower(suit) > 0 && now.y < Ocean.GetOceanLevel()) { float jet = (JetsBetter(suit) ? 11 : 9) * Settings.SiltJets / (1 + high * 0.22f); _movers.Add(new Mover { At = hit.point + Vector3.up * 0.8f, Speed = Vector3.down * Mathf.Min(jet, 14), Size = 1.4f + high * 0.12f, Loose = 1, Rank = 90 }); }
                        }
                    }
                    if (speed < 0.7f) continue;
                    if (m is Creature)
                    {
                        var b = KickedUp.Of(m); float reach = b.Wide; if (b.High > 3 + reach * 2.5f) continue; var push = Vector3.ClampMagnitude(way, 12) * b.Push; if (push.sqrMagnitude < 0.5f) continue;
                        _movers.Add(new Mover { At = b.Buried ? now + Vector3.up * 0.8f : now, Speed = push, Size = reach, Loose = b.Loosens, Rank = reach * push.magnitude / (3 + (now - eye).magnitude) }); continue;
                    }
                    float size = m is SubControl ? 5 : walks ? 2.3f : 1.9f, loose = walks ? 1.5f : 1; // heavy feet
                    _movers.Add(new Mover { At = m is Exosuit ? now + Vector3.up : now, Speed = Vector3.ClampMagnitude(way, 12), Size = size, Loose = loose, Rank = size * speed / (3 + (now - eye).magnitude) });
                }
                if (_was.Count > 300) _was.Clear();
                _movers.AddRange(_thrown); _thrown.Clear(); _jolts.RemoveAll(j => j.until < Time.time || j.until > Time.time + 5); foreach (var j in _jolts) _movers.Add(j.it); if (_movers.Count > Most) _movers.Sort((a, b) => b.Rank.CompareTo(a.Rank));
                for (int i = 0; i < _movers.Count && i < Most; i++)
                {
                    var m = _movers[i]; float* t = to + i * 12; _top = Mathf.Max(_top, m.Speed.magnitude); t[0] = m.At.x; t[1] = m.At.y; t[2] = m.At.z; t[3] = m.Size; t[4] = m.Speed.x; t[5] = m.Speed.y; t[6] = m.Speed.z; t[7] = m.Loose; t[8] = m.Thrown;
                }
            }
        }
    }
}
