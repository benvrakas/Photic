using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// The smaller versions of a texture with several layers. This version of Unity makes them for the first layer only and leaves the others empty (measured on DirectX 12), so everything
    /// that is looked up from far away would come out as nothing. Mips.compute makes them for four layers at once.
    internal static class Mips
    {
        private static readonly Dictionary<(RenderTextureFormat, int), RenderTexture> _flat = new Dictionary<(RenderTextureFormat, int), RenderTexture>(); private static ComputeShader _maker; private static ComputeBuffer _left;

        /// For four layers of a square texture, or as many as it has. Its size must be a power of two. first: the layer to begin at. most: how many, when fewer follow.
        internal static void Make(CommandBuffer c, RenderTexture t, int first = 0, int most = 4)
        {
            int n = t.width, layers = Mathf.Min(t.volumeDepth, most); var key = (t.format, n);
            if (!_flat.TryGetValue(key, out var whole) || whole == null)
            {
                whole = new RenderTexture(n, n, 0, t.format, RenderTextureReadWrite.Linear) { name = "Photic layers to make smaller", dimension = TextureDimension.Tex2DArray, volumeDepth = 4, filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave }; whole.Create(); _flat[key] = whole;
            }
            if (_maker == null) { _maker = Plugin.Shader<ComputeShader>("Mips.compute"); _left = new ComputeBuffer(4 * (64 * 64 + 8 * 8), 16); }
            for (int l = 0; l < layers; l++) c.CopyTexture(t, first + l, 0, whole, l, 0);
            c.SetComputeTextureParam(_maker, 0, "_From", whole); c.SetComputeIntParam(_maker, "_Layer", first); int from = 0, last = t.mipmapCount - 1;
            for (int m = 1, size = n; size > 1; m += 3, size /= 8)
            {
                int k = m == 1 ? 0 : 1, to = m == 1 ? 0 : 4 * 64 * 64; c.SetComputeIntParam(_maker, "_Size", size); c.SetComputeIntParam(_maker, "_In", from); c.SetComputeIntParam(_maker, "_Out", to); from = to; c.SetComputeBufferParam(_maker, k, "_Left", _left);
                c.SetComputeTextureParam(_maker, k, "_A", t, Mathf.Min(m, last)); c.SetComputeTextureParam(_maker, k, "_B", t, Mathf.Min(m + 1, last)); c.SetComputeTextureParam(_maker, k, "_C", t, Mathf.Min(m + 2, last)); int groups = (size + 7) / 8; c.DispatchCompute(_maker, k, groups, groups, layers);
            }
        }
    }
}
