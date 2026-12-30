using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Scales over which the light runs one by one, with a slight shimmer of colour. The creature is drawn once more on top of itself and only adds the sheen (Glitter.shader). Skin, bumps and gloss are the game's own textures, taken from its material while playing.
    public static class Glitter
    {
        internal class Kind
        {
            public readonly string Material; public readonly Vector4 Scales, Shimmer; public readonly float Size; public float Clear = 1; public readonly Vector4[] Skip; // see Glitter.shader; Size: of a scale in metres; Clear: how clearly single scales show
            public Kind(string material, float across, float down, float size, float tilt, float bumps, float strength, float color, float hue, bool pale, params Vector4[] skip)
            { Material = material; Size = size; Scales = new Vector4(across / size, down / size, tilt, bumps); Shimmer = new Vector4(strength, color, hue, pale ? 1 : 0); Skip = new Vector4[5]; Array.Copy(skip, Skip, Mathf.Min(5, skip.Length)); }
        }
        // Metres of skin the texture covers along both sides, size of a scale, tilt, bumps, strength, colour, where in the rainbow, pale parts left out, places left out.
        internal static readonly Kind[] Kinds =
        {
            new Kind("aqua_bird_01", 0.77f, 0.77f, 0.014f, 0.07f, 1, 1, 1, 0.55f, false, new Vector4(0.605f, 0.655f, 0.2f, 0.2f), new Vector4(0.54f, 0.15f, 0.12f, 0.1f), new Vector4(0.23f, 0.08f, 0.25f, 0.12f), new Vector4(0.76f, 0.08f, 0.26f, 0.12f), new Vector4(0.84f, 0.88f, 0.08f, 0.08f)), // Peeper: silvery blue; not on its eye, mouth, tail fins and beak
            new Kind("Small_Fish_01", 0.49f, 0.25f, 0.007f, 0.07f, 1, 1, 1, 0.45f, false, new Vector4(0.19f, 0.21f, 0.07f, 0.09f)), // Boomerang
            new Kind("Small_Fish_04", 0.57f, 0.29f, 0.007f, 0.08f, 1.3f, 1, 1.2f, 0.3f, false, new Vector4(0.24f, 0.53f, 0.09f, 0.16f)), // Reginald: has painted scales
            new Kind("Hoop_Fish", 0.86f, 0.43f, 0.007f, 0.07f, 1, 0.9f, 1.2f, 0.6f, false, new Vector4(0.83f, 0.5f, 0.05f, 0.09f), new Vector4(0.12f, 0.13f, 0.14f, 0.14f)),
            new Kind("Reaper_Leviathan", 23.5f, 23.5f, 0.025f, 0.05f, 1, 0.7f, 0.4f, 0.5f, false, new Vector4(0.22f, 0.2f, 0.17f, 0.12f), new Vector4(0.07f, 0.45f, 0.09f, 0.1f)) { Clear = 0.2f }, // rough shark skin rather than scales: a fine silk; not on its face and in its throat
            new Kind("Sea_Dragon_01_01", 38, 38, 0.14f, 0.08f, 1.6f, 0.7f, 0.8f, 0.25f, true),
            new Kind("lava_lizard_01_shell", 4.16f, 4.19f, 0.03f, 0.07f, 1.5f, 0.7f, 0.6f, 0.2f, true, new Vector4(0.45f, 0.28f, 0.45f, 0.16f)), // not on the lava on its back
        };

        private const int Lamps = 5; private static readonly Vector4[] _from = new Vector4[Lamps], _bright = new Vector4[Lamps]; private static readonly float[] _most = new float[Lamps];
        private static Shader _shader; private static readonly List<Material> _shared = new List<Material>();
        /// Creatures that glittered in the last picture.
        public static int Count { get; private set; }

        /// Goes into the commands right after the traced light was added, so that the fog lies over it.
        internal static void Draw(CommandBuffer c, Camera cam, RayLamps lamps, bool traced)
        {
            Count = 0; if (!Settings.ScalesOn.On || Settings.Scales <= 0) return;
            var eye = cam.transform.position; float pixels = cam.pixelHeight * cam.projectionMatrix.m11 * 0.5f; bool target = false;
            foreach (var o in Wildlife.Near)
            {
                var kind = o.Scales; if (kind == null || o.It == null) continue; float big = 4.5f / Settings.ScalesFar; bool first = true; // pixels that a scale needs to show by itself
                foreach (var s in o.Skins)
                {
                    if (s == null || s.sharedMesh == null || !s.enabled || !s.isVisible || !s.gameObject.activeInHierarchy) continue; float far = Mathf.Sqrt(s.bounds.SqrDistance(eye)); if (kind.Size * pixels / Mathf.Max(far, 0.1f) * 8 < big) continue; // smaller than the shader shows
                    // The game's Peeper has its eyeball as a second part with the same material: only the largest part is skin.
                    s.GetSharedMaterials(_shared); int part = -1; uint most = 0; for (int i = 0; i < _shared.Count && i < s.sharedMesh.subMeshCount; i++) { uint size = s.sharedMesh.GetIndexCount(i); if (size > most && _shared[i] != null && Wildlife.Plain(_shared[i]) == kind.Material) { most = size; part = i; } }
                    if (part < 0) continue; if (o.Coat == null) o.Coat = Make(_shared[part], kind);
                    if (first)
                    {
                        first = false; Count++; Light(o.Coat, lamps, s.bounds.ClosestPoint(eye + cam.transform.forward * Mathf.Max(far, 5))); /* where it is looked at: the middle of a leviathan may be far out of the lamp's beam */ o.Coat.SetVector("_Fine", new Vector4(big, traced ? 1 : 0, kind.Clear, 0)); o.Coat.SetVector("_Tail", -o.It.transform.forward);
                        var look = kind.Shimmer; o.Coat.SetVector("_Shimmer", new Vector4(look.x * Settings.Scales, look.y * Settings.ScalesColor, look.z, look.w));
                    }
                    if (!target) { c.SetRenderTarget(BuiltinRenderTextureType.CameraTarget); target = true; }
                    c.DrawRenderer(s, o.Coat, part, 0);
                }
            }
        }
        private static Material Make(Material of, Kind kind)
        {
            if (_shader == null) _shader = Plugin.Shader<Shader>("Glitter.shader"); var m = new Material(_shader) { hideFlags = HideFlags.HideAndDontSave };
            foreach (var t in new[] { "_MainTex", "_BumpMap", "_SpecTex" }) if (of.HasProperty(t) && of.GetTexture(t) != null) m.SetTexture(t, of.GetTexture(t)); // without one the shader has a plain stand-in
            m.SetVector("_Scales", kind.Scales); m.SetVectorArray("_Skip", kind.Skip); return m;
        }
        // The sun and the four lamps that light this creature most.
        private static void Light(Material m, RayLamps lamps, Vector3 at)
        {
            int n = 1; _from[0] = -(Vector3)lamps.SunWay(at); _bright[0] = lamps.SunAt(at);
            for (int i = 0; i < lamps.Count; i++)
            {
                var c = lamps.At(i, at, out _); float most = Mathf.Max(c.x, Mathf.Max(c.y, c.z)); if (most < 0.0005f) continue; int k = n < Lamps ? n++ : 0;
                if (k == 0) { float least = most; for (int j = 1; j < Lamps; j++) if (_most[j] < least) { least = _most[j]; k = j; } if (k == 0) continue; }
                var l = lamps.Lamps[i]; _most[k] = most; _from[k] = new Vector4(l.At.x, l.At.y, l.At.z, Mathf.Abs(l.Range)); _bright[k] = lamps.At(i, at, out _, false); // the shader works out the distance for every point
            }
            m.SetVectorArray("_From", _from); m.SetVectorArray("_Bright", _bright); m.SetFloat("_Lights", n);
        }
    }
}
