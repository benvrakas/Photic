using UnityEngine;

namespace Photic
{
    /// Clouds that burst out all at once, with a shape that is worked out anew for every picture (PuffAt in native/PhoticNative/volume.hlsl): sand thrown up by animals (CreatureDust.cs), and gas (Gas.cs).
    public static class Puffs
    {
        public const int Most = 24; // also in volume.hlsl and plugin.cpp
        public static int Count { get; private set; }
        internal static unsafe void Fill(ref NativeRays.Volume v, Vector3 eye)
        {
            int n = 0; fixed (float* to = v.Puffs) { for (int i = 0; i < Most * 20; i++) to[i] = 0; if (CreatureDust.Ours) CreatureDust.Bursts(ref n, to, eye); Gas.Fill(ref n, to, eye); } Count = n;
        }
        /// at: foot on the ground, or the middle; wide: metres to the edge; high: against that; thick: light taken per metre; soft: its edge, 0.1 crisp to 1; top, column, girth: what runs off something that left there; glow: light given off per unit of light taken; hides: how much of the moving water's silt it stands in for.
        internal static unsafe void Put(float* to, Vector3 at, float wide, float high, float thick, float soft, float seed, Vector3 top, float column, float girth, Vector3 tone, float glow, float age, float hides, bool grounded)
        {
            to[0] = at.x; to[1] = at.y; to[2] = at.z; to[3] = wide; to[4] = high; to[5] = thick; to[6] = soft; to[7] = seed; to[8] = top.x; to[9] = top.y; to[10] = top.z; to[11] = column; to[12] = tone.x; to[13] = tone.y; to[14] = tone.z; to[15] = glow; to[16] = age; to[17] = girth; to[18] = hides; to[19] = grounded ? 1 : 0;
        }
    }
}
