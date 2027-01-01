// See-through things in the water before a pane (BeforeGlass.cs). They are drawn in two parts: first what is behind such panes, and after the glass what is before them.
float _FxSplit;       // 1 = this thing is drawn in two parts
float4 _FxPart;       // x: 0 = nothing is split, 1 = now without what is before a pane, 2 = now only that
Texture2D _FxPlace;   // x = metres along the view to the nearest pane with water before it, 0 = none
void Split(float2 uv, float z)
{
    [branch] if (_FxSplit * _FxPart.x > 0) { float w, h; _FxPlace.GetDimensions(w, h); float pane = _FxPlace.Load(int3(min(uv * float2(w, h), float2(w, h) - 1), 0)).x; if ((pane > 0 && z < pane) != (_FxPart.x > 1.5)) discard; }
}
