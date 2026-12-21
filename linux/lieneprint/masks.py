"""Binary mask operations (numpy only): hole filling, round dilation and outline tracing."""
import numpy as np


def _runs(m):
    """Horizontal runs of True pixels as arrays (row, start, end_exclusive), in reading order."""
    h, w = m.shape
    e = np.zeros((h, w + 1), np.int8)
    e[:, 0] = m[:, 0]
    e[:, 1:w] = m[:, 1:].astype(np.int8) - m[:, :-1]
    e[:, w] = -m[:, -1].astype(np.int8)
    rows, starts = np.nonzero(e == 1)
    return rows, starts, np.nonzero(e == -1)[1]


def _components(m, diagonal):
    """Label the runs of m. Returns (rows, starts, ends, root index of each run)."""
    rows, starts, ends = _runs(m)
    r, s, e = rows.tolist(), starts.tolist(), ends.tolist()
    parent = list(range(len(r)))

    def find(i):
        while parent[i] != i:
            parent[i] = parent[parent[i]]
            i = parent[i]
        return i

    first = np.searchsorted(rows, np.arange(m.shape[0] + 1)).tolist()
    d = 1 if diagonal else 0
    for y in range(1, m.shape[0]):
        a, a_end, b, b_end = first[y - 1], first[y], first[y], first[y + 1]
        while a < a_end and b < b_end:
            if s[a] < e[b] + d and s[b] < e[a] + d:
                i, j = find(a), find(b)
                if i != j:
                    parent[max(i, j)] = min(i, j)
            if e[a] < e[b]:
                a += 1
            else:
                b += 1
    return r, s, e, [find(i) for i in range(len(r))]


def fill_holes(m):
    """Fill everything not reachable from the border, so only outer outlines get cut."""
    h, w = m.shape
    r, s, e, root = _components(~m, diagonal=False)
    outside = {root[i] for i in range(len(r)) if r[i] in (0, h - 1) or s[i] == 0 or e[i] == w}
    out = m.copy()
    for i in range(len(r)):
        if root[i] not in outside:
            out[r[i], s[i]:e[i]] = True
    return out


def dilate(m, d):
    """Grow the mask by a disc of radius d pixels (exact, linear time)."""
    if d <= 0:
        return m
    h, w = m.shape
    far = h + d + 1
    ys = np.arange(h, dtype=np.int32)[:, None]
    above = ys - np.maximum.accumulate(np.where(m, ys, -far), axis=0)
    below = np.minimum.accumulate(np.where(m, ys, h + far)[::-1], axis=0)[::-1] - ys
    gap = np.minimum(above, below)                      # vertical distance to the nearest set pixel
    reach = np.sqrt(np.maximum(d * d - np.arange(d + 1) ** 2, 0)).astype(np.int32)
    y, x = np.nonzero(gap <= d)
    hw = reach[gap[y, x]]
    stride = w + 1
    size = h * stride
    opens = np.bincount(y * stride + np.maximum(x - hw, 0), minlength=size)
    closes = np.bincount(y * stride + np.minimum(x + hw + 1, w), minlength=size)
    return np.cumsum((opens - closes).reshape(h, stride), axis=1)[:, :w] > 0


# clockwise on screen, starting east
_DIRS = ((1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1))


def outer_contours(m):
    """Outer outline of every blob, as lists of (x, y) pixels.

    Each starts at the blob's top-most then left-most pixel and runs down its left side first.
    Contours come in the order of their start pixels, top to bottom.
    """
    m = fill_holes(m)
    h, w = m.shape
    r, s, _, root = _components(m, diagonal=True)
    padded = np.zeros((h + 2, w + 2), np.uint8)
    padded[1:-1, 1:-1] = m
    data, stride = padded.tobytes(), w + 2
    steps = [dy * stride + dx for dx, dy in _DIRS]
    out = []
    for i in range(len(r)):
        if root[i] != i:
            continue
        start = (r[i] + 1) * stride + s[i] + 1
        # neighbours are searched counter-clockwise; west/north of the start pixel are always empty
        first = next((k for k in (3, 2, 1, 0) if data[start + steps[k]]), None)
        if first is None:
            out.append([(s[i], r[i])])
            continue
        pts, p, k = [], start, first
        while True:
            pts.append((p % stride - 1, p // stride - 1))
            p += steps[k]
            back = (k + 4) % 8
            for t in range(1, 9):
                k = (back - t) % 8
                if data[p + steps[k]]:
                    break
            if p == start and k == first:
                break
        out.append(pts)
    return out
