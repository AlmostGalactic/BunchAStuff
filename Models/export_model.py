"""Exports the car (body with its four wheels on) as standard 3D files, for editing or use elsewhere.

usage: python export_model.py <out_dir>
Writes car.vox (MagicaVoxel, one voxel per cube) and car.obj + car.mtl (metres, 4 cm cubes, one material per colour,
only the outside faces, Y up, the car facing +Z).
"""
import os
import struct
import sys

import numpy as np

HERE = os.path.dirname(os.path.abspath(__file__))
sys.argv = [sys.argv[0], HERE, HERE] + sys.argv[1:]
source = open(os.path.join(HERE, 'car.py')).read().split("if __name__ == '__main__':")[0]
exec(source)  # builds grid, wheel, PALETTE, KEYS, X0, axle positions

VOXEL = 0.04
out = sys.argv[3] if len(sys.argv) > 3 else os.path.join(HERE, 'export')
os.makedirs(out, exist_ok=True)

# ---- the body with the wheels mounted (one cube of room below for the tyres)
LIFT = 1
car = np.zeros((W, H + LIFT, L), dtype=np.uint8)
car[:, LIFT:, :] = grid
for az in (REAR_AXLE, FRONT_AXLE):
    for right in (True, False):
        w = wheel if right else wheel[::-1]
        x0 = X0 + 16 if right else X0 - 22
        y0, z0 = AXLE_Y - 9 + LIFT, az - 9
        for xi, yi, zi in np.argwhere(w > 0):
            car[x0 + xi, y0 + yi, z0 + zi] = w[xi, yi, zi]

def rgb(key):
    v = PALETTE[key][0]
    return (v >> 16) & 255, (v >> 8) & 255, v & 255

# ---- MagicaVoxel .vox (Z up there: our x, z, y)
def write_vox(path):
    sx, sy, sz = car.shape[0], car.shape[2], car.shape[1]
    cells = np.argwhere(car > 0)
    xyzi = b''.join(struct.pack('<BBBB', x, z, y, car[x, y, z]) for x, y, z in cells)
    size = b'SIZE' + struct.pack('<ii', 12, 0) + struct.pack('<iii', sx, sy, sz)
    voxels = b'XYZI' + struct.pack('<ii', 4 + len(xyzi), 0) + struct.pack('<i', len(cells)) + xyzi
    palette = bytearray()
    for i in range(256):                      # entry i is colour index i + 1
        key = KEYS[i] if i < len(KEYS) else None
        palette += bytes(rgb(key)) + b'\xff' if key else b'\x00\x00\x00\xff'
    rgba = b'RGBA' + struct.pack('<ii', 1024, 0) + bytes(palette)
    children = size + voxels + rgba
    with open(path, 'wb') as f:
        f.write(b'VOX ' + struct.pack('<i', 150) + b'MAIN' + struct.pack('<ii', 0, len(children)) + children)

# ---- Wavefront .obj + .mtl
FACES = {  # normal: four corners (cube from 0 to 1), counter-clockwise seen from outside
    (1, 0, 0): [(1, 0, 0), (1, 1, 0), (1, 1, 1), (1, 0, 1)],
    (-1, 0, 0): [(0, 0, 1), (0, 1, 1), (0, 1, 0), (0, 0, 0)],
    (0, 1, 0): [(0, 1, 0), (0, 1, 1), (1, 1, 1), (1, 1, 0)],
    (0, -1, 0): [(0, 0, 0), (1, 0, 0), (1, 0, 1), (0, 0, 1)],
    (0, 0, 1): [(1, 0, 1), (1, 1, 1), (0, 1, 1), (0, 0, 1)],
    (0, 0, -1): [(0, 0, 0), (0, 1, 0), (1, 1, 0), (1, 0, 0)],
}

def write_obj(path):
    sx, sy, sz = car.shape
    padded = np.zeros((sx + 2, sy + 2, sz + 2), dtype=np.uint8)
    padded[1:-1, 1:-1, 1:-1] = car
    vertices, index = [], {}
    by_key = {k: [] for k in KEYS}
    def vertex(p):
        if p not in index:
            index[p] = len(vertices) + 1
            vertices.append(p)
        return index[p]
    for x, y, z in np.argwhere(car > 0):
        key = KEYS[car[x, y, z] - 1]
        for (dx, dy, dz), corners in FACES.items():
            if padded[x + 1 + dx, y + 1 + dy, z + 1 + dz]:
                continue
            by_key[key].append([vertex((x + cx, y + cy, z + cz)) for cx, cy, cz in corners])
    name = os.path.splitext(os.path.basename(path))[0]
    with open(os.path.join(os.path.dirname(path), name + '.mtl'), 'w') as m:
        for k in KEYS:
            r, g, b = (c / 255 for c in rgb(k))
            m.write(f'newmtl c_{ord(k)}_{k}\nKd {r:.4f} {g:.4f} {b:.4f}\n')
            if PALETTE[k][1]:
                m.write(f'Ke {r:.4f} {g:.4f} {b:.4f}\n')
            m.write('\n')
    with open(path, 'w') as f:
        f.write(f'# Bunch-A-Stuff! car, {VOXEL * 100:.0f} cm voxels, metres, Y up, facing +Z\nmtllib {name}.mtl\no Car\n')
        for x, y, z in vertices:
            f.write(f'v {(x - X0 - 0.5) * VOXEL:.4f} {(y - LIFT) * VOXEL:.4f} {(z - L / 2) * VOXEL:.4f}\n')
        for k in KEYS:
            if by_key[k]:
                f.write(f'usemtl c_{ord(k)}_{k}\n')
                for quad in by_key[k]:
                    f.write('f ' + ' '.join(map(str, quad)) + '\n')
    return len(vertices), sum(len(v) for v in by_key.values())

write_vox(os.path.join(out, 'car.vox'))
v, f = write_obj(os.path.join(out, 'car.obj'))
print(f'car.vox: {int((car > 0).sum())} voxels; car.obj: {v} vertices, {f} faces -> {out}')
