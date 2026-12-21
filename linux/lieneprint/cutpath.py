"""Cut file (PLT) generator: turns a cut mask into blade moves for the DHP700.

The file is plain text:  IN VER0.1.0 KP<force> U<a>,<b> D<a>,<b> ... U6476,0  @
  U = move with the blade up, D = cut to. 40 units per mm.
  a = distance from the bottom edge of the page image, b = distance from its left edge.
The sheet is scaled 1.01333x about its centre to match the slightly enlarged borderless print.
Every outline starts and ends with a short curved tail outside the sticker, so the drag knife is
already lined up when it reaches the outline and the start/end point is fully cut through.
"""
import heapq
import math

from . import masks

UNITS_PER_PX = 40 * 25.4 / 300
PAGE_SCALE = 1.01333
FORCE = 42
PARK = 6476
MIN_AREA_PX = 1.0
SIMPLIFY_AREA_PX = 15.0            # drop points whose triangle is smaller than this (< 0.1 mm error)
# (along the cut direction, away from the sticker) in px, nearest the outline first
TAIL = ((4.5, 2.5), (8.5, 5.5), (10.5, 11.5))


def _tri(a, b, c):
    return abs((b[0] - a[0]) * (c[1] - a[1]) - (c[0] - a[0]) * (b[1] - a[1])) / 2


def _area(p):
    return abs(sum(p[i - 1][0] * p[i][1] - p[i][0] * p[i - 1][1] for i in range(len(p)))) / 2


def simplify(p, min_area=SIMPLIFY_AREA_PX):
    """Visvalingam-Whyatt on a closed outline. Point 0 is always kept."""
    n = len(p)
    if n <= 4:
        return p
    prev = [(i - 1) % n for i in range(n)]
    nxt = [(i + 1) % n for i in range(n)]
    cur = [_tri(p[prev[i]], p[i], p[nxt[i]]) for i in range(n)]
    alive = [True] * n
    heap = [(cur[i], i) for i in range(1, n)]
    heapq.heapify(heap)
    left = n
    while heap and left > 3:
        a, i = heapq.heappop(heap)
        if not alive[i] or a != cur[i]:
            continue
        if a >= min_area:
            break
        alive[i] = False
        left -= 1
        j, k = prev[i], nxt[i]
        nxt[j], prev[k] = k, j
        for q in (j, k):
            if q:
                cur[q] = max(a, _tri(p[prev[q]], p[q], p[nxt[q]]))
                heapq.heappush(heap, (cur[q], q))
    return [p[i] for i in range(n) if alive[i]]


def _with_tails(p):
    x0, y0 = p[0]
    # direction the blade arrives in, taken over the last ~1 mm so a tiny final segment can't skew it
    q = next((q for q in reversed(p) if math.hypot(x0 - q[0], y0 - q[1]) >= 12), p[-1])
    dx, dy = x0 - q[0], y0 - q[1]
    n = math.hypot(dx, dy) or 1.0
    dx, dy = dx / n, dy / n
    ox, oy = -dy, dx                                     # outwards
    lead_in = [(x0 - a * dx + b * ox, y0 - a * dy + b * oy) for a, b in reversed(TAIL)]
    lead_out = [(x0 + a * dx + b * ox, y0 + a * dy + b * oy) for a, b in TAIL]
    return lead_in + p + [p[0]] + lead_out


def paths(mask):
    """Blade paths in cutter units [(a, b), ...], one per sticker, in cutting order."""
    h, w = mask.shape
    off_x, off_y = round(w * PAGE_SCALE - w) / 2, round(h * PAGE_SCALE - h) / 2

    def page(x, y):
        x = (x + 0.5) * PAGE_SCALE - 0.5 - off_x
        y = (y + 0.5) * PAGE_SCALE - 0.5 - off_y
        return min(max(x, 0.0), w - 1.0), min(max(y, 0.0), h - 1.0)

    out = []
    for c in masks.outer_contours(mask[::-1]):           # the cutter sees the sheet bottom edge first
        p = [page(x, y) for x, y in c]
        if len(p) < 3 or _area(p) < MIN_AREA_PX:
            continue
        p = simplify(p)
        out.append([(max(0, math.floor(y * UNITS_PER_PX + 0.5)), max(0, math.floor(x * UNITS_PER_PX + 0.5)))
                    for x, y in _with_tails(p)])
    return out


def generate(mask, force=FORCE):
    """Cut file for a boolean page mask (True = keep). Raises ValueError if there is nothing to cut."""
    cuts = paths(mask)
    if not cuts:
        raise ValueError("Could not make a cut path (no shapes found).")
    parts = ["IN VER0.1.0 KP%d" % force]
    for p in cuts:
        parts.append("U%d,%d" % p[0])
        parts.extend("D%d,%d" % q for q in p)
    parts.append("U%d,0  @ " % PARK)
    return " ".join(parts).encode("ascii")
