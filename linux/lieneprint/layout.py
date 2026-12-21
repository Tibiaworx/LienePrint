"""Layout engine: pictures on a 300 dpi page, cut shapes with border offset, and shape-aware nesting."""
import os

import numpy as np
from PySide6.QtCore import QBuffer, QByteArray, QIODevice, QRectF, Qt
from PySide6.QtGui import QColor, QImage, QImageReader, QPainter, QTransform

from . import masks

DPI = 300.0
CELL = 5                     # nesting grid: 5 px = 0.42 mm
MAX_SIDE = 2400              # the page is at most 2100 px; no need for more
CUT_NONE, CUT_SHAPE, CUT_BOX = range(3)

QImageReader.setAllocationLimit(1024)


def mm_to_px(mm):
    return mm * DPI / 25.4


def px_to_mm(px):
    return px * 25.4 / DPI


def alpha_of(img):
    """Alpha channel of an ARGB32 image as a numpy array."""
    img = img.convertToFormat(QImage.Format.Format_ARGB32)
    a = np.frombuffer(img.constBits(), np.uint8).reshape(img.height(), img.bytesPerLine())
    return a[:, 3:img.width() * 4:4].copy()


def _painter(img):
    p = QPainter(img)
    p.setRenderHints(QPainter.RenderHint.SmoothPixmapTransform | QPainter.RenderHint.Antialiasing)
    return p


class Shape:
    """Binary mask whose top-left sits d px up/left of the picture's top-left."""

    def __init__(self, mask, d):
        self.m, self.d = mask, d
        self.h, self.w = mask.shape
        self._cells = None

    def cells(self):
        """The mask pooled into nesting cells (a cell is used if any pixel in it is)."""
        if self._cells is None:
            gh, gw = -(-self.h // CELL), -(-self.w // CELL)
            p = np.zeros((gh * CELL, gw * CELL), bool)
            p[:self.h, :self.w] = self.m
            self._cells = p.reshape(gh, CELL, gw, CELL).any(axis=(1, 3))
        return self._cells


class Pic:
    """One loaded picture, shared by all its copies on the sheet (caches live here)."""

    def __init__(self, img, name, text=None):
        self.src = img.convertToFormat(QImage.Format.Format_ARGB32_Premultiplied)
        self.name, self.text = name, text
        self.encoded = None                  # (format, base64) once stored in a project file
        # text is always cut around the drawn shape; pictures need at least 0.5% transparency
        self.has_alpha = text is not None or bool((alpha_of(img) < 128).mean() > 0.005)
        self._rot, self._thumb, self._shapes = {0: self.src}, {}, {}

    @staticmethod
    def load(path):
        r = QImageReader(path)
        r.setAutoTransform(True)
        r.setDecideFormatFromContent(True)
        img = r.read()
        if img.isNull():
            raise ValueError(r.errorString())
        if max(img.width(), img.height()) > MAX_SIDE:
            img = img.scaled(MAX_SIDE, MAX_SIDE, Qt.AspectRatioMode.KeepAspectRatio, Qt.TransformationMode.SmoothTransformation)
        return Pic(img, os.path.basename(path))

    def rotated(self, r):
        if r not in self._rot:
            self._rot[r] = self.src.transformed(QTransform().rotate(90 * r))
        return self._rot[r]

    def thumb(self, r):
        if r not in self._thumb:
            img = self.rotated(r)
            if max(img.width(), img.height()) > 700:
                img = img.scaled(700, 700, Qt.AspectRatioMode.KeepAspectRatio, Qt.TransformationMode.SmoothTransformation)
            self._thumb[r] = img
        return self._thumb[r]

    def shape(self, r, w, h, d, box):
        """Cut/nest shape of this picture drawn at w x h with rotation r, grown by d px."""
        w, h, box = max(1, w), max(1, h), box or not self.has_alpha
        key = (r, w, h, d, box)
        if key not in self._shapes:
            if len(self._shapes) > 64:
                self._shapes.clear()
            m = np.zeros((h + 2 * d, w + 2 * d), bool)
            if box:
                m[d:d + h, d:d + w] = True
            else:
                img = self.rotated(r).scaled(w, h, Qt.AspectRatioMode.IgnoreAspectRatio, Qt.TransformationMode.SmoothTransformation)
                m[d:d + h, d:d + w] = alpha_of(img) >= 64
                m = masks.fill_holes(m)
            self._shapes[key] = Shape(masks.dilate(m, d), d)
        return self._shapes[key]


class Item:
    """One picture placed on the sheet."""

    def __init__(self, pic, rot=0, x=0.0, y=0.0, scale=1.0):
        self.pic, self.rot, self.x, self.y, self.scale = pic, rot, x, y, scale

    def src_size(self, rot=None):
        s = self.pic.src
        return (s.width(), s.height()) if (self.rot if rot is None else rot) % 2 == 0 else (s.height(), s.width())

    @property
    def w(self):
        return self.src_size()[0] * self.scale

    @property
    def h(self):
        return self.src_size()[1] * self.scale

    @property
    def bounds(self):
        return QRectF(self.x, self.y, self.w, self.h)

    def clone(self):
        return Item(self.pic, self.rot, self.x, self.y, self.scale)

    def shape(self, rot, d, box):
        w, h = self.src_size(rot)
        return self.pic.shape(rot, round(w * self.scale), round(h * self.scale), d, box)

    def recenter(self, change):
        """Run change(self), keeping the centre of the picture where it was."""
        cx, cy = self.x + self.w / 2, self.y + self.h / 2
        change(self)
        self.x, self.y = cx - self.w / 2, cy - self.h / 2


class Settings:
    def __init__(self, media, cut=CUT_SHAPE, offset_mm=2.0, spacing_mm=2.0, margin_mm=3.0, allow_rotate=True):
        self.page_w, self.page_h = media.w, media.h
        self.cut = cut if media.can_cut else CUT_NONE
        self.offset_mm, self.spacing_mm, self.margin_mm, self.allow_rotate = offset_mm, spacing_mm, margin_mm, allow_rotate

    @property
    def box(self):
        return self.cut == CUT_BOX

    @property
    def offset_px(self):
        return round(mm_to_px(self.offset_mm))

    @property
    def nest_px(self):
        """Cut shape grown by half the spacing, so two neighbours end up "spacing" apart."""
        return round(mm_to_px((0 if self.cut == CUT_NONE else self.offset_mm) + self.spacing_mm / 2))

    @property
    def margin_px(self):
        return round(mm_to_px(self.margin_mm))


class Nester:
    """Occupancy of the sheet in coarse cells; finds the top-most, then left-most free spot for a shape."""

    def __init__(self, s):
        self.gw, self.gh = s.page_w // CELL, s.page_h // CELL
        # nest shapes stick out spacing/2 past the cut line; keep the cut line "margin" from the edge
        m = max(0, s.margin_px - (s.nest_px - (0 if s.cut == CUT_NONE else s.offset_px)))
        x, y = np.arange(self.gw) * CELL, np.arange(self.gh) * CELL
        ex = (x < m) | (x + CELL > s.page_w - m)
        ey = (y < m) | (y + CELL > s.page_h - m)
        self.occ = ey[:, None] | ex[None, :]
        self._f_occ = None
        self._f_shape = {}

    def find(self, cells):
        h, w = cells.shape
        if h > self.gh or w > self.gw:
            return None
        if self._f_occ is None:
            self._f_occ = np.fft.rfft2(self.occ)
        if id(cells) not in self._f_shape:
            self._f_shape[id(cells)] = (cells, np.conj(np.fft.rfft2(cells, self.occ.shape)))
        # overlap count of the shape with the occupied cells at every position
        hits = np.fft.irfft2(self._f_occ * self._f_shape[id(cells)][1], self.occ.shape)
        free = hits[:self.gh - h + 1, :self.gw - w + 1] < 0.5
        i = int(free.argmax())
        y, x = divmod(i, free.shape[1])
        return (x, y) if free[y, x] else None

    def place(self, cells, x, y):
        h, w = cells.shape
        self.occ[y:y + h, x:x + w] |= cells
        self._f_occ = None

    def mark(self, shape, ox, oy):
        """Mark an existing shape at an arbitrary pixel position (conservative)."""
        y, x = np.nonzero(shape.m)
        y, x = (y + oy) // CELL, (x + ox) // CELL
        ok = (y >= 0) & (x >= 0) & (y < self.gh) & (x < self.gw)
        self.occ[y[ok], x[ok]] = True
        self._f_occ = None


def _place_best(n, it, s):
    best = None
    symmetric = s.box or not it.pic.has_alpha
    for turn in ((0, 1) if symmetric else (0, 1, 2, 3)) if s.allow_rotate else (0,):
        r = (it.rot + turn) % 4
        sh = it.shape(r, s.nest_px, s.box)
        at = n.find(sh.cells())
        if at and (best is None or (at[1], at[0]) < (best[0][1], best[0][0])):
            best = at, r, sh
    if best is None:
        return False
    (x, y), it.rot, sh = best
    n.place(sh.cells(), x, y)
    it.x, it.y = float(x * CELL + sh.d), float(y * CELL + sh.d)
    return True


def _big_first(items):
    return sorted(items, key=lambda i: -i.w * i.h)


def nest_all(items, s):
    """Re-arrange every item. Returns the items that did not fit (left where they were)."""
    n = Nester(s)
    return [it for it in _big_first(items) if not _place_best(n, it, s)]


def place_new(existing, fresh, s):
    """Place only the new items into free space. Returns the ones that did not fit."""
    n = Nester(s)
    for it in existing:
        sh = it.shape(it.rot, s.nest_px, s.box)
        n.mark(sh, round(it.x) - sh.d, round(it.y) - sh.d)
    return [it for it in _big_first(fresh) if not _place_best(n, it, s)]


def fill_with_copies(items, templates, s, limit=300):
    """Nest everything, then add copies of the templates until nothing else fits. Returns the new items."""
    n = Nester(s)
    for it in _big_first(items):
        if not _place_best(n, it, s):
            sh = it.shape(it.rot, s.nest_px, s.box)      # stays put: keep copies off it
            n.mark(sh, round(it.x) - sh.d, round(it.y) - sh.d)
    active, added, k = list(templates), [], 0
    while active and len(added) < limit:
        t = active[k % len(active)]
        c = t.clone()
        if _place_best(n, c, s):
            added.append(c)
            k += 1
        else:
            active.remove(t)
    return added


def cut_mask(items, s):
    """(union of all cut shapes on the page, True if some cut line touches or runs past the edge)."""
    page = np.zeros((s.page_h, s.page_w), bool)
    off = False
    for it in items:
        sh = it.shape(it.rot, s.offset_px, s.box)
        x, y = round(it.x) - sh.d, round(it.y) - sh.d
        x0, y0, x1, y1 = max(x, 0), max(y, 0), min(x + sh.w, s.page_w), min(y + sh.h, s.page_h)
        inside = sh.m[max(0, y0 - y):max(0, y1 - y), max(0, x0 - x):max(0, x1 - x)]
        off = off or int(inside.sum()) != int(sh.m.sum())
        if inside.size:
            page[y0:y1, x0:x1] |= inside
    off = off or bool(page[0].any() or page[-1].any() or page[:, 0].any() or page[:, -1].any())
    return page, off


def outline_image(mask, thick=3):
    """Red outline of the mask on a transparent page, for the on-screen preview."""
    p = np.pad(mask, 1)
    edge = mask & ~(p[1:-1, :-2] & p[1:-1, 2:] & p[:-2, 1:-1] & p[2:, 1:-1])
    edge = masks.dilate(edge, thick)
    px = np.zeros(mask.shape, np.uint32)
    px[edge] = 0xFFE02020
    return QImage(px.tobytes(), mask.shape[1], mask.shape[0], mask.shape[1] * 4,
                  QImage.Format.Format_ARGB32_Premultiplied).copy()


def render_page(items, w, h):
    page = QImage(w, h, QImage.Format.Format_RGB32)
    page.fill(QColor("white"))
    p = _painter(page)
    for it in items:
        tw, th = max(1, round(it.w)), max(1, round(it.h))
        img = it.pic.rotated(it.rot)
        if tw < img.width():                             # painter scaling is too coarse for shrinking
            img = img.scaled(tw, th, Qt.AspectRatioMode.IgnoreAspectRatio, Qt.TransformationMode.SmoothTransformation)
        p.drawImage(QRectF(round(it.x), round(it.y), tw, th), img)
    p.end()
    dpm = round(DPI / 0.0254)
    page.setDotsPerMeterX(dpm)
    page.setDotsPerMeterY(dpm)
    return page


def jpeg(page):
    data = QByteArray()
    buf = QBuffer(data)
    buf.open(QIODevice.OpenModeFlag.WriteOnly)
    if not page.convertToFormat(QImage.Format.Format_RGB888).save(buf, "JPG", 95):
        raise RuntimeError("Could not make the page image.")
    return bytes(data)


def default_size(it, s):
    """Newly added pictures fit in about 45% of the sheet."""
    w, h = it.src_size()
    it.scale = min(s.page_w * 0.45 / w, s.page_h * 0.45 / h)


def fit_page(it, s, cover):
    w, h = it.src_size()
    m = 0 if cover else s.margin_px
    pick = max if cover else min
    it.scale = pick((s.page_w - 2 * m) / w, (s.page_h - 2 * m) / h)
    it.x, it.y = (s.page_w - it.w) / 2, (s.page_h - it.h) / 2
