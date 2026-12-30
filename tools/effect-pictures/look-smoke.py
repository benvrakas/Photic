# A quick look at a series of smoke without the game, lit by a sun from the upper right and a sky.   python look-smoke.py <file.npz> <out.png> [frames]
import sys, numpy as np
from PIL import Image
d = np.load(sys.argv[1]); A = d['light'].astype(np.float32); B = d['more'].astype(np.float32); pick = [int(x) for x in sys.argv[3].split(',')] if len(sys.argv) > 3 else np.linspace(0, len(A) - 1, 8).astype(int); tone = np.array([float(x) for x in sys.argv[4].split(',')]) if len(sys.argv) > 4 else np.array([.75, .75, .75])
row = []; rows = []
for i in pick:
    a, b = A[i][::-1], B[i][::-1]; L = (a[..., 0:1] * 0.45 + a[..., 2:3] * 0.6 + b[..., 1:2] * 0.35) * np.array([1.5, 1.3, 1.05]) + (a[..., 2:3] * 0.5 + (a[..., 0:1] + a[..., 1:2]) * 0.2 + b[..., 0:1] * 0.1) * np.array([0.35, 0.5, 0.7]); c = a[..., 3:4]; col = np.array([0.05, 0.16, 0.24]) * (1 - c) + c * L * tone
    h = b[..., 3:4]; col = col + h * np.array([6, 2.0, 0.5]) * h; col = np.clip(col / (1 + 0.15 * col), 0, 1); row.append(col ** (1 / 2.2))
    if len(row) == 4: rows.append(np.concatenate(row, 1)); row = []
if row: rows.append(np.concatenate(row + [np.zeros_like(row[0])] * (4 - len(row)), 1))
Image.fromarray((np.concatenate(rows, 0) * 255).astype(np.uint8)).resize((1600, 400 * len(rows)), Image.LANCZOS).save(sys.argv[2])
