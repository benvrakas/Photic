// Light that comes through thin and soft things: leaves, fins, membranes and skin. The game has no such thing, and its picture does not say what a surface is made of,
// so a short ray looks at what stands there in the traced scene. It only meets soft things (kSoft, set in RayScene.cs), so everywhere else it costs next to nothing.
static const uint kSoft = 4;
struct Back { float3 p, n, share; }; // where the light goes in on the other side, which way that side faces, and how much of it comes out here, compared with what this side sends back
// Follows a ray inside a body to the side where it leaves it. Below 0: it does not within that distance. Only sides seen from within count, so it may start just outside.
float WayOut(uint body, float3 from, float3 dir, float far, out float3 n)
{
    n = -dir;
#ifdef NO_RAYS
    return -1;
#else
    RayDesc r; r.Origin = from; r.Direction = dir; r.TMin = 0; r.TMax = far; RayQuery<RAY_FLAG_FORCE_NON_OPAQUE> q; q.TraceRayInline(Scene, RAY_FLAG_NONE, kSoft, r);
    while (q.Proceed()) if (q.CandidateInstanceID() == body && !q.CandidateTriangleFrontFace()) q.CommitNonOpaqueTriangleHit();
    if (q.CommittedStatus() != COMMITTED_TRIANGLE_HIT) return -1;
    Geometry g; Lookup(q.CommittedInstanceID(), q.CommittedGeometryIndex(), g); uint3 t = Triangle(g, q.CommittedPrimitiveIndex()); float3 p0 = Position(g, t.x);
    float3 c = mul(cross(Position(g, t.y) - p0, Position(g, t.z) - p0), (float3x3)q.CommittedWorldToObject3x4()); float most = max(abs(c.x), max(abs(c.y), abs(c.z))); if (most > 0) { n = normalize(c / most); if (dot(n, dir) < 0) n = -n; }
    return q.CommittedRayT();
#endif
}
// The game sways plants while it draws them and ours stand still, so when nothing is right there, one more ray looks beside it. Over a few frames that adds up to how likely a leaf is here.
Back BehindAt(float3 at, float3 start, float3 n, float3 view, inout uint s)
{
    Back b; b.p = start; b.n = -n; b.share = 0; if (waves.y <= 0 && optics.z <= 0) return b;
    float away = distance(at, eye.xyz), r = min(0.3 + 0.01 * away, away * 0.9), near = 0.03 + 0.003 * away;
    Hit h = Trace(at - view * r, view, 0.3, r * 2, kSoft); bool here = h.dist >= 0 && abs(h.dist - r) < near;
    if (!here)
    {
        if (h.dist < 0 && waves.y > 0)
        {
            float3 x = normalize(cross(view, float3(0.13, 1, 0.07))), y = cross(view, x); float a = Rand(s) * 6.2831853, q = sqrt(Rand(s)) * 0.35;
            h = Trace(at + (x * cos(a) + y * sin(a)) * q - view * r, view, 0.3, r * 2, kSoft);
        }
        if (h.dist < 0 || !any(h.thin > 0)) return b;
        Hit k = Trace(at - view * r, view, 0.3, r * 2); if (k.dist >= 0 && k.instance != h.instance && abs(k.dist - r) < near) return b; // something solid is right here, and the leaf only stands close to it
    }
    if (any(h.thin > 0)) { b.p = Behind(start, n); b.share = h.thin; return b; }
    if (optics.z <= 0 || !(Materials[h.material].ground & 32)) return b;
    // Skin: light goes in all over the body and wanders about. Here it comes the straight way from one place on the far side, another one in every picture; the longer the way, the less is left, and blue goes first.
    float depth = optics.w, far = depth * 5; float3 dir = Around(-n, s), from = at + n * (0.004 + 0.001 * away), out_; float way = WayOut(h.instance, from, dir, far, out_), most = max(h.albedo.r, max(h.albedo.g, h.albedo.b));
    // Fins are often a single sheet with cut-out edges, part of the same material as the body. No far side within reach means such a sheet, or a place where the body is thick. There the light would have to start inside the body, whose other walls keep it away.
    if (way < 0) { if (Materials[h.material].cutoff > 0) { b.p = Behind(start, n); b.share = h.albedo / max(most, 0.02) * min(0.25 * optics.z / max(most, 0.04), 8); } return b; }
    b.p = from + dir * way + out_ * (0.01 + 0.002 * away); b.n = out_;
    b.share = h.albedo / max(most, 0.02) * exp(-way / (depth * float3(1, 0.75, 0.6))) * min(0.3 * optics.z / max(most, 0.04), 8); return b;
}
