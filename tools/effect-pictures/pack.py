# Packs the made series into the one file the mod loads (photic.pictures): BC7, BC5 for movement, with smaller copies of each frame.
#   python pack.py <folder with .npz> <photic.pictures>
# File: 'PHPICS', its version (FileVersion in src/Photic/Flat.cs), text table with its length in front, then the pictures one after the other, each frame with all its sizes.
#   array <name> <format 7 or 5> <width> <sizes> <frames>      series <name> <array> <first frame> <frames> <widest movement>
import sys, os, re, struct, numpy as np, etcpak
from scipy.ndimage import map_coordinates, zoom
VERSION = int(re.search(r'FileVersion = (\d+)', open(os.path.join(os.path.dirname(os.path.abspath(__file__)), '../../src/Photic/Flat.cs'), encoding='utf8').read()).group(1))
FINE = ('water-lump', 'water-lump-2', 'water-tongue', 'spray-lump', 'spray-lump-2', 'spray-tongue', 'ink'); FINE_SIZE, SOFT_SIZE = 384, 256
# Every second picture of these is left out, the movement carries over the gap: the one left out, worked out from its neighbours, cannot be told from the real one. Not so with flame (its tongues show double) and with water that tears.
HALF = {'puff': True, 'puff-2': True, 'burst': False, 'fireball': False, 'ink': False}      # True: goes round without an end
def over_two(m, loop):                                  # the first way, then the second from where that ended
    n, g = len(m), m.shape[1]; Y, X = np.mgrid[0:g, 0:g].astype(np.float32); out = []
    for i in range(0, n, 2):
        a, b = m[i], m[(i + 1) % n]
        if i + 1 < n or loop: a = a + np.stack([map_coordinates(b[..., k], [Y + a[..., 1] * g, X + a[..., 0] * g], order=1, mode='nearest') for k in (0, 1)], -1)
        out.append(a)
    return np.stack(out)
def sized(a, n):
    if a.shape[1] == n: return a
    k = a[..., -1:]; a = np.concatenate([a[..., :-1] * k, k], -1) if a.shape[-1] == 4 else a; a = zoom(a, (1, n / a.shape[1], n / a.shape[2], 1), order=1, grid_mode=True, mode='nearest')
    return np.concatenate([a[..., :-1] / np.maximum(a[..., -1:], 1e-4), a[..., -1:]], -1) if a.shape[-1] == 4 else a
def halve(a): return (a[0::2, 0::2] + a[1::2, 0::2] + a[0::2, 1::2] + a[1::2, 1::2]) / 4
def bled(f):                                            # what lies beside the cover gets the values next to it, so that no dark edge comes in
    from scipy.ndimage import gaussian_filter as g
    c = f[..., 3:]; s = g(f[..., :3] * c, (4, 4, 0)) / (g(c, (4, 4, 0)) + 1e-5); k = np.clip(c * 20, 0, 1); return np.concatenate([f[..., :3] * k + s * (1 - k), c], -1)
def frames(a, code, weight=None):
    out = []; n = a.shape[1]; sizes = int(np.log2(n / 4)) + 1 if code == 7 else int(np.log2(n / 4)) + 1
    for i, f in enumerate(a.astype(np.float32)):
        w = (weight[i] if weight is not None else f[..., 3:]) + 1e-4
        for m in range(sizes):
            if f.shape[0] % 4: raise SystemExit('size')
            b = (np.clip(f, 0, 1) * 255 + 0.5).astype(np.uint8); h = f.shape[0]
            if code == 7: out.append(etcpak.compress_bc7(b.tobytes(), h, h))
            else: q = np.zeros((h, h, 4), np.uint8); q[..., :2] = b[..., :2]; q[..., 3] = 255; out.append(etcpak.compress_bc5(q.tobytes(), h, h))
            if m < sizes - 1 and (h // 2) % 4 == 0: p = halve(f * np.concatenate([w] * (f.shape[2] - 1) + [np.ones_like(w)], -1) if code == 7 else f); w2 = halve(w); f = np.concatenate([p[..., :-1] / w2, p[..., -1:]], -1) if code == 7 else p; w = w2
            else: return_sizes = m + 1; break
    return b''.join(out), return_sizes
def main(src, dst):
    names = [n[:-4] for n in sorted(os.listdir(src)) if n.endswith('.npz')]; table = []; data = []; arrays = {}
    def add(arr, code, a, weight=None): b, s = frames(a, code, weight); q = arrays.setdefault(arr, [code, a.shape[1], s, 0, []]); q[3] += len(a); q[4].append(b)
    for n in names:
        d = dict(np.load(f'{src}/{n}.npz')); d.update({k: over_two(v.astype(np.float32), HALF[n]) if k == 'move' else v[::2] for k, v in d.items()} if n in HALF else {}); fine = n in FINE; S = FINE_SIZE if fine else SOFT_SIZE; mv = d['move'].astype(np.float32); wide = float(np.abs(mv).max()) + 1e-6; mv = zoom(mv, (1, S // 4 / mv.shape[1], S // 4 / mv.shape[2], 1), order=1) if mv.shape[1] != S // 4 else mv
        if 'frames' in d: a = d['frames'].astype(np.float32); a[..., :2] = a[..., :2] * 0.5 + 0.5
        elif fine: l, b = d['light'].astype(np.float32), d['more'].astype(np.float32); a = np.stack([(l[..., 0] - l[..., 1]) * 0.5 + 0.5, (l[..., 2] - b[..., 0]) * 0.5 + 0.5, b[..., 1], l[..., 3]], -1)   # ink: which way it is turned, light from the front, cover
        else: a = d['light'].astype(np.float32)
        a = np.stack([bled(f) for f in a]); arr = 'fine' if fine else 'soft'; first = arrays[arr][3] if arr in arrays else 0; add(arr, 7, sized(a, S))
        if not fine: m = d['more'].astype(np.float32); cov = a[..., 3:]; m = np.concatenate([bled(np.concatenate([f[..., :3], c], -1))[None] for f, c in zip(m, cov)])[..., :3]; add('soft-more', 7, sized(np.concatenate([m, d['more'][..., 3:].astype(np.float32)], -1), S), cov)
        add(arr + '-move', 5, mv / wide * 0.5 + 0.5); table.append(f'series {n} {arr} {first} {len(a)} {wide:.6f}'); print(n, a.shape, flush=True)
    head = ''
    for k, (code, w, s, c, b) in arrays.items(): head += f'array {k} {code} {w} {s} {c}\n'; data += b
    head = (head + '\n'.join(table) + '\n').encode()
    with open(dst, 'wb') as o: o.write(b'PHPICS' + struct.pack('<i', VERSION) + struct.pack('<i', len(head)) + head); [o.write(b) for b in data]
    print(head.decode(), os.path.getsize(dst) / 1e6, 'MB')
if __name__ == '__main__': main(*sys.argv[1:3])
