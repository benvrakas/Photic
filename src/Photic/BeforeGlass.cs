using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Photic
{
    /// Splashes, bubbles and trails in the water before a window. The game keeps all see-through things in two layers that know no distances and shows their average colour, as strongly as all of them together cover. A far pane covers much and counts for little in the average,
    /// so a faint wisp before it was shown with the whole strength of the pane: windows of a base far away filled with the flat colour of the wisps. Where the view through a pane is bent, they were bent along with it as well.
    /// So what is nearer than such a pane is left out of the layers (BeforeGlass.hlsl) and laid over the finished glass. A pane counts when there is water on the eye's side of it: that leaves out the glass around the eye, of a cockpit or a room, and through that all of this is seen.
    /// It goes for effects with our shader and our bubbles; the game's own effects still have the fault.
    public static class BeforeGlass
    {
        /// For tests: effects drawn in two parts.
        public static int Split => _on ? _drawn.Count : 0;
        private static readonly int Part = Shader.PropertyToID("_FxPart"), Place = Shader.PropertyToID("_FxPlace"), Behind = Shader.PropertyToID("_FxBehind"), Mine = Shader.PropertyToID("_FxSplit"), LaidOver = Shader.PropertyToID("_FxLaid");
        private static readonly HashSet<ParticleSystemRenderer> _split = new HashSet<ParticleSystemRenderer>(); private static readonly List<ParticleSystemRenderer> _drawn = new List<ParticleSystemRenderer>(); private static MaterialPropertyBlock _block; private static Material _lay; private static RenderTexture _place, _sum, _weight; private static bool _on, _begun, _bubbles;
        private static readonly RenderTargetIdentifier[] _both = new RenderTargetIdentifier[2], _all = new RenderTargetIdentifier[3];

        /// Before the first shader that asks for them: an empty slot crashes the driver.
        internal static void Begin() { if (_begun) return; _begun = true; Rest(true); }
        /// Nothing hangs before a pane: everything is drawn at once.
        internal static void Rest(bool always = false) { if (!_on && !always) return; _on = false; Shader.SetGlobalVector(Part, Vector4.zero); Shader.SetGlobalTexture(Place, Texture2D.blackTexture); Shader.SetGlobalTexture(Behind, Texture2D.blackTexture); }
        internal static void Release() { Rest(); foreach (var t in new[] { _place, _sum, _weight }) if (t != null) { t.Release(); Object.Destroy(t); } _place = _sum = _weight = null; }

        /// Whether something hangs before a pane. far: no such pane is farther away. Then the panes have to be drawn into what this returns, before the fog.
        internal static RenderTexture Wanted(Camera cam, float far, Vector3 eye)
        {
            _drawn.Clear(); if (far <= 0) { Rest(); return null; } if (_block == null) _block = new MaterialPropertyBlock();
            foreach (var r in Particles.All) if (r != null && !_split.Contains(r) && EffectLight.Worn(r)) { r.GetPropertyBlock(_block); _block.SetFloat(Mine, 1); r.SetPropertyBlock(_block); _split.Add(r); }
            _split.RemoveWhere(r => r == null); int layers = cam.cullingMask;
            foreach (var r in _split) if (r.enabled && !r.forceRenderingOff && r.isVisible && r.gameObject.activeInHierarchy && (layers & 1 << r.gameObject.layer) != 0 && r.bounds.SqrDistance(eye) < far * far) _drawn.Add(r);
            _bubbles = Illumination.Main.Fog.Floats.Bubbles > 0; if (_drawn.Count == 0 && !_bubbles) { Rest(); return null; }
            int w = cam.pixelWidth, h = cam.pixelHeight; if (_place != null && (_place.width != w || _place.height != h)) { _place.Release(); Object.Destroy(_place); _place = null; }
            if (_place == null) { _place = new RenderTexture(w, h, 24, RenderTextureFormat.RFloat, RenderTextureReadWrite.Linear) { name = "Photic panes behind water", filterMode = FilterMode.Point }; _place.Create(); }
            _on = true; Shader.SetGlobalVector(Part, new Vector4(1, 0)); Shader.SetGlobalTexture(Place, _place); return _place;
        }
        /// Straight panes: their tint lies in the layers and would come over the effects at the very end, so it is laid on now.
        internal static void Panes(CommandBuffer c, Material glass, Material laid, Texture sum, Texture weight)
        {
            c.GetTemporaryRT(LaidOver, -1, -1, 0, FilterMode.Point, RenderTextureFormat.DefaultHDR, RenderTextureReadWrite.Linear); c.Blit(BuiltinRenderTextureType.CameraTarget, LaidOver, laid); c.SetGlobalTexture(LaidOver, LaidOver);
            c.SetRenderTarget(BuiltinRenderTextureType.CameraTarget); c.DrawProcedural(Matrix4x4.identity, glass, 11, MeshTopology.Triangles, 3);
            _both[0] = sum; _both[1] = weight; c.SetRenderTarget(_both, BuiltinRenderTextureType.CameraTarget); c.DrawProcedural(Matrix4x4.identity, glass, 12, MeshTopology.Triangles, 3); c.ReleaseTemporaryRT(LaidOver);
        }
        /// Lays what is before the panes over a picture. frame: the part of the picture where such panes are, in points.
        internal static void Fill(CommandBuffer c, RenderTargetIdentifier picture, Material laid, Texture like, Rect frame)
        {
            c.SetGlobalVector(Part, new Vector4(2, 0)); c.GetTemporaryRT(Behind, -1, -1, 0, FilterMode.Bilinear, RenderTextureFormat.DefaultHDR, RenderTextureReadWrite.Linear);
            if (_bubbles) { c.Blit(picture, Behind); c.SetGlobalTexture(Behind, Behind); c.SetRenderTarget(picture); c.EnableScissorRect(frame); Illumination.Main.Fog.Floats.Again(c); c.DisableScissorRect(); c.SetGlobalTexture(Behind, Texture2D.blackTexture); }
            if (_drawn.Count > 0)
            {
                Make(like); _both[0] = _sum; _both[1] = _weight; c.SetRenderTarget(_both, _sum); c.ClearRenderTarget(false, true, new Color(0, 0, 0, 1)); _all[0] = picture; _all[1] = _sum; _all[2] = _weight; c.SetRenderTarget(_all, BuiltinRenderTextureType.CameraTarget); c.EnableScissorRect(frame);
                foreach (var r in _drawn) { if (EffectLight.Worn(r)) c.DrawRenderer(r, r.sharedMaterial, 0, 0); var t = r.trailMaterial; if (t != null && EffectLight.Worn(t)) c.DrawRenderer(r, t, 1, 0); }
                c.DisableScissorRect(); if (_lay == null) _lay = new Material(laid.shader) { hideFlags = HideFlags.HideAndDontSave }; _lay.SetTexture("_WBOIT_texA", _sum); _lay.SetTexture("_WBOIT_texB", _weight); c.Blit(picture, Behind); c.Blit(Behind, picture, _lay);
            }
            c.ReleaseTemporaryRT(Behind); c.SetGlobalVector(Part, Vector4.zero); c.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
        }
        /// The same for what the layers do to white and to black, which is for the light that rays bring.
        internal static void Over(CommandBuffer c, int small) { if (_drawn.Count == 0) return; c.GetTemporaryRT(LaidOver, -2, -2, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear); c.Blit(small, LaidOver); c.Blit(LaidOver, small, _lay); c.ReleaseTemporaryRT(LaidOver); }
        private static void Make(Texture like)
        {
            if (_sum != null && _sum.width == like.width && _sum.height == like.height) return; if (_sum != null) { _sum.Release(); Object.Destroy(_sum); _weight.Release(); Object.Destroy(_weight); }
            RenderTexture One(string name) { var t = new RenderTexture(like.width, like.height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { name = name, filterMode = FilterMode.Point }; t.Create(); return t; }
            _sum = One("Photic effects before glass, light"); _weight = One("Photic effects before glass, weight");
        }
    }
}
