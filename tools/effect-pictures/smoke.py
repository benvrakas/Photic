# Smoke, dust, mist, fire and ink: a small simulation of moving air (or water), seen from the front and lit from six sides.
# The air moves on a grid (stable fluids: carried along, pushed by heat, kept free of squeezing with a Fourier transform). The smoke itself is millions of points carried by it,
# so threads stay sharper than the grid. Writes <out>/<name>.npz:
#   light (count, size, size, 4): light that comes out of the smoke towards the eye when it is lit from the right, the left, above; cover
#   more  (count, size, size, 4): the same from below, from the eye's side, from behind; heat (0 to 1)
#   move  (count, size/4, size/4, 2): in widths of the picture per frame
#   python smoke.py <out folder> [name ...]
import sys, os, numpy as np, numba as nb, scipy.fft as sf
from scipy.ndimage import gaussian_filter
THREADS = int(os.environ.get('NUMBA_NUM_THREADS', '5'))

@nb.njit(parallel=True, fastmath=True, cache=True)
def take(f, x, y, z):                                 # values of a grid at places counted in cells, repeating at the sides
    n0, n1, n2 = f.shape; o = np.empty(len(x), np.float32)
    for i in nb.prange(len(x)):
        a = np.floor(x[i]); b = np.floor(y[i]); c = np.floor(z[i]); u = x[i] - a; v = y[i] - b; w = z[i] - c; a = int(a) % n0; b = int(b) % n1; c = int(c) % n2; a1 = (a + 1) % n0; b1 = (b + 1) % n1; c1 = (c + 1) % n2
        o[i] = ((f[a, b, c] * (1 - w) + f[a, b, c1] * w) * (1 - v) + (f[a, b1, c] * (1 - w) + f[a, b1, c1] * w) * v) * (1 - u) + ((f[a1, b, c] * (1 - w) + f[a1, b, c1] * w) * (1 - v) + (f[a1, b1, c] * (1 - w) + f[a1, b1, c1] * w) * v) * u
    return o

@nb.njit(parallel=True, fastmath=True, cache=True)
def carry(f, vx, vy, vz, dt):                         # one step back along the movement, with the error of that step taken out again and kept within its neighbours
    n0, n1, n2 = f.shape; g = np.empty_like(f)
    def at(f, x, y, z):
        a = np.floor(x); b = np.floor(y); c = np.floor(z); u = x - a; v = y - b; w = z - c; a = int(a) % n0; b = int(b) % n1; c = int(c) % n2; a1 = (a + 1) % n0; b1 = (b + 1) % n1; c1 = (c + 1) % n2
        q = (f[a, b, c], f[a, b, c1], f[a, b1, c], f[a, b1, c1], f[a1, b, c], f[a1, b, c1], f[a1, b1, c], f[a1, b1, c1])
        r = ((q[0] * (1 - w) + q[1] * w) * (1 - v) + (q[2] * (1 - w) + q[3] * w) * v) * (1 - u) + ((q[4] * (1 - w) + q[5] * w) * (1 - v) + (q[6] * (1 - w) + q[7] * w) * v) * u
        return r, min(q), max(q)
    for i in nb.prange(n0):
        for j in range(n1):
            for k in range(n2): g[i, j, k] = at(f, i - vx[i, j, k] * dt, j - vy[i, j, k] * dt, k - vz[i, j, k] * dt)[0]
    h = np.empty_like(f)
    for i in nb.prange(n0):
        for j in range(n1):
            for k in range(n2):
                back = at(g, i + vx[i, j, k] * dt, j + vy[i, j, k] * dt, k + vz[i, j, k] * dt)[0]; r, lo, hi = at(f, i - vx[i, j, k] * dt, j - vy[i, j, k] * dt, k - vz[i, j, k] * dt); h[i, j, k] = min(max(g[i, j, k] + 0.5 * (f[i, j, k] - back), lo), hi)
    return h

class Air:
    def __init__(s, n):
        s.n = n; s.v = [np.zeros((n, n, n), np.float32) for _ in range(3)]; k = sf.fftfreq(n) * n; kz = sf.rfftfreq(n) * n; s.k = [k[:, None, None], k[None, :, None], kz[None, None, :]]; q = s.k[0] ** 2 + s.k[1] ** 2 + s.k[2] ** 2; q[0, 0, 0] = 1; s.q = q
    def free(s, v, smoothen=0.0):                      # takes out all squeezing
        f = [sf.rfftn(a, workers=THREADS) for a in v]; d = (s.k[0] * f[0] + s.k[1] * f[1] + s.k[2] * f[2]) / s.q; keep = np.exp(-smoothen * s.q) if smoothen else 1
        return [sf.irfftn((f[i] - s.k[i] * d) * keep, s=(s.n,) * 3, workers=THREADS).astype(np.float32) for i in range(3)]
    def eddies(s, rng, large, small, power=1.7):       # random whirls between two sizes, in shares of the box; about 1 cell per step fast
        r = np.sqrt(s.q); a = np.where((r >= 1 / large) & (r <= 1 / small), r ** -(power + 1), 0).astype(np.float32); f = [sf.irfftn(sf.rfftn(rng.normal(size=(s.n,) * 3).astype(np.float32), workers=THREADS) * a, s=(s.n,) * 3, workers=THREADS) for _ in range(3)]
        v = s.free(f); m = np.sqrt(sum((x * x).mean() for x in v)); return [x / m for x in v]
    def curls(s, amount):                              # gives back the small whirls that the grid swallows
        d = lambda a, ax: (np.roll(a, -1, ax) - np.roll(a, 1, ax)) * 0.5; x, y, z = s.v; w = [d(z, 1) - d(y, 2), d(x, 2) - d(z, 0), d(y, 0) - d(x, 1)]; m = np.sqrt(w[0] ** 2 + w[1] ** 2 + w[2] ** 2); g = [d(m, i) for i in range(3)]; l = np.sqrt(g[0] ** 2 + g[1] ** 2 + g[2] ** 2) + 1e-5; g = [a / l for a in g]
        s.v[0] += amount * (g[1] * w[2] - g[2] * w[1]); s.v[1] += amount * (g[2] * w[0] - g[0] * w[2]); s.v[2] += amount * (g[0] * w[1] - g[1] * w[0])

@nb.njit(fastmath=True, cache=True)
def fill(g, x, y, z, w):                              # points into a grid
    n0, n1, n2 = g.shape
    for i in range(len(x)):
        a = int(np.floor(x[i])); b = int(np.floor(y[i])); c = int(np.floor(z[i])); u = x[i] - a; v = y[i] - b; t = z[i] - c
        if a < 0 or b < 0 or c < 0 or a >= n0 - 1 or b >= n1 - 1 or c >= n2 - 1: continue
        for da in (0, 1):
            for db in (0, 1):
                for dc in (0, 1): g[a + da, b + db, c + dc] += w[i] * (u if da else 1 - u) * (v if db else 1 - v) * (t if dc else 1 - t)

def picture(x, y, z, w, heat, n, size, thick, glow=1.0, deep=48, soften=0.7, few_points=0.45):
    # Points (in cells, x right, y up, z towards the eye) into layers from the eye backwards, and light through them.
    # Where few points lie they are spread wider, so that thin smoke is smooth and not grainy; towards the edge of the picture everything thins out to nothing.
    q = size / n; far = np.clip((np.sqrt((x / n - 0.5) ** 2 + (y / n - 0.5) ** 2) - 0.33) / 0.15, 0, 1); w = (w * (1 - far * far * (3 - 2 * far))).astype(np.float32); near = np.zeros((size, size, deep), np.float32); fill(near, y * q - 0.5, x * q - 0.5, (n - z) * deep / n - 0.5, w)
    few = gaussian_filter(near, (2.2, 2.2, 1.5)); near = gaussian_filter(near, (soften, soften, 0.6)); k = few / (few + few_points); spread = lambda a, b: (a * k + b * (1 - k)); g = spread(near, few) * thick
    cum = lambda a, ax, back: np.flip(np.cumsum(np.flip(a, ax), ax), ax) if back else np.cumsum(a, ax)
    small = g.reshape(size // 4, 4, size // 4, 4, deep).mean((1, 3)); s = 4 * (deep / size); up = lambda a: gaussian_filter(np.repeat(np.repeat(a, 4, 0), 4, 1), (2, 2, 0))
    # light spreads inside smoke, so from the sides it reaches deeper than a straight ray would: two terms, a straight and a wide one
    def lit(a): a = gaussian_filter(a, (0.8, 0.8, 0.5)); return 0.62 * np.exp(-a) + 0.38 * np.exp(-0.28 * a)
    side = size / deep; T = np.exp(-(cum(g, 2, False) - 0.5 * g)); out = T * (1 - np.exp(-g)); cover = out.sum(2)
    ways = [lit(cum(small, 1, True) * 4 / side * 1.0), lit(cum(small, 1, False) * 4 / side), lit(cum(small, 0, True) * 4 / side), lit(cum(small, 0, False) * 4 / side), lit(cum(small, 2, False)), lit(cum(small, 2, True))]
    c = cover + 1e-5; L = [gaussian_filter((up(a) * out).sum(2), 0.6) / gaussian_filter(c, 0.6) for a in ways]
    h = np.zeros_like(cover)
    if heat is not None: f = np.zeros((size, size, deep), np.float32); fill(f, y * q - 0.5, x * q - 0.5, (n - z) * deep / n - 0.5, (w * heat).astype(np.float32)); f = spread(gaussian_filter(f, (soften, soften, 0.6)), gaussian_filter(f, (2.2, 2.2, 1.5))) * thick * glow; h = 1 - np.exp(-(f * T).sum(2))
    return np.stack([L[0], L[1], L[2], cover], -1), np.stack([L[3], L[4], L[5], h], -1)

def moves(last, P, W, g, n):
    m = np.zeros((3, g, g, 2), np.float32); u, v = last[0] * g / n - 0.5, last[1] * g / n - 0.5; z0 = np.full(len(u), 0.0, np.float32)
    for i, w in enumerate((W, W * (P[0] - last[0]), W * (P[1] - last[1]))): fill(m[i], v[::4], u[::4], z0[::4], w[::4].astype(np.float32))
    m = [gaussian_filter(a[..., 0], 1.5) + 0.01 * gaussian_filter(a[..., 0], 10) for a in m]; return np.stack([m[1], m[2]], -1) / (m[0][..., None] + 1e-6 * m[0].max()) / n

def around(frames, n=112, size=256, points=2500000, steps=3, seed=1, thick=1.0, fast=0.5, radius=0.17, large=0.42, power=1.9, rough=0.45, soften=0.7, squash=(1, 1, 1)):
    # A cloud that goes round without an end: the whirls come back to where they were, and every point starts again from its own place, unseen, at a time of its own.
    rng = np.random.default_rng(seed); air = Air(n); E = [air.eddies(rng, large, 0.05, power) for _ in range(4)]; home = ball(rng, n, points, radius, rough=rough, squash=squash); start = rng.integers(0, frames, points); w0 = 0.5 + rng.random(points); P = [h.copy() for h in home]; A, B, M = [], [], []
    for f in range(-frames, frames):
        t = 2 * np.pi * f / frames; k = [np.cos(t), np.sin(t), np.cos(2 * t + 1) * 0.6, np.sin(2 * t + 1) * 0.6]; v = [fast * sum(k[i] * E[i][j] for i in range(4)).astype(np.float32) for j in range(3)]; age = (f - start) % frames; new = age == 0
        for i in range(3): P[i][new] = home[i][new]
        W = (w0 * np.sin(np.pi * (age + 0.5) / frames) ** 2).astype(np.float32); last = [p.copy() for p in P] if f >= 0 else None
        if f >= 0: a, b = picture(*P, W, None, n, size, thick * size * size * 48 / points / 20, soften=soften); A.append(a.astype(np.float16)); B.append(b.astype(np.float16))
        for _ in range(steps): g = [take(v[i], *P) for i in range(3)]; q = [P[i] + 0.5 * g[i] for i in range(3)]; g = [take(v[i], *q) for i in range(3)]; P = [P[i] + g[i] for i in range(3)]
        if last: M.append(moves(last, P, W, size // 4, n))
    return np.array(A), np.array(B), np.array(M)

def run(setup, frames, n=112, size=256, points=2500000, steps=3, warm=0, seed=1, thick=1.0, curl=0.12, lift=0.0, cool=0.98, drag=0.0, soften=0.7, glow=1.0, feed=None):
    rng = np.random.default_rng(seed); air = Air(n); P, W, H = setup(air, rng, points); A, B, M = [], [], []; last = None
    for f in range(-warm, frames + 1):
        if f > -warm:
            for _ in range(steps):
                v = air.v; air.v = [carry(a, *v, 1.0) for a in v]
                if curl: air.curls(curl)
                if lift: g = np.zeros((n, n, n), np.float32); fill(g, P[0][::8], P[1][::8], P[2][::8], H[::8]); air.v[1] += lift * gaussian_filter(g, 1.0) * (n ** 3 / len(H) * 8) * 0.02
                air.v = air.free(air.v)
                if drag: air.v = [a * (1 - drag) for a in air.v]
                if feed: feed(air, rng, P, W, H, f)
                k = [take(air.v[i], *P) for i in range(3)]; q = [P[i] + 0.5 * k[i] for i in range(3)]; k = [take(air.v[i], *q) for i in range(3)]; P = [P[i] + k[i] for i in range(3)]; H = H * cool
        if f < 0: continue
        if last is not None: M.append(moves(last, P, W, size // 4, n))
        if f == frames: break
        a, b = picture(*P, W.astype(np.float32), H if glow else None, n, size, thick * size * size * 48 / points / 40, glow, soften=soften); A.append(a.astype(np.float16)); B.append(b.astype(np.float16)); last = [p.copy() for p in P]
    A, B, M = np.array(A), np.array(B), np.array(M)
    return A, B, M

def ball(rng, n, count, radius, at=(0.5, 0.5, 0.5), rough=0.35, squash=(1, 1, 1), hollow=0.0):
    p = rng.normal(size=(3, count)).astype(np.float32); p /= np.linalg.norm(p, axis=0); r = rng.uniform(hollow, 1, count) ** (1 / 3); lump = np.zeros(count)
    for _ in range(14): d = rng.normal(size=3); d /= np.linalg.norm(d); lump += np.sin(p.T @ d * rng.uniform(3, 9) + rng.uniform(0, 7))
    r = r * (1 + rough * lump / 3.7); return [((at[i] + p[i] * r * radius * squash[i]) * n).astype(np.float32) for i in range(3)]

def burst(air, rng, m):                                # thrown apart from the middle and slowed down by the water: dust, a small blast
    n = air.n; P = ball(rng, n, m, 0.10, rough=0.6); g = np.stack(np.meshgrid(*[np.arange(n)] * 3, indexing='ij')).astype(np.float32) / n - 0.5; r = np.sqrt((g ** 2).sum(0)) + 1e-4; e = air.eddies(rng, 0.25, 0.03, 1.2)
    air.v = [(1.3 * a) * np.exp(-(r / 0.2) ** 2) + 0.35 * a for a in e]; return P, 0.5 + rng.random(m), np.zeros(m, np.float32)
def ink(air, rng, m):                                  # a drop of dye drawn out into threads by slow, large whirls
    n = air.n; blobs = 9; P = [np.empty(m, np.float32) for _ in range(3)]
    for i, part in enumerate(np.array_split(np.arange(m), blobs)):
        q = ball(rng, n, len(part), rng.uniform(0.02, 0.06), 0.5 + rng.normal(0, 0.05, 3), 0.6, rng.uniform(0.3, 1.6, 3))
        for k in range(3): P[k][part] = q[k]
    air.v = [1.05 * a for a in air.eddies(rng, 0.55, 0.12, 2.2)]; return P, np.ones(m), np.zeros(m, np.float32)

def flame(frames=32, n=112, size=256, points=2500000, seed=9, life=17, steps=3, thick=1.0, glow=1.0):
    # A fire that goes on without an end: gas leaves a ragged ring at the foot, burns in thin sheets and is drawn upwards and together, through whirls that rise with it once round the box in a loop.
    rng = np.random.default_rng(seed); air = Air(n); E = air.eddies(rng, 0.40, 0.045, 1.5); a = rng.uniform(0, 2 * np.pi, points); ring = 0.145 * (1 + 0.30 * np.sin(2 * a + 1) + 0.22 * np.sin(5 * a)) * np.where(rng.random(points) < 0.8, rng.normal(1, 0.05, points), rng.random(points) ** 0.5)
    home = [((0.5 + ring * np.cos(a)) * n).astype(np.float32), ((0.06 + 0.05 * rng.random(points) ** 2) * n).astype(np.float32), ((0.5 + ring * np.sin(a)) * n).astype(np.float32)]; start = rng.uniform(0, frames, points).astype(np.float32); lives = (life * rng.uniform(0.65, 1.15, points) * (1 + 0.35 * np.sin(3 * a + 2))).astype(np.float32); P = [h.copy() for h in home]; A, B, M = [], [], []
    for f in range(-frames, frames):
        age = (f - start) % frames; new = age < 1
        for i in range(3): P[i][new] = home[i][new] + (3.05 * age[new] if i == 1 else 0)   # born at any time between two frames, not all at once: that would show as stripes
        k = np.clip(age / lives, 0, 1); W = ((1 - k) ** 0.8 * np.clip(age / 2.5, 0, 1)).astype(np.float32); H = (1.15 * (1 - k ** 1.6)).astype(np.float32); last = [p.copy() for p in P] if f >= 0 else None
        if f >= 0: x, y = picture(*P, W, H, n, size, thick * size * size * 48 / points / 40, glow, soften=0.5); A.append(x.astype(np.float16)); B.append(y.astype(np.float16))
        for s in range(steps):
            rise = (f + s / steps) / frames * n; at = [P[0], (P[1] - rise) % n, P[2]]; up = np.clip(P[1] / n, 0, 1); q = [take(E[i], *at) for i in range(3)]; swing = 0.25 + 1.5 * up
            P = [P[0] + (0.75 * swing * q[0] - 0.030 * (P[0] - 0.5 * n)) * 3 / steps, P[1] + ((1.0 + 2.6 * np.sqrt(up)) + 0.5 * q[1]) * 1.1 * 3 / steps / 3 * 1.6, P[2] + (0.75 * swing * q[2] - 0.030 * (P[2] - 0.5 * n)) * 3 / steps]; P = [p.astype(np.float32) for p in P]
        if last: M.append(moves(last, P, W, size // 4, n))
    A, B = np.array(A), np.array(B); foot = np.clip((np.arange(size) / size - 0.07) / 0.17, 0, 1); foot = (foot * foot * (3 - 2 * foot)).astype(np.float16)[None, :, None]; A[..., 3] *= foot; B[..., 3] *= foot   # it fades in at the foot, where flames are blue and faint
    return A, B, np.array(M)
def fireball(air, rng, m):                             # burning gas thrown apart, rolling over itself, going out from the outside inwards
    n = air.n; P = ball(rng, n, m, 0.12, (0.5, 0.42, 0.5), 0.5); g = np.stack(np.meshgrid(*[np.arange(n)] * 3, indexing='ij')).astype(np.float32) / n - 0.5; r = np.sqrt((g ** 2).sum(0)) + 1e-4; e = air.eddies(rng, 0.25, 0.03, 1.2)
    air.v = [(1.0 * a) * np.exp(-(r / 0.22) ** 2) + 0.25 * a for a in e]; d = np.sqrt(sum((P[i] / n - (0.5, 0.42, 0.5)[i]) ** 2 for i in range(3))) / 0.12; return P, 0.5 + rng.random(m), (1.25 - 0.45 * d * rng.uniform(0.5, 1.2, m)).astype(np.float32)

SETS = {
    'puff': lambda: around(40, seed=17, thick=0.8, fast=0.42, large=0.27, power=1.3, radius=0.20, rough=0.35),
    'puff-2': lambda: around(40, seed=8, thick=0.5, fast=0.5, power=1.5, squash=(1.15, 0.85, 1)),
    'burst': lambda: run(burst, 32, seed=5, warm=3, thick=1.0, steps=3, drag=0.012),
    'ink': lambda: run(ink, 40, seed=21, thick=0.5, steps=2, curl=0.02, points=4000000, size=384, soften=0.45, drag=0.012),
    'flame': lambda: flame(thick=0.6, glow=0.6),
    'fireball': lambda: run(fireball, 32, seed=14, warm=2, thick=1.0, steps=3, curl=0.10, lift=0.02, cool=0.990, drag=0.008, glow=0.9),
}
if __name__ == '__main__':
    to = sys.argv[1]; os.makedirs(to, exist_ok=True)
    for name in sys.argv[2:] or SETS: a, b, m = SETS[name](); np.savez_compressed(f'{to}/{name}.npz', light=a, more=b, move=m.astype(np.float16)); print(name, a.shape, float(np.abs(m).max()), 'cover at the edge', float(a[:, 0, :, 3].max()), float(a[:, :, 0, 3].max()), flush=True)
