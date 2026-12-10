"""Builds the car's voxel model (4 cm voxels), renders previews, and exports it for the mod.

usage: python car.py <out_dir_for_previews> <models_dir>
Grid: x across (-22..22), y up from the ground (0..37), z along the car (0 = rear bumper .. 104 = front bumper).
"""
import sys
import numpy as np
from PIL import Image, ImageDraw

W, H, L = 45, 40, 105            # x, y, z extents
X0 = 22                           # x index of the centre line
grid = np.zeros((W, H, L), dtype=np.uint8)   # 0 empty, else palette index

PALETTE = {  # key: (rgb, glow)
    'P': (0x8f1a1f, False),  # paint: deep red
    'p': (0x5e1013, False),  # panel gaps, door seams
    'q': (0xa8262c, False),  # paint highlight (shoulder line)
    'K': (0x1c1d20, False),  # black plastic trim
    'k': (0x2c2e32, False),  # grille mesh
    'G': (0x16212a, False),  # glass
    'g': (0x34495a, False),  # glass reflection
    'C': (0xb4b9bf, False),  # chrome / silver
    'H': (0x3a3d42, False),  # light housing
    'L': (0xf4f1e6, True),   # headlight
    'D': (0xcfe6ff, True),   # daytime running light strip
    'T': (0xd0141c, True),   # tail light
    't': (0x6e0c10, False),  # tail light surround / reflectors
    'O': (0xff8c1a, True),   # indicator
    'W': (0xe8e8e2, False),  # number plate
    'w': (0x2a2a2a, False),  # plate text
    'R': (0x18191b, False),  # tyre
    'r': (0x26272a, False),  # tyre tread / sidewall
    'S': (0xa9aeb5, False),  # rim
    's': (0x6f747b, False),  # rim shadow
    'B': (0x4a4c50, False),  # brake disc
    'X': (0xb0141a, False),  # brake caliper
}
KEYS = list(PALETTE)
IDX = {k: i + 1 for i, k in enumerate(KEYS)}

def interp(points, v):
    xs, ys = zip(*points)
    return float(np.interp(v, xs, ys))

TOP = [(0, 12), (1, 18), (2, 20), (4, 23), (7, 29), (10, 33.5), (14, 35.2), (30, 36), (50, 35.6), (57, 34.6),
       (62, 31), (68, 27), (74, 23.6), (80, 22.6), (92, 21.6), (99, 20.4), (102, 18), (103.5, 15), (104, 11)]
BOTTOM = [(0, 7), (2, 4), (102, 4), (104, 7)]
BELT = [(8, 23.2), (40, 23.0), (74, 22.4)]          # bottom edge of the side windows
REAR_AXLE, FRONT_AXLE, AXLE_Y, WHEEL_R = 19, 84, 8, 8

def top(z): return interp(TOP, z)
def bottom(z): return interp(BOTTOM, z)
def belt(z): return interp(BELT, z)

def half_width(z, y):
    hw = 22.0
    b = belt(z)
    if y > b:                         # the glasshouse leans in
        hw -= (y - b) * 0.42
    if y < 8:                         # tucked under
        hw -= (8 - y) * 0.45
    if z > 95:                        # rounded nose (seen from above)
        hw -= ((z - 95) / 9.0) ** 2 * 6.5
    if z < 7:                         # rounded tail
        hw -= ((7 - z) / 7.0) ** 2 * 4.5
    d = top(z) - y                    # rounded roof and hood edges
    if d < 2.5:
        hw -= (2.5 - d) * 1.1
    return hw

# ---- the shell
for zi in range(L):
    t, bo = top(zi), bottom(zi)
    for yi in range(H):
        if yi < bo or yi > t:
            continue
        hw = half_width(zi, yi)
        for xi in range(W):
            if abs(xi - X0) <= hw:
                grid[xi, yi, zi] = IDX['P']

def cells():
    return np.argwhere(grid > 0)

# wheel arches: carve, then line what's left round them in black
for az in (REAR_AXLE, FRONT_AXLE):
    for xi in range(W):
        if abs(xi - X0) < 14:
            continue
        for yi in range(H):
            for zi in range(L):
                d = ((yi - AXLE_Y) ** 2 + (zi - az) ** 2) ** 0.5
                if d <= WHEEL_R + 1.3 and yi >= 0:
                    grid[xi, yi, zi] = 0
                elif d <= WHEEL_R + 2.4 and grid[xi, yi, zi]:
                    grid[xi, yi, zi] = IDX['K']   # arch lip / liner

def exposed(xi, yi, zi, dx, dy, dz):
    a, b, c = xi + dx, yi + dy, zi + dz
    if not (0 <= a < W and 0 <= b < H and 0 <= c < L):
        return True
    return grid[a, b, c] == 0

def paint(xi, yi, zi, key):
    if grid[xi, yi, zi]:
        grid[xi, yi, zi] = IDX[key]

# ---- colours, decided per surface voxel
for xi, yi, zi in cells():
    x = xi - X0
    ax = abs(x)
    if grid[xi, yi, zi] == IDX['K']:
        continue
    side = exposed(xi, yi, zi, 1 if x > 0 else -1, 0, 0)
    up = exposed(xi, yi, zi, 0, 1, 0)
    front = exposed(xi, yi, zi, 0, 0, 1)
    rear = exposed(xi, yi, zi, 0, 0, -1)
    b = belt(zi)
    t = top(zi)

    # lower cladding: sills and the bottom of the bumpers
    if yi <= 5:
        paint(xi, yi, zi, 'K')
        continue
    # glasshouse
    if yi > b:
        roof_skin = yi >= t - 1.2 and 12 <= zi <= 58
        if roof_skin:
            continue
        # Every voxel round the glass is either glass or black trim (pillars, frames): nothing left in paint,
        # which showed as red specks along the pillars.
        if 58 <= zi <= 75:
            if (up or front) and ax <= half_width(zi, yi) - 2.0:
                paint(xi, yi, zi, 'g' if 4 <= (ax + zi) % 26 <= 6 else 'G')   # windscreen
            else:
                paint(xi, yi, zi, 'K')                                         # A pillars
            continue
        if zi <= 11 and yi >= 22:
            if (rear or up) and ax <= half_width(zi, yi) - 2.4:
                paint(xi, yi, zi, 'g' if (ax + yi) % 23 == 3 else 'G')         # rear hatch glass
            else:
                paint(xi, yi, zi, 'K')
            continue
        if 14 <= zi <= 57 and side and yi <= t - 1.5 and not 37 <= zi <= 39:
            paint(xi, yi, zi, 'g' if 5 <= (zi + yi) % 30 <= 7 else 'G')       # side windows
            continue
        paint(xi, yi, zi, 'K')                                                 # B and C pillars, frames
        continue
    # window surround line just under the glass
    if side and abs(yi - b) < 0.6 and 11 <= zi <= 60:
        paint(xi, yi, zi, 'K')
        continue
    # shoulder highlight
    if side and yi == 19:
        paint(xi, yi, zi, 'q')
    # door seams and handles
    if side and 6 <= yi <= b:
        if zi in (27, 49, 71) and 9 <= yi:
            paint(xi, yi, zi, 'p')
        if yi == 20 and (52 <= zi <= 55 or 30 <= zi <= 33):
            paint(xi, yi, zi, 'p' if zi in (52, 30) else 'C')
        if x < 0 and 17 <= zi <= 19 and 18 <= yi <= 20:
            paint(xi, yi, zi, 'p')                                             # fuel flap
    # front face
    if front and zi >= 97:
        if 14 <= yi <= 18 and 11 <= ax <= 20:
            inner = 15 <= yi <= 17 and 12 <= ax <= 19
            paint(xi, yi, zi, ('L' if ax <= 16 else 'H') if inner else 'H')
            if yi == 14 and 12 <= ax <= 19:
                paint(xi, yi, zi, 'D')
            if inner and ax >= 18:
                paint(xi, yi, zi, 'O')
        elif 15 <= yi <= 17 and ax <= 10:
            paint(xi, yi, zi, 'C' if ax <= 1 and yi == 16 else ('k' if (ax + yi) % 2 else 'K'))
        elif 6 <= yi <= 11 and ax <= 15:
            if 9 <= yi <= 11 and ax <= 5:
                paint(xi, yi, zi, 'w' if yi == 10 and ax % 2 == 1 and ax <= 4 else 'W')
            else:
                paint(xi, yi, zi, 'k' if (ax + yi) % 2 else 'K')
        elif 7 <= yi <= 8 and 17 <= ax <= 19:
            paint(xi, yi, zi, 'L')                                             # fog lights
    # headlights wrap a little round the corner
    if side and zi >= 98 and 14 <= yi <= 18:
        paint(xi, yi, zi, 'H' if yi in (14, 18) else 'L')
    # rear face
    # tail lights: one clean band round each rear corner
    if (rear or side) and zi <= 6 and 19 <= yi <= 22 and ax >= 12:
        paint(xi, yi, zi, 't' if yi == 19 or ax == 12 else 'T')
        continue
    if rear and zi <= 7:
        if 13 <= yi <= 16 and ax <= 6:
            paint(xi, yi, zi, 'w' if yi in (14, 15) and ax % 2 == 1 and ax <= 5 else 'W')
        elif 6 <= yi <= 8:
            paint(xi, yi, zi, 't' if 15 <= ax <= 19 and yi == 7 else 'K')

# ---- add-ons beyond the shell
def put(xi, yi, zi, key):
    if 0 <= xi < W and 0 <= yi < H and 0 <= zi < L:
        grid[xi, yi, zi] = IDX[key]

for sgn in (1, -1):
    # wing mirrors on stalks
    for zi in range(68, 72):
        for yi in range(24, 27):
            for d in range(1, 4):
                ax = int(half_width(70, 23)) + d
                put(X0 + sgn * ax, yi, zi, 'K' if yi == 24 and d == 1 else 'P')
    put(X0 + sgn * (int(half_width(70, 23)) + 1), 25, 68, 'G')
    # exhaust tip
put(X0 + 13, 6, 0, 'C'); put(X0 + 14, 6, 0, 'C')
# rear roof spoiler lip
for xi in range(W):
    if abs(xi - X0) <= 17:
        put(xi, int(top(10)) + 1, 10, 'P')
        put(xi, int(top(9)) + 1, 9, 'K')

# ---- wheel: x across (0..6, outside at 6), y and z around the axle
WR = 8.4
wheel = np.zeros((7, 19, 19), dtype=np.uint8)
for xi in range(7):
    for yi in range(19):
        for zi in range(19):
            dy, dz = yi - 9, zi - 9
            d = (dy * dy + dz * dz) ** 0.5
            if d > WR:
                continue
            ang = np.degrees(np.arctan2(dy, dz)) % 360
            if d > 6.0:
                key = 'r' if (d > 7.6 and int(ang / 15) % 2 and 1 <= xi <= 5) else 'R'
            elif xi >= 5:
                if d > 5.2:
                    key = 'S'                               # rim lip
                elif d < 1.3:
                    key = 'C'                               # centre cap
                else:
                    spoke = ang % 72                         # five spokes
                    key = 'S' if spoke < 13 or spoke > 59 else ('B' if xi == 5 else None)
                if key is None:
                    continue
            elif xi == 4:
                key = 'X' if (d > 3.8 and d < 5.4 and 20 <= ang <= 70) else ('B' if d > 1.5 else 's')
            else:
                key = 's'
            wheel[xi, yi, zi] = IDX[key]

# ---- previews
DIRS = {(1, 0, 0): 0.86, (-1, 0, 0): 0.86, (0, 1, 0): 1.0, (0, -1, 0): 0.45, (0, 0, 1): 0.74, (0, 0, -1): 0.74}

def render(g, yaw, pitch, scale, wheels=False):
    yaw, pitch = np.radians(yaw), np.radians(-pitch)
    cy, sy, cp, sp = np.cos(yaw), np.sin(yaw), np.cos(pitch), np.sin(pitch)
    def proj(p):
        x, y, z = p
        x1 = x * cy - z * sy
        z1 = x * sy + z * cy
        y2 = y * cp - z1 * sp
        z2 = y * sp + z1 * cp
        return x1, y2, z2
    view = np.array(proj((0, 0, 1)))  # not used for culling precision; use per-face normal test below
    faces = []
    gw, gh, gl = g.shape
    occupied = g > 0
    def add_model(arr, offset, cx):
        aw, ah, al = arr.shape
        for xi, yi, zi in np.argwhere(arr > 0):
            key = KEYS[arr[xi, yi, zi] - 1]
            rgb, glow = PALETTE[key]
            base = np.array([(rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255], dtype=float)
            for (dx, dy, dz), shade in DIRS.items():
                a, b, c = xi + dx, yi + dy, zi + dz
                if 0 <= a < aw and 0 <= b < ah and 0 <= c < al and arr[a, b, c]:
                    continue
                n = proj((dx, dy, dz))
                if n[2] >= 0:          # facing away from the camera (camera looks along -z')
                    continue
                px, py, pz = xi + offset[0] - cx, yi + offset[1], zi + offset[2] - L / 2
                cx_, cy_, cz_ = px + 0.5 + dx * 0.5, py + 0.5 + dy * 0.5, pz + 0.5 + dz * 0.5
                # the square's corners
                if dx: u, v = (0, 0.5, 0), (0, 0, 0.5)
                elif dy: u, v = (0.5, 0, 0), (0, 0, 0.5)
                else: u, v = (0.5, 0, 0), (0, 0.5, 0)
                corners = []
                for su, sv in ((-1, -1), (1, -1), (1, 1), (-1, 1)):
                    q = (cx_ + su * u[0] + sv * v[0], cy_ + su * u[1] + sv * v[1], cz_ + su * u[2] + sv * v[2])
                    corners.append(proj(q))
                depth = proj((cx_, cy_, cz_))[2]
                col = base * (1.0 if glow else shade)
                faces.append((depth, corners, tuple(int(min(255, c)) for c in col)))
    add_model(g, (0, 0, 0), X0)
    if wheels:
        for az in (REAR_AXLE, FRONT_AXLE):
            for sgn in (1, -1):
                w = wheel if sgn > 0 else wheel[::-1]
                ox = X0 + (16 if sgn > 0 else -22)
                add_model(w, (ox, AXLE_Y - 9, az - 9), X0)
    faces.sort(key=lambda f: -f[0])
    size = 900
    img = Image.new('RGB', (size, int(size * 0.62)), (205, 210, 214))
    d = ImageDraw.Draw(img)
    cxp, cyp = size / 2, img.height * 0.62
    for _, corners, col in faces:
        d.polygon([(cxp + c[0] * scale, cyp - c[1] * scale) for c in corners], fill=col)
    return img

if __name__ == '__main__':
    out, models = sys.argv[1], sys.argv[2]
    views = [('three-quarter-front', 35, 18), ('three-quarter-rear', 215, 18), ('side', 90, 0), ('front', 0, 5), ('rear', 180, 5), ('top', 90, 80)]
    tiles = [render(grid, yaw, pitch, 6.2, wheels=True) for _, yaw, pitch in views]
    sheet = Image.new('RGB', (tiles[0].width * 2, tiles[0].height * 3), (0, 0, 0))
    for i, t in enumerate(tiles):
        sheet.paste(t, ((i % 2) * t.width, (i // 2) * t.height))
    sheet.save(out + '/car-sheet.png')

    def export(arr, path, cx):
        with open(path, 'w') as f:
            f.write(' '.join(f"{k}{PALETTE[k][0]:06x}{'!' if PALETTE[k][1] else ''}" for k in KEYS) + '\n')
            for xi, yi, zi in np.argwhere(arr > 0):
                pass
            # one line per (x, y) column: runs along z as "z0:key...". Compact enough and easy to read back.
            aw, ah, al = arr.shape
            for xi in range(aw):
                for yi in range(ah):
                    col = arr[xi, yi]
                    if not col.any():
                        continue
                    runs, zi = [], 0
                    while zi < al:
                        if col[zi] == 0:
                            zi += 1
                            continue
                        start, k = zi, col[zi]
                        while zi < al and col[zi] == k:
                            zi += 1
                        runs.append(f"{start}+{zi - start}{KEYS[k - 1]}")
                    f.write(f"{xi - cx} {yi} " + ' '.join(runs) + '\n')
    export(grid, models + '/car.txt', X0)
    export(wheel, models + '/wheel.txt', 0)
    print('voxels', int((grid > 0).sum()), 'wheel', int((wheel > 0).sum()))
