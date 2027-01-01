using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// TRIAL(T-125): the bank of cloud that hides both islands from afar (Bank in Heavens.compute, BankBefore in Air.hlsl), in place of the game's domes with a flat picture of a cloud.
    /// Painted by direction as seen from the eye, a sixteenth in each frame. Only a finished picture is shown, blended in over the one before.
    internal static class IslandCloud
    {
        /// Half its width; loss of light per metre inside. Land reaches up to 230 m from the middle.
        internal const float Wide = 350; private const float Loss = 0.05f;
        /// How far around the eye the air stays clear, so that nobody ever stands in it. It closes a little before the nearest end of the loaded ground, so rock comes out of the cloud, never out of an empty sky.
        internal static float Clear => Mathf.Min(ViewDistance.LandEdge * 0.77f, 560);
        private static readonly float[] Tall = { 150, 235 }; // land is 84 and 156 m high
        private const int Across = 512, Up = 192, Columns = 4, Rows = 2, Parts = 2 * Columns * Rows;

        private static ComputeShader _s; private static int _kernel; private static readonly RenderTexture[] _light = new RenderTexture[3], _way = new RenderTexture[3]; private static readonly Vector4[][] _maps = { new Vector4[4], new Vector4[4], new Vector4[4] };
        private static readonly Vector4[] _shown = new Vector4[8]; private static readonly float[] _there = new float[2]; private static int _old, _new, _work, _step = -1; private static float _drift; private static Vector3 _eye;

        internal static void Install() { foreach (var t in new[] { "_BankOld", "_BankNew", "_BankOldWay", "_BankNewWay" }) Shader.SetGlobalTexture(t, Texture2D.blackTexture); Shader.SetGlobalVectorArray("_BankMaps", _shown); } // an empty slot crashes the driver
        internal static void Forget() => _step = -1;

        private static RenderTexture Make(string name, RenderTextureFormat kind) { var t = new RenderTexture(Across, Up * 2, 0, kind, RenderTextureReadWrite.Linear) { name = "Photic cloud at the islands, " + name, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp }; t.Create(); return t; }

        /// islands: their middles; there: how much of each cloud there is, 0 to 1; amount: the player's slider; sky: light of a closed cover of cloud, w = how closed it is. Returns the share of the newer picture.
        internal static float Paint(CommandBuffer c, Vector3 eye, float sea, float drift, Vector3[] islands, float[] there, float amount, Vector4 sky)
        {
            if (_s == null)
            {
                _s = Plugin.Shader<ComputeShader>("Heavens.compute"); _kernel = _s.FindKernel("Bank"); for (int i = 0; i < 3; i++) { _light[i] = Make("light", RenderTextureFormat.ARGBHalf); _way[i] = Make("from where to where", RenderTextureFormat.RGHalf); }
            }
            bool jump = _step < 0 || (eye - _eye).sqrMagnitude > 60 * 60; if (jump) { _old = 0; _new = 1; _work = 2; _step = 0; }
            int count = jump ? Parts : Mathf.RoundToInt(Mathf.Lerp(1, 8, Heavens.Rush));
            for (int n = 0; n < count; n++)
            {
                if (_step == 0) Begin(eye, sea, drift, islands, there);
                int k = _step / (Columns * Rows), part = _step % (Columns * Rows); var a = _maps[_work][k * 2]; var b = _maps[_work][k * 2 + 1];
                if (a.w > 0)
                {
                    c.SetComputeVectorParam(_s, "_BankAt", new Vector4(islands[k].x, sea, islands[k].z, Loss * amount)); c.SetComputeVectorParam(_s, "_BankShape", new Vector4(Wide, Tall[k], _there[k], _drift)); c.SetComputeVectorParam(_s, "_BankEye", new Vector4(a.x, a.y + sea, a.z, Clear));
                    c.SetComputeVectorParam(_s, "_BankView", new Vector4(b.x, b.y, a.w, b.z)); c.SetComputeVectorParam(_s, "_BankPart", new Vector4(b.w, part % Columns * (Across / Columns), part / Columns * (Up / Rows))); c.SetComputeVectorParam(_s, "_BankSize", new Vector4(Across, Up, 0, k * Up)); c.SetComputeVectorParam(_s, "_BankSky", sky);
                    c.SetComputeTextureParam(_s, _kernel, "_Out", _light[_work]); c.SetComputeTextureParam(_s, _kernel, "_OutWay", _way[_work]); c.DispatchCompute(_s, _kernel, Across / Columns / 8, Up / Rows / 8, 1);
                }
                if (++_step == Parts) { _step = 0; int free = _old; _old = _new; _new = _work; _work = free; }
            }
            if (jump) { _old = _new; _work = (_new + 1) % 3; }
            for (int k = 0; k < 2; k++) for (int i = 0; i < 2; i++) { _shown[k * 4 + i] = _maps[_old][k * 2 + i]; _shown[k * 4 + 2 + i] = _maps[_new][k * 2 + i]; }
            c.SetGlobalVectorArray("_BankMaps", _shown); c.SetGlobalTexture("_BankOld", _light[_old]); c.SetGlobalTexture("_BankNew", _light[_new]); c.SetGlobalTexture("_BankOldWay", _way[_old]); c.SetGlobalTexture("_BankNewWay", _way[_new]);
            return jump ? 1 : _step / (float)Parts;
        }
        // What the next picture is made for stays the same until it is done.
        private static void Begin(Vector3 eye, float sea, float drift, Vector3[] islands, float[] there)
        {
            _eye = eye; _drift = drift; float high = Mathf.Max(eye.y - sea, 0.3f);
            for (int k = 0; k < 2; k++)
            {
                _there[k] = there[k]; var to = new Vector2(islands[k].x - eye.x, islands[k].z - eye.z); float far = Mathf.Max(to.magnitude, 1), most = Wide * 1.5f, near = Mathf.Max(far - most, Clear * 0.78f); to /= far;
                float side = there[k] <= 0 ? 0 : far > most ? Mathf.Asin(most / far) : 2.2f; _maps[_work][k * 2] = new Vector4(eye.x, high, eye.z, side); _maps[_work][k * 2 + 1] = new Vector4(to.x, to.y, Mathf.Atan2(-high, near) - 0.002f, Mathf.Atan2(Tall[k] - high, near) + 0.002f);
            }
        }
    }
}
