using UnityEngine;

namespace Photic
{
    /// Lightning for stormy skies: every now and then a flash far out, a few strokes long, that lights up the clouds around it, mostly with a bolt down to the sea.
    /// The setting can switch it off: flashing pictures are not for everyone.
    public static class Lightning
    {
        public static float? Hold; // for tests: this bright, all the time, and never at random
        public static float Bright { get; private set; }
        public static Vector3 From { get; private set; } = Vector3.forward; internal static float Far => _far;
        private static float _start = -100, _next = -1, _far = 3, _seed; private static bool _bolt; private static readonly float[] _strokes = new float[4], _power = new float[4];
        private static readonly int Bolt = Shader.PropertyToID("_Bolt"), BoltAt = Shader.PropertyToID("_BoltAt"), Strike = Shader.PropertyToID("_Strike"), StrikeFrom = Shader.PropertyToID("_StrikeFrom");

        /// clouds: how much of the sky they cover. A clear sky has no lightning.
        internal static void Tick(float clouds, float cloudBase)
        {
            float often = Hold.HasValue ? 1 : clouds < 0.4f ? 0 : Weather.Lightning, now = Time.time;
            if (often <= 0) { _next = -1; Off(); return; }
            if (_next < 0 || _next > now + 60 / often) _next = now + Random.Range(1, 8) / often;
            if (Hold.HasValue ? _start < 0 : now >= _next) { Begin(now); _next = now + (Random.value < 0.25f ? Random.Range(0.6f, 2) : Random.Range(3, 14) / often); }
            float b = 0, age = now - _start; for (int i = 0; i < _strokes.Length; i++) if (age >= _strokes[i]) b += _power[i] * Mathf.Exp(-(age - _strokes[i]) / 0.07f);
            if (Hold.HasValue) { b = Hold.Value; _bolt = true; }
            Bright = b < 0.004f ? 0 : b; if (Bright == 0) { Off(); return; }
            float near = Mathf.Clamp(3 / _far, 0.5f, 1.6f); var c = new Vector4(0.62f, 0.72f, 1) * (Bright * near);
            Shader.SetGlobalVector(Bolt, new Vector4(From.x, From.z, _seed, _bolt ? Bright : 0)); Shader.SetGlobalVector(BoltAt, new Vector4(_far, cloudBase, Settings.BoltBright, 0)); Shader.SetGlobalVector(Strike, c * 0.5f);
            Shader.SetGlobalVector(StrikeFrom, new Vector3(From.x, cloudBase * 1.6f / _far, From.z).normalized);
        }
        /// A flash with a bolt right now, in this direction and this many kilometres away; for scripted scenes. Its strokes are the usual ones.
        public static void Cue(Vector3 way, float far) { Begin(Time.time); From = new Vector3(way.x, 0, way.z).normalized; _far = Mathf.Clamp(far, 1.6f, 6); _bolt = true; _next = Time.time + 60; }
        private static void Begin(float now)
        {
            _start = now; float a = Random.value * 2 * Mathf.PI; From = new Vector3(Mathf.Sin(a), 0, Mathf.Cos(a)); _far = Random.Range(1.6f, 6); _seed = Random.value * 100; _bolt = Random.value < 0.6f; float t = 0;
            for (int i = 0; i < _strokes.Length; i++) { _strokes[i] = t; _power[i] = i == 0 ? 1 : Random.value < 0.6f ? Random.Range(0.3f, 0.9f) : 0; t += Random.Range(0.05f, 0.16f); }
        }
        /// For the clouds: colour of the light inside them.
        internal static Color Glow => new Color(0.62f, 0.72f, 1) * (Bright * 1.6f);
        internal static void Off() { Bright = 0; Shader.SetGlobalVector(Bolt, Vector4.zero); Shader.SetGlobalVector(Strike, Vector4.zero); }
        public static void Aim(Vector3 way) { From = way; _far = 2.5f; _seed = 7; _start = Time.time; } // for tests
    }
}
