"""Text labels: typed text drawn to a transparent image, then handled like any other picture."""
from dataclasses import dataclass, replace

from PySide6.QtCore import QRectF, Qt
from PySide6.QtGui import QBrush, QColor, QFont, QFontDatabase, QFontMetricsF, QImage, QPainter, QPainterPath, QPen, QTransform

from .layout import MAX_SIDE, Pic, mm_to_px

EM = 240.0                                   # render resolution: px per em
PLAIN, OUTLINE, LABEL = range(3)
LEFT, CENTER, RIGHT = range(3)


def default_font():
    have = set(QFontDatabase.families())
    for name in ("Nunito", "Ubuntu", "Noto Sans", "DejaVu Sans", "Liberation Sans"):
        if name in have:
            return name
    return QFontDatabase.systemFont(QFontDatabase.SystemFont.GeneralFont).family()


@dataclass
class TextSpec:
    text: str = "Your text"
    font: str = ""
    bold: bool = True
    italic: bool = False
    align: int = CENTER
    style: int = LABEL
    fore: str = "#1e1e1e"
    back: str = "#ffeca0"
    border: bool = False
    size_mm: float = 8.0                     # em height of one line on the sheet

    def clone(self):
        return replace(self)


def render(s):
    font = QFont(s.font or default_font())
    font.setPixelSize(int(EM))
    font.setBold(s.bold)
    font.setItalic(s.italic)
    font.setHintingPreference(QFont.HintingPreference.PreferNoHinting)
    line_h = QFontMetricsF(font).lineSpacing()

    lines = []
    for i, line in enumerate(s.text.split("\n")):
        p = QPainterPath()
        if line.strip():
            p.addText(0, i * line_h, font, line)
        lines.append(p)
    width = max((p.boundingRect().right() for p in lines if not p.isEmpty()), default=0)
    path = QPainterPath()
    path.setFillRule(Qt.FillRule.WindingFill)
    for p in lines:
        if not p.isEmpty():
            gap = width - p.boundingRect().right()
            path.addPath(p.translated({LEFT: 0, CENTER: gap / 2, RIGHT: gap}[s.align], 0))
    empty = path.isEmpty()
    if empty:                                # small blank instead of nothing
        path.addRect(0, 0, EM * 0.5, EM * 0.8)

    b = path.boundingRect()
    stroke = EM * 0.09
    pad_x, pad_y = {LABEL: (EM * 0.38, EM * 0.26), OUTLINE: (stroke + 4, stroke + 4), PLAIN: (4, 4)}[s.style]
    w, h = b.width() + 2 * pad_x, b.height() + 2 * pad_y
    k = min(1.0, MAX_SIDE / max(w, h))
    path = QTransform().scale(k, k).translate(pad_x - b.x(), pad_y - b.y()).map(path)
    W, H = max(1, int(w * k + 0.999)), max(1, int(h * k + 0.999))

    img = QImage(W, H, QImage.Format.Format_ARGB32_Premultiplied)
    img.fill(Qt.GlobalColor.transparent)
    g = QPainter(img)
    g.setRenderHint(QPainter.RenderHint.Antialiasing)
    fore, back = QColor(s.fore), QColor(s.back)
    if s.style == LABEL:
        rad = min(EM * 0.3 * k, min(W, H) / 2 - 1)
        g.setPen(Qt.PenStyle.NoPen)
        g.setBrush(back)
        g.drawRoundedRect(QRectF(1, 1, W - 2, H - 2), rad, rad)
        if s.border:
            inset = EM * 0.1 * k
            r = max(1.0, rad - inset * 0.7)
            g.setBrush(Qt.BrushStyle.NoBrush)
            g.setPen(QPen(fore, EM * 0.05 * k))
            g.drawRoundedRect(QRectF(inset, inset, W - 2 * inset, H - 2 * inset), r, r)
    elif s.style == OUTLINE:
        g.setPen(QPen(back, stroke * 2 * k, Qt.PenStyle.SolidLine, Qt.PenCapStyle.RoundCap, Qt.PenJoinStyle.RoundJoin))
        g.setBrush(back)
        g.drawPath(path)
    if not empty:
        g.fillPath(path, QBrush(fore))
    g.end()
    return img, k


def make_pic(s):
    """(picture, page px per picture px for the label's text size)"""
    img, k = render(s)
    short = " ".join(s.text.split())
    pic = Pic(img, "Text: " + (short[:24] + "..." if len(short) > 24 else short), text=s.clone())
    pic.text_k = k
    return pic, mm_to_px(s.size_mm) / (EM * k)


def size_mm_of(item):
    return item.scale * EM * item.pic.text_k / mm_to_px(1)
