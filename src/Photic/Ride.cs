using UnityEngine;

namespace Photic
{
    /// How the vehicle one steers moves, as water on glass feels it: on its window (WetWindow.cs) and on the mask of who sits in it (MaskWater.cs).
    internal static class Ride
    {
        internal static Transform Craft; internal static Quaternion Look = Quaternion.identity; // which way it faces; the directions below are its own
        internal static Vector3 Pull, Turning, Speed; // the weight of things in it, without what it falls or speeds up itself, 1 = at rest; degrees a second; metres a second
        private static Vector3 _at; private static int _frame = -9; private static bool _first;
        /// Once in every picture, whoever asks first.
        internal static void Tick()
        {
            if (_frame == Time.frameCount) return; bool goes = _frame == Time.frameCount - 1; _frame = Time.frameCount; var p = Player.main; Transform craft = null; var look = Quaternion.identity;
            if (p != null && p.GetVehicle() != null) { craft = p.GetVehicle().transform; look = craft.rotation; } else if (p != null && p.GetMode() == Player.Mode.Piloting && p.GetCurrentSub() != null && p.GetCurrentSub().subAxis != null) { craft = p.GetCurrentSub().transform; look = p.GetCurrentSub().subAxis.rotation; }
            if (craft == null) { Craft = null; return; }
            if (craft != Craft || !goes) { Craft = craft; Look = look; _at = craft.position; Pull = Quaternion.Inverse(look) * Vector3.down; Turning = Speed = Vector3.zero; _first = true; return; }
            float dt = Mathf.Min(Time.deltaTime, 0.05f); if (dt <= 0) return; float soft = 1 - Mathf.Exp(-dt / 0.12f); var speed = (craft.position - _at) / Time.deltaTime; if (speed.sqrMagnitude > 60 * 60) speed = Speed;
            var before = Speed; Speed = _first ? speed : Vector3.Lerp(Speed, speed, soft); var gains = _first ? Vector3.zero : (Speed - before) / dt; _first = false;
            Pull = Vector3.Lerp(Pull, Quaternion.Inverse(look) * Vector3.ClampMagnitude(Vector3.down - gains / 9.81f, 2.5f), soft);
            var turn = Quaternion.Inverse(Look) * look; turn.ToAngleAxis(out float by, out var axis); if (by > 180) by -= 360; if (Mathf.Abs(by) > 40 || float.IsNaN(axis.x) || float.IsInfinity(axis.x)) by = 0;
            Turning = Vector3.Lerp(Turning, axis * (by / Time.deltaTime), 1 - Mathf.Exp(-dt / 0.05f)); _at = craft.position; Look = look;
        }
    }
}
