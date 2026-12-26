# Paints the night lights for the inside of the floating city, on the same layout as FC_Interior_AlbedoTransparency (2048).
import sys, numpy as np
from PIL import Image, ImageFilter
src, out = sys.argv[1:3]
a = np.asarray(Image.open(src).convert('RGB')).astype(np.float32) / 255
rng = np.random.default_rng(7); N = 2048
e = np.zeros((N, N, 3), np.float32)
warm, amber, cool = np.array([1, .80, .55]), np.array([1, .62, .30]), np.array([.80, .90, 1])
# windows: cells of 16 x 32 pixels in the lower half; homes light one to four windows together
lum = a.mean(2)
for r in range(32):
    busy, c = rng.uniform(.12, .28), 0
    while c < 128:
        n = int(rng.integers(1, 5)); lit = rng.random() < busy
        if lit:
            col = [warm, amber, cool][rng.choice(3, p=[.68, .2, .12])] * rng.choice([.35, .6, .85, 1.0], p=[.25, .3, .25, .2])
            for k in range(c, min(c + n, 128)):
                if rng.random() < .12: continue
                y, x = 1024 + r * 32 + 6, k * 16 + 2
                e[y:y + 16, x:x + 14] = col * rng.uniform(.8, 1) * (lum[y:y + 16, x:x + 14, None] < .5)
        c += n
# park: lamps along the paths, each with its pool of light
def lamps(y0, y1, x0, x1, mask, gap, power, pool):
    pts = np.argwhere(mask); rng.shuffle(pts); keep = []
    for p in pts:
        if all((p[0] - q[0]) ** 2 + (p[1] - q[1]) ** 2 > gap * gap for q in keep): keep.append(p)
    yy, xx = np.mgrid[0:y1 - y0, 0:x1 - x0].astype(np.float32); g = np.zeros((y1 - y0, x1 - x0), np.float32); d = g.copy()
    for y, x in keep:
        s = (yy - y) ** 2 + (xx - x) ** 2
        g += np.exp(-s / (2 * pool * pool)); d = np.maximum(d, np.clip(1.6 - np.sqrt(s) / 3.2, 0, 1))
    e[y0:y1, x0:x1] += (a[y0:y1, x0:x1] * np.minimum(g, 1.2)[..., None] * power + d[..., None]) * warm
    return len(keep)
pk = a[:1024, :1024]
path = (pk[..., 0] > .50) & (abs(pk[..., 0] - pk[..., 1]) < .08) & (pk[..., 2] > .42)
print('park lamps', lamps(0, 1024, 0, 1024, path, 84, .8, 24))
# roofs: a lamp here and there
for x0, y0, x1, y1 in [(1045, 22, 1512, 488), (1560, 22, 2028, 488), (1045, 535, 1512, 1000)]:
    m = np.zeros((y1 - y0, x1 - x0), bool); m[40:-40, 40:-40] = True
    lamps(y0, y1, x0, x1, m, 280, .45, 45)
# streets between the rows
st = np.zeros((190, 512), bool); st[95, 20::4] = True
lamps(768, 958, 1536, 2048, st, 110, 2.2, 34)
e[768:958, 1536:2048] += .05 * warm
Image.fromarray((np.clip(e, 0, 1) * 255).astype(np.uint8)).save(out)
