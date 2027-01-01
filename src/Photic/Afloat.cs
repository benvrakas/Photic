using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace Photic
{
    /// Boats, the lifepod, loose things and swimmers move with our waves. The game does the floating itself: every loose thing has a water level of its own
    /// (WorldForces.waterDepth), so all it takes is to put that at the wave below it. Nothing here is saved, and at 0 everything is as in the game.
    public static class Afloat
    {
        private class Thing { public WorldForces Forces; public float Wide, Set, Weight, Before, Speed; public bool Rode; public int Slot, Since; public bool Told; public Vector3 Up = Vector3.up; }
        private const int First = 2, Most = 29;   // slots of Sea.Ask; 0 is the camera, 1 is for tests, the last one is Splashdown's, 32 the camera's again, 33 WetWindow's
        private static readonly AccessTools.FieldRef<WorldForcesManager, List<WorldForces>> All = AccessTools.FieldRefAccess<WorldForcesManager, List<WorldForces>>("m_AllForces");
        private static readonly Dictionary<WorldForces, Thing> _things = new Dictionary<WorldForces, Thing>(); private static readonly Dictionary<Rigidbody, Thing> _bodies = new Dictionary<Rigidbody, Thing>();
        private static readonly List<Thing> _found = new List<Thing>(); private static readonly bool[] _taken = new bool[First + Most];
        private static float _looked = -1, _carried; private static LensWaterController _lens;

        private static float Amount => Sea.Working && Settings.FloatOn.On ? Settings.Float : 0;
        /// How many things follow the waves now, and for tests: how high one of them has its water.
        public static int Count => _things.Count;
        public static bool Follows(WorldForces f, out float level) { bool ok = _things.TryGetValue(f, out var t) && t.Told; level = ok ? t.Set : 0; return ok; }

        internal static void Install(Harmony h)
        {
            var player = new HarmonyMethod(typeof(Afloat), nameof(AskForPlayer)); var thing = new HarmonyMethod(typeof(Afloat), nameof(AskForThing));
            foreach (var m in new[] { "UpdateIsUnderwater", "GetWaterLevel" }) h.Patch(AccessTools.Method(typeof(Player), m), transpiler: player);
            foreach (var m in new[] { "ApplyPhysicsMove", "Update" }) h.Patch(AccessTools.Method(typeof(Vehicle), m), transpiler: thing);
            h.Patch(AccessTools.Method(typeof(Constructor), "Update"), transpiler: thing);
            h.Patch(AccessTools.Method(typeof(Stabilizer), nameof(Stabilizer.FixedUpdate)), postfix: new HarmonyMethod(typeof(Afloat), nameof(Tilt)));
            h.Patch(AccessTools.Method(typeof(WorldForcesManager), "FixedUpdate"), postfix: new HarmonyMethod(typeof(Afloat), nameof(Ride)));
            h.Patch(AccessTools.Method(typeof(UnderwaterMotor), nameof(UnderwaterMotor.UpdateMove)), prefix: new HarmonyMethod(typeof(Afloat), nameof(PutDown)), postfix: new HarmonyMethod(typeof(Afloat), nameof(Carry)));
            h.Patch(AccessTools.Method(typeof(GroundMotor), nameof(GroundMotor.UpdateMove)), prefix: new HarmonyMethod(typeof(Afloat), nameof(StepUp)), postfix: new HarmonyMethod(typeof(Afloat), nameof(OntoFloor)));
            h.Patch(AccessTools.Method(typeof(MainCameraControl), "OnUpdate"), postfix: new HarmonyMethod(typeof(Afloat), nameof(EyePlaced)));
        }
        /// Places in the game's code where the sea's level was found and replaced. Must be 5.
        public static int Replaced => _replaced.Count; private static readonly HashSet<MethodBase> _replaced = new HashSet<MethodBase>(); // one in each method; they are gone through again whenever somebody else patches one
        private static readonly MethodInfo Level = AccessTools.Method(typeof(Ocean), nameof(Ocean.GetOceanLevel));
        private static IEnumerable<CodeInstruction> AskForPlayer(IEnumerable<CodeInstruction> code, MethodBase original)
        {
            string ask = original.Name == "UpdateIsUnderwater" ? nameof(LevelForHead) : nameof(PlayerLevel);
            foreach (var c in code) { if (c.Calls(Level)) { c.operand = AccessTools.Method(typeof(Afloat), ask); _replaced.Add(original); } yield return c; }
        }
        private static IEnumerable<CodeInstruction> AskForThing(IEnumerable<CodeInstruction> code, MethodBase original)
        {
            foreach (var c in code)
            {
                if (!c.Calls(Level)) { yield return c; continue; }
                _replaced.Add(original); var self = new CodeInstruction(OpCodes.Ldarg_0); self.labels.AddRange(c.labels); c.labels.Clear(); yield return self;
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Afloat), nameof(LevelFor)));
            }
        }
        /// Height of the water where the player is.
        public static float PlayerLevel() => Ocean.GetOceanLevel() + Sea.Here * Amount;
        /// The height by which the game decides whether the head is under water. Swimmers change that, waves don't: with every crest over the head the game would stop the breath, change the way of moving and halve the speed upwards.
        private static float LevelForHead()
        {
            float level = PlayerLevel(); if (!Lately(_headAt) || Player.main == null) return level; float y = Player.main.transform.position.y;
            if (_floats) return Mathf.Clamp(level, y - (Stands(Player.main.playerController, y - level) ? 0.7f : 0.09f), y - 0.01f); // nor is a trough that falls away below them a fall through the air, out of which they would plunge
            return _glides && y < level + Trough ? Mathf.Max(level, y + 0.01f) : level;
        }
        // More than 0.1 m above the water the game looks for ground below a swimmer, to let them stand up. Its ray starts above their own body and hits that, so in a trough they fell. This is the same ray without the body; without ground the game isn't let look.
        private static bool Stands(PlayerController c, float above) => c.activeController.grounded || above > 0.1f && Physics.Raycast(c.transform.position, Vector3.down, above - 0.1f + c.standheight * 0.5f, ~(1 << LayerID.Player | 1 << 2), QueryTriggerInteraction.Ignore);
        private static float LevelFor(Component c)
        {
            var f = c is Vehicle v ? v.worldForces : c is Constructor b ? b.worldForces : null;
            return f != null && _things.TryGetValue(f, out var t) && t.Told ? t.Set : Ocean.GetOceanLevel();
        }

        internal static void Tick()
        {
            float amount = Amount, sea = Ocean.GetOceanLevel(); var cam = Watch.Camera;
            if (amount <= 0 || cam == null) { if (_things.Count > 0) { foreach (var t in _things.Values) Drop(t, sea); _things.Clear(); _bodies.Clear(); } Lens(sea); return; }
            if (Time.unscaledTime - _looked > 0.3f || Time.unscaledTime < _looked) { _looked = Time.unscaledTime; Look(cam.transform.position, sea); }
            foreach (var t in _things.Values)
            {
                if (t.Forces == null) continue;
                Sea.Ask(t.Slot, t.Forces.transform.position, t.Wide);
                if (Time.frameCount - t.Since < 12 || !Sea.Told(t.Slot, out var w)) continue; // the first answers can still be for who had the slot before
                // Something else gave it a water level: it is in one of the alien pools.
                if (Mathf.Abs(t.Forces.waterDepth - (t.Told ? t.Set : sea)) > 0.001f) { t.Told = false; t.Weight = 0; continue; }
                t.Told = true; t.Weight = Mathf.MoveTowards(t.Weight, amount, Time.deltaTime); // from still water to the wave in a second, or a boat would jump
                t.Set = t.Forces.waterDepth = sea + w.x * t.Weight; t.Up = new Vector3(-w.y * t.Weight, 1, -w.z * t.Weight).normalized;
            }
            Lens(PlayerLevel());
        }
        private static void Lens(float level) { if (_lens == null && Watch.Camera != null) _lens = Watch.Camera.GetComponent<LensWaterController>(); if (_lens != null) _lens.waterLevel = level; }
        private static void Drop(Thing t, float sea) { _taken[t.Slot] = false; if (t.Forces != null && t.Told && Mathf.Abs(t.Forces.waterDepth - t.Set) < 0.001f) t.Forces.waterDepth = sea; }

        // The nearest things at the surface, big ones first.
        private static readonly List<KeyValuePair<float, WorldForces>> _near = new List<KeyValuePair<float, WorldForces>>(); private static readonly HashSet<WorldForces> _keep = new HashSet<WorldForces>();
        private static void Look(Vector3 eye, float sea)
        {
            _near.Clear(); _keep.Clear(); _found.Clear(); float reach = 2 + Weather.Waves * 1.5f;
            foreach (var f in All(WorldForcesManager.Instance))
            {
                if (f == null || f.useRigidbody == null || f.useRigidbody.isKinematic || f.aboveWaterOverride) continue; var at = f.transform.position; if (Mathf.Abs(at.y - sea) > reach) continue;
                if (!_things.ContainsKey(f) && Mathf.Abs(f.waterDepth - sea) > 0.001f) continue;
                float far = (at - eye).sqrMagnitude; if (far > 80 * 80) continue; _near.Add(new KeyValuePair<float, WorldForces>(far / Mathf.Max(f.useRigidbody.mass, 1), f));
            }
            _near.Sort((a, b) => a.Key.CompareTo(b.Key)); for (int i = 0; i < _near.Count && i < Most; i++) _keep.Add(_near[i].Value);
            foreach (var t in _things.Values) if (t.Forces == null || !_keep.Contains(t.Forces)) _found.Add(t);
            foreach (var t in _found) { Drop(t, sea); _things.Remove(t.Forces); }
            foreach (var f in _keep)
            {
                if (_things.ContainsKey(f)) continue; int slot = First; while (slot < _taken.Length && _taken[slot]) slot++; if (slot == _taken.Length) break;
                _taken[slot] = true; _things[f] = new Thing { Forces = f, Slot = slot, Since = Time.frameCount, Wide = Size(f.useRigidbody) };
            }
            _bodies.Clear(); foreach (var t in _things.Values) if (t.Forces != null && t.Forces.useRigidbody != null) _bodies[t.Forces.useRigidbody] = t;
        }
        // Waves smaller than the thing itself don't lift it.
        private static float Size(Rigidbody body)
        {
            bool any = false; var all = new Bounds(); foreach (var c in body.GetComponentsInChildren<Collider>()) if (c.enabled && !c.isTrigger) { if (any) all.Encapsulate(c.bounds); else all = c.bounds; any = true; }
            return any ? Mathf.Clamp(Mathf.Max(all.size.x, all.size.z) * 0.7f, 0.3f, 40) : 1;
        }

        // What keeps boats upright pulls them square to the wave instead, less so the deeper they are.
        private static void Tilt(Stabilizer __instance)
        {
            var b = __instance.body; if (_bodies.Count == 0 || b == null || b.isKinematic || !__instance.stabilizerEnabled || !_bodies.TryGetValue(b, out var t) || !t.Told || t.Forces == null) return;
            float at = Mathf.Clamp01(1 - (t.Set - b.position.y - 0.5f) / 2); if (at <= 0) return; var force = (t.Up - Vector3.up) * (__instance.uprightAccelerationStiffness * at);
            b.AddForceAtPosition(force, b.position + b.transform.up, ForceMode.Acceleration); b.AddForceAtPosition(-force, b.position - b.transform.up, ForceMode.Acceleration);
        }
        // What hovers in the water, such as a Seamoth, has nothing that pushes it up. The water around it takes it along: it gets the water's own speed, on top of its own.
        // By speed and not by place, or the game could not smooth it between two steps of its physics.
        private static float Smooth(float speed, float moved, float dt) => Mathf.Lerp(speed, Mathf.Clamp(moved / dt, -4, 4), 1 - Mathf.Exp(-dt / 0.08f)); // the height comes in once per picture, not once per step
        private static float Less(float deep) => Mathf.Exp(-Mathf.Max(0, deep) / 1.5f); // real water moves less with depth as well
        // Not for the player, whom the game counts among the loose things as well: Carry does that, and both together lifted twice.
        private static void Ride()
        {
            float dt = Time.fixedDeltaTime;
            foreach (var t in _things.Values)
            {
                if (t.Forces == null || !t.Told) { t.Rode = false; continue; } float moved = t.Set - t.Before; bool fresh = t.Rode; t.Before = t.Set; t.Rode = true;
                var b = t.Forces.useRigidbody; if (!fresh || b == null || b.isKinematic || Mathf.Abs(t.Forces.underwaterGravity) > 0.2f || Player.main != null && b == Player.main.rigidBody) { t.Speed = 0; continue; }
                float deep = t.Set - b.position.y, was = t.Speed; t.Speed = deep > -0.5f ? Smooth(was, moved, dt) : 0;
                b.AddForce(Vector3.up * ((t.Speed - was + was * b.drag * dt) * Less(deep)), ForceMode.VelocityChange); // its drag is against the water, which moves along
            }
        }
        // Who stands on something that floats. The game asks the physics for the floor, and there it moves only every tenth of a second, while the picture shows it moving smoothly in between: the player was left behind and lifted again with every step.
        // So the eye and the hands are put where they would be on the floor in the picture. The player's own body stays where the game has it: moving that made its controller jump by the 8 cm of its skin. Sideways and in turning the game follows the picture by itself.
        private static float _raise, _in; private static int _when = -9; private static Transform _under; private static Rigidbody _floor;
        // The same holds for the body: the game's motor only presses it down. A floor that rises comes up into the gap its controller keeps (8 cm) and stays there, while one that sinks takes the body along at once. Walking hides that, for the controller then lifts itself over steps and lands anew in every picture. So whoever stands is lifted by what the floor has risen, and lands anew too.
        private static Vector3 _held; private static bool _stands; private static float _stepped = -1; private const float Clear = 0.005f; // above the gap, so that the way down ends on the floor and not in it
        private static Vector3 Foot(GroundMotor m) => m.transform.position + Vector3.up * (m.controller.center.y - m.controller.height * 0.5f);
        private static void StepUp(GroundMotor __instance)
        {
            var m = __instance; if (!_stands || _floor == null || !m.grounded || Time.fixedTime == _stepped || Wanted(m) != Vector3.zero) return; _stepped = Time.fixedTime;
            float up = (_floor.position + _floor.rotation * _held).y - Foot(m).y + Clear; if (up > 0 && up < 0.5f && m.controller.enabled) m.controller.Move(Vector3.up * up);
        }
        private static readonly AccessTools.FieldRef<PlayerMotor, bool> InWater = AccessTools.FieldRefAccess<PlayerMotor, bool>("underWater");
        /// The game has just placed the eye anew.
        private static void EyePlaced() { _in = 0; if (Time.frameCount - _when > 1) _raise = 0; LiftEye(); }
        // Works whichever of the two comes first in a picture, the eye or the motor.
        private static void LiftEye()
        {
            var c = MainCameraControl.main; if (c == null || _raise == _in) return; var by = Vector3.up * (_raise - _in); _in = _raise; c.transform.position += by; if (c.viewModel != null) c.viewModel.transform.position += by;
        }
        private static void OntoFloor(GroundMotor __instance)
        {
            var m = __instance; _when = Time.frameCount; _stands = false; if (Amount <= 0 || InWater(m)) { _raise = 0; LiftEye(); return; }
            var on = m.grounded ? m.movingPlatform.activePlatform : null; if (on != _under) { _under = on; _floor = on != null ? on.GetComponentInParent<Rigidbody>() : null; }
            if (_floor != null && !_floor.isKinematic && _floor.interpolation != RigidbodyInterpolation.None)
            {
                var foot = Foot(m); var seen = _floor.transform; _held = Quaternion.Inverse(_floor.rotation) * (foot - _floor.position); _stands = true; _raise = Mathf.Clamp((seen.position + seen.rotation * _held).y - foot.y, -0.5f, 0.5f);
            }
            else _raise = m.grounded ? 0 : _raise * Mathf.Exp(-Time.deltaTime / 0.1f); // a jump lets go softly
            LiftEye();
        }

        // Swimmers go up and down with the water. Their own motor works against still water, so it gets its speed without the wave, and the wave is added again after it.
        // The game takes a step of its physics only every tenth of a second, and the drag eats a quarter of all speed in each: Left is what remains of it, both for lifting and for taking off again.
        private static float Left(Rigidbody b) => Mathf.Max(0.1f, 1 - b.drag * Time.fixedDeltaTime);
        private static bool Lately(float at) => Time.time - at < Time.fixedDeltaTime * 2.5f && Time.time >= at; // within the last two steps, however many pictures there are between them
        private static void PutDown(UnderwaterMotor __instance) { _entered = __instance.transform.position.y; if (_carried != 0 && __instance.rb != null) __instance.rb.velocity -= Vector3.up * (_carried * Left(__instance.rb)); _carried = 0; }
        // Whoever has the head out of the water floats, until they want down: by the button, or by swimming where they look, from the angle on at which the game lets go of the surface too.
        // Swimmers in the game have no weight and nothing lifts them, so what a wave is ahead of them would add up. Floating, the head stays between these heights above the water; by themselves swimmers in the game get up to 0.52.
        private const float Low = 0.15f, High = 0.6f, Trough = 0.3f; // Trough: a running Seaglide needs water over the head, and is not stopped by a trough up to this deep
        private const float Fastest = 7, Washed = 2.5f; // m/s, and metres: steep crests in the roughest sea go up by more than a metre in a tenth of a second. They wash over the head for a moment
        private static bool _floats, _glides; private static float _headAt = -1, _steppedAt = -1, _entered, _lift;
        private static readonly AccessTools.FieldRef<PlayerMotor, Vector3> Wanted = AccessTools.FieldRefAccess<PlayerMotor, Vector3>("movementInputDirection");
        private static void Judge(UnderwaterMotor motor, Player p, float above)
        {
            var way = Wanted(motor); bool down = way.y < 0; way.y = 0; float aim = way.sqrMagnitude > 0 && motor.playerController.forwardReference != null ? (motor.playerController.forwardReference.rotation * way.normalized).y : 0;
            if (Settings.FloatBack.On && aim < 0 && motor.playerController.forwardReference.forward.y > 0) aim = 0; // backwards while looking up points down too: a dive in the game, unless the player switches that off
            _glides = p.motorMode == Player.MotorMode.Seaglide && way.sqrMagnitude > 0 && aim < 0.1f;
            bool climbed = motor.transform.position.y - _entered > 0.05f; // speeds act later: within its motor the game moves a swimmer only to put them onto something
            _floats = !down && aim >= -0.3f && !climbed && (_floats ? above > -Washed : above > (_glides ? Trough : 0) && above < 0.8f); _glides &= !_floats; _headAt = Time.time;
        }
        private static void Carry(UnderwaterMotor __instance, ref Vector3 __result)
        {
            var p = Player.main; var b = __instance.rb; float now = Sea.Here * Amount, y = __instance.transform.position.y, above = y - PlayerLevel(), dt = Time.fixedDeltaTime; bool fresh = Lately(_steppedAt); _steppedAt = Time.time;
            if (!fresh || p == null || Amount <= 0 || __instance.grounded || !p.IsUnderwaterForSwimming() || p.precursorOutOfWater || p.currentWaterPark != null || Mathf.Abs(p.GetWaterLevel() - PlayerLevel()) > 0.01f) { _lift = now * Less(-above); _floats = _glides = false; return; } // in a pool of its own
            Judge(__instance, p, above);
            // By height and not by speed: what a wave has lifted them is remembered and follows the wave, so it is gone when the wave is. Speeds added up to a slow sinking.
            float step = Mathf.Clamp((now * Less(Ocean.GetOceanLevel() + _lift - y) - _lift) * (1 - Mathf.Exp(-dt / 0.08f)), -Fastest * dt, Fastest * dt), rise = step / dt; _lift += step;
            // Who comes up fast doesn't leap out of the water: the game slows them only while a button is pressed.
            var own = b.velocity; if (_floats) { own.y = Mathf.Clamp(own.y, -Mathf.Max(0, above - Low) * 5, Mathf.Max(0, High - above) * 5); /* the lower end: looking down a little and swimming pulled the head under */ rise = Mathf.Clamp(rise + (Mathf.Clamp(above, Low, High) - above) * 5, -Fastest, Fastest); }
            _carried = rise / Left(b); b.velocity = own + Vector3.up * _carried; __result = b.velocity; // the camera bobs by this speed. Without the wave in it, it twitched by some millimetres at each step of the physics
        }
    }
}
