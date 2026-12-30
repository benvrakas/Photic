using System;
using System.Threading.Tasks;
using UnityEngine;

namespace Photic
{
    /// The pattern of the foam (Foam.hlsl), worked out at the start of the game on other threads: one tile without edges. Red: the order in which holes open while foam wears away, small bubbles first, then
    /// larger ones that eat into the walls between them; every value is equally frequent. Alpha: its square. Green: bubbles. Blue: large soft patches.
    internal static class FoamPattern
    {
        private const int N = 1024; private static readonly Task<Color32[]> _made = Task.Run(Make); private static Texture2D _texture;
        internal static void Begin() { } // touching the class starts the work
        internal static Texture2D Texture
        {
            get
            {
                if (_texture != null) return _texture; _texture = new Texture2D(N, N, TextureFormat.RGBA32, true, true) { name = "Photic foam", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8 };
                _texture.SetPixels32(_made.Result); _texture.Apply(true, true); return _texture;
            }
        }
        private static uint Hash(int x, int y, int k) { unchecked { uint v = (uint)x * 374761393u + (uint)y * 668265263u + (uint)(k * 974711 + 77); v = (v ^ v >> 13) * 1274126177u; v ^= v >> 16; v *= 2246822519u; return v ^ v >> 13; } }
        private static float Noise(float u, float v, int n, int k)
        {
            float x = u * n, y = v * n; int i = Mathf.FloorToInt(x), j = Mathf.FloorToInt(y); float f = x - i, g = y - j; f = f * f * f * (f * (f * 6 - 15) + 10); g = g * g * g * (g * (g * 6 - 15) + 10);
            float At(int a, int b) => (Hash(((i + a) % n + n) % n, ((j + b) % n + n) % n, k) & 0xffff) / 65536f; float low = At(0, 0) * (1 - f) + At(1, 0) * f, high = At(0, 1) * (1 - f) + At(1, 1) * f; return low * (1 - g) + high * g;
        }
        private static float Clouds(float u, float v, int n, int k, int octaves) { float sum = 0, a = 0.5f, all = 0; for (int q = 0; q < octaves; q++) { sum += a * Noise(u, v, n << q, k + q); all += a; a *= 0.55f; } return sum / all; }
        // Distance to the nearest bubble's middle and to the second nearest.
        private static (float A, float B) Bubble(float u, float v, int n, int k)
        {
            float x = u * n, y = v * n, a = 9, b = 9; int i = Mathf.FloorToInt(x), j = Mathf.FloorToInt(y);
            for (int q = -1; q <= 1; q++) for (int p = -1; p <= 1; p++)
            {
                uint h = Hash(((i + p) % n + n) % n, ((j + q) % n + n) % n, k); float dx = i + p + 0.5f + ((h & 0xffff) / 65536f - 0.5f) * 0.9f - x, dy = j + q + 0.5f + ((h >> 16) / 65536f - 0.5f) * 0.9f - y, d = dx * dx + dy * dy;
                if (d < a) { b = a; a = d; } else if (d < b) b = d;
            }
            return (Mathf.Sqrt(a), Mathf.Sqrt(b));
        }
        private static float Wall(float u, float v, int n, int k) { var (a, b) = Bubble(u, v, n, k); return Mathf.Min((b - a) * 1.25f, 1); }
        // Every value as frequent as any other.
        private static float[] Even(float[] what) { var order = new int[what.Length]; for (int i = 0; i < order.Length; i++) order[i] = i; Array.Sort((float[])what.Clone(), order); var even = new float[what.Length]; for (int i = 0; i < order.Length; i++) even[order[i]] = i / (order.Length - 1f); return even; }
        private static Color32[] Make()
        {
            float[] hole = new float[N * N], patch = new float[N * N], bubbles = new float[N * N];
            Parallel.For(0, N, y =>
            {
                for (int x = 0; x < N; x++)
                {
                    float u = (x + 0.5f) / N, v = (y + 0.5f) / N; int i = y * N + x;
                    float a = u + (Clouds(u, v, 6, 1, 4) - 0.5f) * 0.12f + (Noise(u, v, 40, 11) - 0.5f) * 0.012f, b = v + (Clouds(u, v, 6, 21, 4) - 0.5f) * 0.12f + (Noise(u, v, 40, 31) - 0.5f) * 0.012f;
                    hole[i] = 1 - (1 - 0.95f * Wall(a, b, 9, 41)) * (1 - 0.75f * Wall(a, b, 23, 42)) * (1 - 0.55f * Wall(a, b, 61, 43)) + (Clouds(u, v, 5, 51, 5) - 0.5f) * 0.9f;
                    patch[i] = Clouds(u, v, 4, 61, 5); var (n1, _) = Bubble(u, v, 38, 71); var (n2, _) = Bubble(u, v, 90, 72); bubbles[i] = Mathf.Max(1 - n1 * 1.35f, 0.8f - n2 * 1.1f);
                }
            });
            Parallel.Invoke(() => hole = Even(hole), () => patch = Even(patch), () => bubbles = Even(bubbles)); byte Byte(float f) => (byte)(Mathf.Clamp01(f) * 255 + 0.5f);
            var all = new Color32[N * N]; for (int i = 0; i < all.Length; i++) all[i] = new Color32(Byte(hole[i]), Byte(bubbles[i]), Byte(patch[i]), Byte(hole[i] * hole[i])); return all;
        }
    }
}
