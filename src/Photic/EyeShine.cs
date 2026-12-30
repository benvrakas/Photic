using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Hunters' eyes shine back when a lamp close to the viewer lights them, like a cat's: behind the retina lies a mirror that sends light back the way it came. So it only shows from beside the lamp, and never from the side.
    /// In the dark a pupil opens until it fills the eye, so the whole eye shines; the player can choose the pupil alone, as it is painted. Only seen, it lights nothing.
    /// Places and shapes are our own measurements on the game's models. Reaper, River Prowler and Lava Lizard have no painted pupil and get a small one. The Ghost Leviathan's eyes glow by themselves, brighter than any shine, so it is not in the table.
    public static class EyeShine
    {
        internal struct Spot
        {
            public readonly Vector3 At, Look, Long; public readonly float High, Wide; // in the bone's own space: its middle, where it looks, the way of its long side, half its length and width
            public Spot(float x, float y, float z, float lx, float ly, float lz, float ux, float uy, float uz, float high, float wide) { At = new Vector3(x, y, z); Look = new Vector3(lx, ly, lz).normalized; Long = new Vector3(ux, uy, uz).normalized; High = high; Wide = wide; }
        }
        internal struct Eye { public readonly string Bone; public readonly Spot Pupil, Whole; public Eye(string bone, Spot pupil, Spot whole) { Bone = bone; Pupil = pupil; Whole = whole; } }
        internal class Kind
        {
            public readonly string Material; public readonly Color Shine; public readonly float Strength; public readonly Eye[] Eyes;
            public Kind(string material, Color shine, float strength, params Eye[] eyes) { Material = material; Shine = shine; Strength = strength; Eyes = eyes; }
        }
        internal static readonly Kind[] Kinds =
        {
            new Kind("Reaper_Leviathan", new Color(1, 0.30f, 0.08f), 1,
                new Eye("eye_right", new Spot(-0.0886f, 0.0338f, -0.1468f, -0.859f, 0.061f, -0.508f, -0.08f, 0.965f, 0.251f, 0.09442f, 0.06943f), new Spot(-0.1263f, 0.022f, -0.0283f, -0.982f, 0.098f, -0.161f, 0.023f, 0.908f, 0.417f, 0.3161f, 0.2552f)),
                new Eye("eye_left", new Spot(-0.0886f, 0.0338f, 0.1468f, -0.859f, 0.061f, 0.508f, -0.08f, 0.965f, -0.251f, 0.09442f, 0.06943f), new Spot(-0.1263f, 0.022f, 0.0283f, -0.982f, 0.098f, 0.161f, 0.023f, 0.908f, -0.417f, 0.3161f, 0.2552f)),
                new Eye("head", new Spot(1.8868f, -0.1642f, -0.6747f, 0.938f, 0.007f, -0.345f, -0.072f, 0.982f, -0.175f, 0.04707f, 0.03619f), new Spot(1.8494f, -0.1434f, -0.7385f, 0.778f, -0.004f, -0.628f, -0.277f, 0.895f, -0.349f, 0.192f, 0.1485f)),
                new Eye("head", new Spot(1.8868f, -0.1642f, 0.6747f, 0.938f, 0.007f, 0.345f, -0.072f, 0.982f, 0.175f, 0.04707f, 0.03619f), new Spot(1.8494f, -0.1434f, 0.7385f, 0.778f, -0.004f, 0.628f, -0.277f, 0.895f, 0.349f, 0.192f, 0.1485f))),
            new Kind("Stalker_02", new Color(0.55f, 1, 0.35f), 1,
                new Eye("eye_right", new Spot(-0.0126f, 0.0735f, 0.0188f, -0.154f, 0.952f, 0.263f, 0.734f, -0.068f, 0.676f, 0.02134f, 0.005969f), new Spot(-0.0064f, 0.0744f, 0.0193f, -0.05f, 0.961f, 0.272f, 0.997f, 0.062f, -0.034f, 0.0434f, 0.02149f)),
                new Eye("eye_left", new Spot(0.0126f, -0.0735f, -0.0188f, 0.154f, -0.952f, -0.263f, -0.734f, 0.068f, -0.676f, 0.02134f, 0.005969f), new Spot(0.0064f, -0.0744f, -0.0193f, 0.05f, -0.961f, -0.272f, -0.997f, -0.062f, 0.034f, 0.0434f, 0.02149f))),
            new Kind("sand_shark_01", new Color(1, 0.62f, 0.18f), 0.9f,
                new Eye("sand_shark_rig_bn_head_a01", new Spot(-0.8934f, 0.0621f, 1.0425f, -0.005f, -0.082f, 0.997f, 0.999f, 0.049f, 0.009f, 0.04368f, 0.04178f), new Spot(-0.8952f, 0.0779f, 1.0424f, 0.011f, -0.033f, 0.999f, -0.918f, -0.397f, -0.003f, 0.08905f, 0.07361f)),
                new Eye("sand_shark_rig_bn_head_a01", new Spot(-0.8934f, 0.0621f, -1.0425f, -0.005f, -0.082f, -0.997f, 0.999f, 0.049f, -0.009f, 0.04368f, 0.04178f), new Spot(-0.8952f, 0.0779f, -1.0424f, 0.011f, -0.033f, -0.999f, -0.918f, -0.397f, 0.003f, 0.08905f, 0.07361f)),
                new Eye("sand_shark_rig_bn_head_a01", new Spot(-1.21f, -0.0182f, 0.9512f, -0.424f, -0.306f, 0.852f, 0.902f, -0.061f, 0.427f, 0.04694f, 0.04144f), new Spot(-1.1944f, -0.0098f, 0.9596f, -0.358f, -0.249f, 0.9f, -0.866f, -0.271f, -0.419f, 0.1008f, 0.07727f)),
                new Eye("sand_shark_rig_bn_head_a01", new Spot(-1.21f, -0.0182f, -0.9512f, -0.424f, -0.306f, -0.852f, 0.902f, -0.061f, -0.427f, 0.04694f, 0.04144f), new Spot(-1.1944f, -0.0098f, -0.9596f, -0.358f, -0.249f, -0.9f, -0.866f, -0.271f, 0.419f, 0.1008f, 0.07727f))),
            new Kind("Bone_shark", new Color(0.30f, 1, 0.65f), 1,
                new Eye("eye_right", new Spot(0.0196f, 0.0803f, 0.0089f, 0.2f, 0.979f, -0.03f, -0.084f, -0.013f, -0.996f, 0.03288f, 0.005771f), new Spot(0.0171f, 0.0806f, 0.0072f, 0.037f, 0.999f, -0.031f, 0.992f, -0.04f, -0.118f, 0.06838f, 0.05786f)),
                new Eye("eye_left", new Spot(-0.0196f, -0.0802f, -0.0096f, -0.2f, -0.98f, 0.021f, 0.084f, 0.004f, 0.996f, 0.03288f, 0.005771f), new Spot(-0.0171f, -0.0805f, -0.0079f, -0.037f, -0.999f, 0.022f, -0.992f, 0.039f, 0.119f, 0.06838f, 0.05786f))),
            new Kind("spine_eel", new Color(1, 0.80f, 0.28f), 1,
                new Eye("R_eye_jnt", new Spot(0.0073f, -0.0039f, 0.0927f, 0.069f, -0.051f, 0.996f, 0.996f, -0.057f, -0.072f, 0.02101f, 0.02092f), new Spot(0.0062f, -0.0039f, 0.0928f, 0.051f, -0.015f, 0.999f, -0.656f, -0.754f, 0.022f, 0.07451f, 0.07114f)),
                new Eye("L_eye_jnt", new Spot(-0.0073f, -0.0039f, 0.0927f, -0.069f, -0.051f, 0.996f, -0.996f, -0.057f, -0.072f, 0.02101f, 0.02092f), new Spot(-0.0062f, -0.0039f, 0.0928f, -0.051f, -0.015f, 0.999f, 0.656f, -0.754f, 0.022f, 0.07451f, 0.07114f))),
            new Kind("Sea_Dragon_01_01", new Color(1, 0.50f, 0.14f), 1,
                new Eye("eye_rightB", new Spot(0.1997f, 0.0082f, 0.004f, 1, 0.012f, -0.007f, -0.013f, 0.985f, -0.17f, 0.05166f, 0.05098f), new Spot(0.1914f, -0.0386f, -0.0205f, 0.939f, -0.242f, -0.242f, -0.223f, 0.103f, -0.969f, 0.1464f, 0.1136f)),
                new Eye("eye_leftB", new Spot(-0.1997f, -0.0082f, -0.004f, -1, -0.012f, 0.007f, 0.013f, -0.985f, 0.17f, 0.05166f, 0.05098f), new Spot(-0.1915f, 0.0386f, 0.0205f, -0.939f, 0.242f, 0.242f, 0.223f, -0.103f, 0.969f, 0.1464f, 0.1136f)),
                new Eye("eye_rightF", new Spot(0.1914f, 0.0077f, 0.001f, 1, 0.006f, -0.014f, -0.009f, 0.984f, -0.18f, 0.0463f, 0.04757f), new Spot(0.1865f, -0.0049f, -0.0324f, 0.957f, -0.102f, -0.273f, -0.27f, 0.038f, -0.962f, 0.1298f, 0.09152f)),
                new Eye("eye_leftF", new Spot(-0.1914f, -0.0077f, -0.001f, -1, -0.006f, 0.014f, 0.009f, -0.984f, 0.18f, 0.0463f, 0.04757f), new Spot(-0.1865f, 0.0049f, 0.0324f, -0.957f, 0.102f, 0.273f, 0.27f, -0.038f, 0.962f, 0.1298f, 0.09152f))),
            new Kind("stalker", new Color(0.85f, 0.92f, 1), 0.8f,
                new Eye("skull_right", new Spot(-0.3162f, -0.1102f, 0.1278f, -0.267f, -0.305f, 0.914f, -0.105f, -0.934f, -0.342f, 0.02339f, 0.004968f), new Spot(-0.3156f, -0.1109f, 0.1277f, -0.204f, -0.47f, 0.859f, -0.958f, -0.086f, -0.275f, 0.0526f, 0.04935f)),
                new Eye("skull_left", new Spot(-0.3165f, -0.1096f, -0.1275f, -0.269f, -0.303f, -0.914f, -0.106f, -0.934f, 0.341f, 0.02339f, 0.004968f), new Spot(-0.3159f, -0.1103f, -0.1275f, -0.206f, -0.468f, -0.859f, -0.957f, -0.085f, 0.276f, 0.0526f, 0.04935f))),
            new Kind("Shoker", new Color(0.35f, 1, 0.75f), 0.8f,
                new Eye("root", new Spot(0.8298f, 0.1636f, -0.5471f, 0.373f, 0.447f, -0.813f, -0.897f, 0.398f, -0.193f, 0.03482f, 0.01905f), new Spot(0.8112f, 0.167f, -0.5508f, 0.265f, 0.45f, -0.853f, -0.909f, 0.412f, -0.065f, 0.122f, 0.05652f)),
                new Eye("root", new Spot(0.8298f, 0.1636f, 0.5706f, 0.373f, 0.447f, 0.813f, -0.897f, 0.398f, 0.193f, 0.03482f, 0.01905f), new Spot(0.8112f, 0.167f, 0.5743f, 0.265f, 0.45f, 0.853f, -0.909f, 0.412f, 0.065f, 0.122f, 0.05652f))),
            new Kind("Biter_fish", new Color(1, 0.75f, 0.35f), 0.5f,
                new Eye("Head", new Spot(-0.0393f, 0.039f, 0.1071f, -0.196f, 0.101f, 0.975f, 0.842f, -0.492f, 0.22f, 0.01002f, 0.009768f), new Spot(-0.0383f, 0.0373f, 0.107f, -0.134f, 0.004f, 0.991f, -0.957f, 0.259f, -0.131f, 0.0177f, 0.01544f)),
                new Eye("Head", new Spot(-0.0393f, 0.039f, -0.1071f, -0.196f, 0.101f, -0.975f, 0.842f, -0.492f, -0.22f, 0.01002f, 0.009768f), new Spot(-0.0383f, 0.0373f, -0.107f, -0.134f, 0.004f, -0.991f, -0.957f, 0.259f, 0.131f, 0.0177f, 0.01544f)),
                new Eye("Head", new Spot(-0.1117f, 0.0641f, 0.0922f, -0.256f, 0.152f, 0.955f, 0.835f, -0.463f, 0.297f, 0.01258f, 0.01282f), new Spot(-0.1093f, 0.0615f, 0.0927f, -0.171f, 0.045f, 0.984f, -0.976f, -0.142f, -0.163f, 0.02255f, 0.01739f)),
                new Eye("Head", new Spot(-0.1117f, 0.0641f, -0.0922f, -0.256f, 0.152f, -0.955f, 0.835f, -0.463f, -0.297f, 0.01258f, 0.01282f), new Spot(-0.1093f, 0.0615f, -0.0927f, -0.171f, 0.045f, -0.984f, -0.976f, -0.142f, 0.163f, 0.02255f, 0.01739f))),
            new Kind("Mesmer", new Color(0.9f, 0.7f, 1), 0.35f,
                new Eye("mesmer_rig_06_mouth_rightTopEnd", new Spot(0.0424f, 0.0009f, -0.0035f, 0.974f, 0.09f, -0.208f, 0.21f, -0.013f, 0.978f, 0.01374f, 0.00526f), new Spot(0.0429f, 0.0013f, 0.0002f, 0.992f, 0.095f, -0.087f, 0.017f, 0.577f, 0.817f, 0.02158f, 0.02063f)),
                new Eye("mesmer_rig_06_mouth_leftTopEnd", new Spot(-0.0424f, -0.0009f, 0.0035f, -0.974f, -0.09f, 0.208f, -0.21f, 0.013f, -0.978f, 0.01374f, 0.00526f), new Spot(-0.0429f, -0.0013f, -0.0002f, -0.992f, -0.095f, 0.087f, -0.017f, -0.577f, -0.817f, 0.02158f, 0.02063f))),
        };

        private const int Most = 32; private const float Mirror = 14, Brightest = 6, Water = 0.4f; // how much brighter than white paper in the same light; the most it can get; how much of the water's colour it takes on (as in EyeSpots.hlsl): all of it would turn a red eye green a few metres away
        private static readonly Vector4[] _at = new Vector4[Most], _look = new Vector4[Most], _long = new Vector4[Most], _color = new Vector4[Most];
        private static Material _material; private static CommandBuffer _commands; private static Camera _camera;
        /// Eyes shining in the last picture.
        public static int Count { get; private set; }

        internal static void Off() { Count = 0; Shader.SetGlobalVector("_EyeCount", Vector4.zero); if (_camera != null) _camera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, _commands); _camera = null; }
        /// eye to z: the camera, as in Illumination.View3D.
        internal static void Draw(Camera cam, WaterFog fog, RayLamps lamps, Vector4 eye, Vector4 corner, Vector4 right, Vector4 down, Vector4 x, Vector4 y, Vector4 z)
        {
            if (!Settings.EyesOn.On || Settings.Eyes <= 0) { if (_camera != null) Off(); return; }
            if (_material == null) { _material = new Material(Plugin.Shader<Shader>("EyeShine.shader")) { hideFlags = HideFlags.HideAndDontSave }; _commands = new CommandBuffer { name = "Photic eyes" }; }
            if (_camera != cam) { Off(); _camera = cam; cam.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, _commands); }
            _commands.Clear(); Count = 0; Vector3 from = eye, ahead = z; float spread = 1 / Mathf.Pow(Settings.EyesSpread * Mathf.Deg2Rad, 2); bool pupil = Settings.EyesOn.Here == Settings.EyesPupil;
            foreach (var o in Wildlife.Near)
            {
                if (o.Eyes == null || o.It == null || !Wildlife.Seeing(o)) continue;
                for (int i = 0; i < o.Bones.Length && Count < Most; i++)
                {
                    var e = pupil ? o.Eyes.Eyes[i].Pupil : o.Eyes.Eyes[i].Whole; var bone = o.Bones[i]; var at = bone.TransformPoint(e.At); var way = at - from; if (Vector3.Dot(way, ahead) < 0.1f) continue;
                    var look = bone.TransformVector(e.Look); float scale = look.magnitude, far = way.magnitude; look /= Mathf.Max(scale, 1e-6f); way /= far; float facing = Mathf.SmoothStep(0, 1, (-Vector3.Dot(look, way) - 0.05f) / 0.45f); if (facing <= 0) continue;
                    var light = Back(lamps, at, look, way, spread); float top = Mathf.Max(light.x, Mathf.Max(light.y, light.z)); light = Vector3.Lerp(new Vector3(top, top, top), light, Water); float most = top * Mirror * o.Eyes.Strength * Settings.Eyes * facing; if (most < 0.003f) continue;
                    var c = Color.LerpUnclamped(Color.white, o.Eyes.Shine, Settings.EyesColor); light *= Mirror * o.Eyes.Strength * Settings.Eyes * facing / (1 + most / Brightest);
                    var p = at - from; _at[Count] = new Vector4(p.x, p.y, p.z, e.Wide * scale); var along = bone.TransformDirection(e.Long); _long[Count] = new Vector4(along.x, along.y, along.z, e.High * scale); _look[Count] = new Vector4(look.x, look.y, look.z, 0); _color[Count++] = new Vector4(Mathf.Max(c.r, 0) * light.x, Mathf.Max(c.g, 0) * light.y, Mathf.Max(c.b, 0) * light.z, 0);
                }
            }
            Shader.SetGlobalVector("_EyeCount", new Vector4(Count, ((Vector3)right).magnitude / cam.pixelWidth, 0, 0)); if (Count == 0) return; bool wet = fog.Lend(_material);
            Shader.SetGlobalVectorArray("_EyeAt", _at); Shader.SetGlobalVectorArray("_EyeLook", _look); Shader.SetGlobalVectorArray("_EyeLong", _long); Shader.SetGlobalVectorArray("_EyeColor", _color); /* glass reads them too */ _material.SetVector("_EyeSize", new Vector4(cam.pixelWidth, cam.pixelHeight, 0, wet ? 1 : 0));
            _material.SetVector("_EyeCorner", corner); _material.SetVector("_EyeRight", right); _material.SetVector("_EyeDown", down); _material.SetVector("_EyeX", x); _material.SetVector("_EyeY", y); _material.SetVector("_EyeZ", z);
            _commands.SetRenderTarget(BuiltinRenderTextureType.CameraTarget); _commands.DrawProcedural(Matrix4x4.identity, _material, 0, MeshTopology.Triangles, 6, Count);
        }
        // The light of all lamps that comes back along the view: little is left a few degrees beside the lamp. No ray looks for things in the way: who sees the eye from right beside the lamp shares its line of sight.
        private static Vector3 Back(RayLamps lamps, Vector3 at, Vector3 look, Vector3 way, float spread)
        {
            var sum = Vector3.zero;
            for (int i = 0; i < lamps.Count; i++)
            {
                var c = lamps.At(i, at, out var to); if (c == Vector3.zero || Vector3.Dot(to, look) <= 0) continue; float angle = (to + way).sqrMagnitude; // of two directions so close together
                float back = Mathf.Exp(-angle * spread); if (back > 0.001f) sum += c * back;
            }
            return sum;
        }
    }
}
