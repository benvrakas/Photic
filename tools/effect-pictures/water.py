# Torn water: a thin sheet that is thrown, bulges, gets holes, runs together into threads and breaks into drops, as real sheets do (holes grow until only
# the borders between them are left, and those bead up). No simulation of forces: every bit of water follows a formula, so its movement from frame to frame is known exactly.
# Writes <out>/<name>.npz: frames (count, size, size, 4): slope across, slope up, share of fine white spray, cover; move (count, size/4, size/4, 2): in widths of the picture per frame.
#   python water.py <out folder> [name ...]
import sys, os, numpy as np, numba as nb
from scipy.ndimage import gaussian_filter, map_coordinates
SIZE = 512

def smooth(rng, p, scale, n=3):                       # smooth noise at places p (k, 2): a few random waves of each length
    r = np.zeros(len(p))
    for o in range(n):
        for _ in range(6):
            a = rng.uniform(0, 2 * np.pi); k = scale * 2 ** o * rng.uniform(0.7, 1.3); r += np.sin((p[:, 0] * np.cos(a) + p[:, 1] * np.sin(a)) * k + rng.uniform(0, 7)) / 2 ** o / 2.4
    return r

@nb.njit(parallel=True, fastmath=True, cache=True)
def cells(p, seeds):                                  # for each bit: its hole, how far out it lies in it (1 = at the border), and the place on the border it is pushed to
    n = len(p); c = np.empty(n, np.int64); x = np.empty(n); e = np.empty((n, 2))
    for i in nb.prange(n):
        b = 1e9; k = 0
        for j in range(len(seeds)):
            d = (p[i, 0] - seeds[j, 0]) ** 2 + (p[i, 1] - seeds[j, 1]) ** 2
            if d < b: b = d; k = j
        dx = p[i, 0] - seeds[k, 0]; dy = p[i, 1] - seeds[k, 1]; r = np.sqrt(dx * dx + dy * dy) + 1e-9; dx /= r; dy /= r; edge = 0.3                  # no hole gets larger: those at the outside have no neighbour there and would throw their rim far away
        for j in range(len(seeds)):
            if j == k: continue
            sx = seeds[j, 0] - seeds[k, 0]; sy = seeds[j, 1] - seeds[k, 1]; q = dx * sx + dy * sy
            if q > 1e-9: edge = min(edge, 0.5 * (sx * sx + sy * sy) / q)
        c[i] = k; x[i] = min(r / edge, 1); e[i, 0] = seeds[k, 0] + dx * edge; e[i, 1] = seeds[k, 1] + dy * edge
    return c, x, e

@nb.njit(parallel=True, fastmath=True, cache=True)
def nearest(p, q):
    r = np.empty(len(p), np.int64)
    for i in nb.prange(len(p)):
        b = 1e9
        for j in range(len(q)):
            d = (p[i, 0] - q[j, 0]) ** 2 + (p[i, 1] - q[j, 1]) ** 2
            if d < b: b = d; r[i] = j
    return r

@nb.njit(fastmath=True, cache=True)
def splat(t, x, y, w):
    n = t.shape[0]
    for i in range(len(x)):
        fx = x[i] - 0.5; fy = y[i] - 0.5; ix = int(np.floor(fx)); iy = int(np.floor(fy))
        if ix < 0 or iy < 0 or ix >= n - 1 or iy >= n - 1: continue
        fx -= ix; fy -= iy; t[iy, ix] += w[i] * (1 - fx) * (1 - fy); t[iy, ix + 1] += w[i] * fx * (1 - fy); t[iy + 1, ix] += w[i] * (1 - fx) * fy; t[iy + 1, ix + 1] += w[i] * fx * fy

def step(a, b, x): x = np.clip((x - a) / (b - a), 0, 1); return x * x * (3 - 2 * x)

def drawn(T, H, T2):                                    # thickness, height of the skin in pixels and fine spray, at twice the size, as one frame
    gy, gx = np.gradient(H); z = 1 / np.sqrt(1 + gx * gx + gy * gy); cover = np.clip(T * 2.2, 0, 1); small = lambda a: a.reshape(SIZE, 2, SIZE, 2).mean((1, 3)); ca = small(cover) + 1e-6
    return np.stack([small(-gx * z * cover) / ca, small(-gy * z * cover) / ca, small(1 - np.exp(-T2)), ca], -1)

def make(seed, frames=24, holes=70, bits=1500000, kind='lump', fine=26000, grow=1.0):
    rng = np.random.default_rng(seed); S = SIZE * 2                       # drawn at twice the size
    i = np.arange(bits); a = i * 2.399963229728653 % (2 * np.pi); r = np.sqrt((i + 0.5) / bits); p = np.stack([r * np.cos(a), r * np.sin(a)], 1)
    rim = 0.8 + 0.22 * smooth(rng, np.stack([np.cos(a), np.sin(a)], 1), 2.2); p *= rim[:, None]                      # ragged outline
    tries = rng.uniform(-1.4, 1.4, (holes * 12, 2)); often = np.exp(2.6 * smooth(rng, tries, 1.8, 2)); seeds = tries[rng.uniform(size=len(tries)) < often / np.sort(often)[-holes * 2:].mean()][:holes]; holes = len(seeds) # small holes in some places, large ones in others
    seeds = seeds[np.argsort(rng.uniform(size=holes) + 0.3 * np.hypot(*seeds.T))]
    c, x, e = cells(p, seeds); holes = len(seeds)
    born = rng.uniform(0.02, 0.42, holes) + 0.15 * (1 - np.clip(np.hypot(*seeds.T), 0, 1)); fast = rng.uniform(2.5, 6, holes)      # holes open at the thin outside first
    # Beads: drops the threads gather into. Where on the borders, from the bits themselves.
    N = 1300; beads = e[rng.integers(0, bits, N)] + rng.normal(0, 0.006, (N, 2)); off = rng.normal(0, 1, (N, 2)) * rng.gamma(1.3, 0.09, N)[:, None]; near = nearest(e, beads); mass = np.bincount(near, minlength=len(beads)) / bits
    
    size = np.cbrt(np.clip(mass * N, 0.02, 6)) * 0.0125 * rng.lognormal(-0.12, 0.45, N); pinch = rng.uniform(0.30, 0.85, len(beads)); wobble = rng.uniform(0, 7, len(beads))
    ball = rng.normal(size=(bits, 3)); ball *= (rng.uniform(0, 1, bits) ** (1 / 3) / np.linalg.norm(ball, axis=1))[:, None]
    # How each place of the sheet flies: outwards, unevenly, bulging towards the eye or away.
    def fly(q, t):
        go = 1 - np.exp(-1.7 * t); u = 0.16 * smooth(np.random.default_rng(seed + 1), q, 1.6, 2) + 0.035 * smooth(np.random.default_rng(seed + 3), q, 9, 1); v = 0.16 * smooth(np.random.default_rng(seed + 2), q, 1.6, 2) + 0.035 * smooth(np.random.default_rng(seed + 4), q, 9, 1); d = np.hypot(q[:, 0], q[:, 1])
        if kind == 'lump': X = q[:, 0] * (0.22 + 0.60 * go) + u * (0.3 + go); Y = q[:, 1] * (0.18 + 0.52 * go) + v * (0.3 + go); X *= grow; Y *= grow
        else:                                                              # a tongue thrown up from below, wide at the top
            h = (q[:, 1] + 1.3) / 2.6; X = q[:, 0] * (0.16 + 0.55 * go * h) + u * go * h; Y = -0.92 + h * (0.35 + 1.45 * go) + 0.8 * v * go * h - 0.35 * t * t
        return X, Y
    uneven = 1 + 0.55 * smooth(rng, e, 14, 1); ripple = 1 + 0.35 * smooth(rng, p, 24, 2); fp = rng.integers(0, bits, fine); fv = rng.normal(0, 1, (fine, 2)) * rng.gamma(1.2, 0.16, fine)[:, None]; fb = rng.uniform(0, 0.75, fine) ** 1.2; fs = rng.gamma(1.5, 0.5, fine)
    out = np.zeros((frames, SIZE, SIZE, 4), np.float32); move = np.zeros((frames, SIZE // 4, SIZE // 4, 2), np.float32); last = None
    for f in range(frames + 1):
        t = f / frames; h = np.clip((t - born[c]) * fast[c], 0, 1); h = 1 - (1 - h) ** 1.6; y = 1 - (1 - h) * (1 - x); q = seeds[c] + (e - seeds[c]) * y[:, None]
        k = step(0, 0.16, t - pinch[near]) * step(0.75, 1, h); gone = k[:, None]; q = q * (1 - gone) + beads[near] * gone; X, Y = fly(q, t); dt = np.maximum(t - pinch[near], 0); X += off[near, 0] * dt; Y += off[near, 1] * dt - 0.12 * dt * dt
        thread = 0.0068 * step(0.6, 1, y) * uneven; wide = thread * (1 - k) + size[near] * k; X = X + ball[:, 0] * wide * (1 + 0.18 * k * np.sin(t * 25 + wobble[near])); Y = Y + ball[:, 1] * wide * (1 - 0.18 * k * np.sin(t * 25 + wobble[near]))
        if last is not None:
            g = SIZE // 4; m = np.zeros((3, g, g)); px, py = (last[0] * 0.5 + 0.5) * g, (last[1] * 0.5 + 0.5) * g
            for i, w in enumerate((np.ones(bits), X - last[0], Y - last[1])): splat(m[i], px[::3], py[::3], w[::3])
            m = [gaussian_filter(z, 1.5) + 0.002 * gaussian_filter(z, 12) for z in m]; move[f - 1] = np.stack([m[1], m[2]], -1) / (m[0][..., None] + 1e-9) * 0.5
        if f == frames: break
        last = (X.copy(), Y.copy()); T = np.zeros((S, S)); splat(T, (X * 0.5 + 0.5) * S, (Y * 0.5 + 0.5) * S, ripple); T *= (S * S / 4) / bits                             # 1 = a sheet spread over the whole -1..1 square
        T = gaussian_filter(T, 1.8); H = np.sqrt(np.maximum(T, 0)) * 0.05 * S / 2                                                                               # height of its skin in pixels
        T2 = np.zeros((S, S)); on = t > fb; dt = t - fb; bx, by = fly(p[fp], t); FX = bx + fv[:, 0] * np.maximum(dt, 0); FY = by + fv[:, 1] * np.maximum(dt, 0) - (0.25 * np.maximum(dt, 0) ** 2)
        splat(T2, (FX[on] * 0.5 + 0.5) * S, (FY[on] * 0.5 + 0.5) * S, fs[on] * np.exp(-1.2 * dt[on])); T2 = gaussian_filter(T2, 0.9) * 1.1 + gaussian_filter(T2, 7) * 1.0
        out[f] = drawn(T, H, T2)
    return out, move

def torn(src, seed, sheets=11, frames=18, kind='lump'):
    # A large splash: many torn sheets (make) of all sizes, each on a way of its own, thrown out of one place, and the fine spray between them.
    rng=np.random.default_rng(seed); g=(np.arange(SIZE)+.5)/SIZE*2-1; X,Y=np.meshgrid(g,g); out=np.zeros((frames,SIZE,SIZE,4),np.float32); q=SIZE//4; gm=(np.arange(q)+.5)/q*2-1; Xm,Ym=np.meshgrid(gm,gm); move=np.zeros((frames,q,q,2),np.float32)
    full=kind=='lump'; parts=[]
    for k in range(sheets):
        big=k<sheets//3; a=rng.uniform(0,2*np.pi) if full else np.pi/2+np.clip(rng.normal(0,.42),-.9,.9); far=rng.uniform(.18,.42) if big else rng.uniform(.30,.68); size=rng.uniform(.38,.52) if big else rng.uniform(.15,.32)
        if not full: far*=1.75
        parts.append(dict(s=rng.integers(len(src)),a=a,far=far,size=size,long=rng.uniform(1.0,1.7),turn=a-np.pi/2+rng.normal(0,.5),spin=rng.normal(0,.35),off=int(rng.integers(3,24-frames+1)),flip=rng.choice([-1,1]),frm=rng.normal(0,.055,2)*(1 if full else np.array([3.0,.5]))+(0 if full else np.array([0,-.72])),fall=(.10 if full else .55)*rng.uniform(.8,1.2)))
    def pose(p,t):
        go=1-np.exp(-2.6*t); d=np.array([np.cos(p['a']),np.sin(p['a'])]); c=p['frm']+d*p['far']*go*1.05; c=c-np.array([0,p['fall']*t*t]); s=p['size']*(.55+.45*go); r=p['turn']+p['spin']*t; R=np.array([[np.cos(r),-np.sin(r)],[np.sin(r),np.cos(r)]]); return c,R@np.diag([s*p['flip'],s*p['long']])
    for f in range(frames):
        t=(f+.6)/frames; A=np.zeros((SIZE,SIZE)); N=np.zeros((SIZE,SIZE,2)); F=np.zeros((SIZE,SIZE)); W=np.full((q,q),1e-6); M=np.zeros((q,q,2))
        for p in parts:
            c,B=pose(p,t); c2,B2=pose(p,t+1/frames); I=np.linalg.inv(B); fr,mv=src[p['s']]; i=min(f+p['off'],23)
            u=I[0,0]*(X-c[0])+I[0,1]*(Y-c[1]); v=I[1,0]*(X-c[0])+I[1,1]*(Y-c[1]); at=[(v*.5+.5)*SIZE-.5,(u*.5+.5)*SIZE-.5]; big=abs(np.linalg.det(B))**.5; soft=max(0,.45/big-.55)*.8
            def look(z): return map_coordinates(gaussian_filter(z,soft) if soft>.3 else z,at,order=1,cval=0)
            a=fr[i,...,3]; ca=look(a); sx=look(fr[i,...,0]*a); sy=look(fr[i,...,1]*a); fi=look(fr[i,...,2])*.55; R=B/np.linalg.norm(B,axis=0)
            n=np.stack([R[0,0]*sx+R[0,1]*sy,R[1,0]*sx+R[1,1]*sy],-1); N=N*(1-ca[...,None])+n; A=A+ca-A*ca; F=1-(1-F)*(1-fi)
            um=I[0,0]*(Xm-c[0])+I[0,1]*(Ym-c[1]); vm=I[1,0]*(Xm-c[0])+I[1,1]*(Ym-c[1]); am=[(vm*.5+.5)*q-.5,(um*.5+.5)*q-.5]; wm=map_coordinates(gaussian_filter(a.reshape(q,4,q,4).mean((1,3)),1.2),am,order=1)+.0; mx=map_coordinates(mv[i,...,0],am,order=1)*2; my=map_coordinates(mv[i,...,1],am,order=1)*2
            px=c2[0]+B2[0,0]*(um+mx)+B2[0,1]*(vm+my)-Xm; py=c2[1]+B2[1,0]*(um+mx)+B2[1,1]*(vm+my)-Ym; w=wm+1e-4*np.exp(-(um**2+vm**2)); W+=w; M+=np.stack([px,py],-1)*w[...,None]*.5
        dense=gaussian_filter(A,9); F=1-(1-F)*np.exp(-(gaussian_filter(A,2.5)*.20+dense**2*.2)*(.4+t)); m=np.clip((1-np.maximum(np.abs(X),np.abs(Y)))/.12,0,1); m=m*m*(3-2*m); A*=m; F*=m
        out[f]=np.stack([N[...,0]/(A+1e-6)*m,N[...,1]/(A+1e-6)*m,F,A],-1); mv_=M/W[...,None]; move[f]=np.stack([gaussian_filter(mv_[...,0],1),gaussian_filter(mv_[...,1],1)],-1)
    return out,move

SETS = {'water-lump': dict(seed=11, kind='lump', holes=130, grow=1.35), 'water-lump-2': dict(seed=27, kind='lump', holes=220), 'water-tongue': dict(seed=5, kind='tongue', holes=200)}
TORN = {'spray-lump': dict(seed=12, kind='lump'), 'spray-lump-2': dict(seed=3, kind='lump'), 'spray-tongue': dict(seed=4, kind='tongue')} # put together from the three series above, which must lie in the folder
if __name__ == '__main__':
    to = sys.argv[1]; os.makedirs(to, exist_ok=True)
    for n in sys.argv[2:] or [*SETS, *TORN]:
        f, m = make(**SETS[n]) if n in SETS else torn([(d['frames'].astype(np.float32), d['move'].astype(np.float32)) for d in (np.load(f'{to}/{w}.npz') for w in SETS)], **TORN[n]); np.savez_compressed(f'{to}/{n}.npz', frames=f.astype(np.float16), move=m.astype(np.float16)); print(n, f.shape, float(np.abs(m).max()))
