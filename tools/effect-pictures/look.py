# A quick look at a series of water without the game: lit by a plain sky and a sun, over dark blue.   python look.py <file.npz> <out.png> [frames to show, 0,4,8 ...]
import sys, numpy as np
from PIL import Image
d = np.load(sys.argv[1]); f = d['frames'].astype(np.float32); pick = [int(x) for x in sys.argv[3].split(',')] if len(sys.argv) > 3 else range(0, len(f), max(1, len(f) // 12))
rows = []; row = []
for i in pick:
    a = f[i][::-1]; nx, ny, fine, c = np.moveaxis(a, -1, 0); nz = np.sqrt(np.clip(1 - nx * nx - ny * ny, 0, 1)); back = np.array([0.05, 0.16, 0.24])
    r = np.stack([2 * nz * nx, 2 * nz * ny, 2 * nz * nz - 1], -1); sky = np.clip(r[..., 1:2] * 0.5 + 0.5, 0, 1) * np.array([0.55, 0.75, 1.0]) + 0.05; F = 0.02 + 0.98 * (1 - nz) ** 5
    sun = np.array([0.4, 0.7, 0.6]); sun /= np.linalg.norm(sun); s = np.clip(r @ sun, 0, 1) ** 90 * 6; col = back * (1 - c[..., None]) + c[..., None] * (back * 1.15 * (1 - F[..., None]) + sky * (F[..., None] + 0.12) + s[..., None])
    col = col * (1 - 0.8 * fine[..., None]) + 0.8 * fine[..., None] * np.array([0.8, 0.88, 0.95]); row.append(np.clip(col, 0, 1) ** (1 / 2.2))
    if len(row) == 4: rows.append(np.concatenate(row, 1)); row = []
if row: rows.append(np.concatenate(row + [np.zeros_like(row[0])] * (4 - len(row)), 1))
Image.fromarray((np.concatenate(rows, 0) * 255).astype(np.uint8)).resize((1600, 400 * len(rows)), Image.LANCZOS).save(sys.argv[2])
