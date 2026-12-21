"""Project files (*.lieneprint): the sheet, its settings and every picture in one JSON file.

Same format as the Windows app (LienePrint/Project.cs). Pictures are embedded (PNG if they have transparency, JPEG
otherwise), and text labels keep their settings so they stay editable.
"""
import base64
import json
import math
import os
from dataclasses import dataclass, field

from PySide6.QtCore import QBuffer, QByteArray, QIODevice, Qt
from PySide6.QtGui import QColor, QImage, QPainter

from . import device, layout, textlabel

EXT = ".lieneprint"
FORMAT, VERSION = "lieneprint-project", 1
PAPERS = {"sticker-4x7": device.STICKER_4X7, "photo-6x4": device.PHOTO_4X6}
CUTS = ("none", "shape", "box")              # same order as layout.CUT_*
STYLES = ("plain", "outline", "label")       # same order as textlabel.PLAIN...
ALIGNS = ("left", "center", "right")


class ProjectError(Exception):
    pass


@dataclass
class Project:
    paper: device.Media = device.STICKER_4X7
    cut: int = layout.CUT_SHAPE
    offset_mm: float = 2.0
    spacing_mm: float = 2.0
    margin_mm: float = 3.0
    allow_rotate: bool = True
    items: list = field(default_factory=list)


def is_project(path):
    return path.lower().endswith(EXT)


def save(path, p):
    pics = list({id(it.pic): it.pic for it in p.items}.values())
    index = {id(pic): i for i, pic in enumerate(pics)}
    root = {
        "format": FORMAT, "version": VERSION,
        "paper": next(k for k, m in PAPERS.items() if m == p.paper), "cut": CUTS[p.cut],
        "offsetMm": p.offset_mm, "spacingMm": p.spacing_mm, "marginMm": p.margin_mm, "allowRotate": p.allow_rotate,
        "pictures": [_pic_to_json(pic) for pic in pics],
        "items": [{"pic": index[id(it.pic)], "x": it.x, "y": it.y, "scale": it.scale, "rot": it.rot} for it in p.items],
    }
    # write to a temporary file first so a failed save never destroys the old project
    path = os.path.realpath(path)
    tmp = path + ".saving"
    try:
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(root, f)
            f.flush()
            os.fsync(f.fileno())
        os.replace(tmp, path)
    except BaseException:
        if os.path.exists(tmp):
            os.unlink(tmp)
        raise


def load(path):
    try:
        with open(path, encoding="utf-8-sig") as f:
            root = json.load(f)
    except (ValueError, RecursionError) as e:
        raise ProjectError("This is not a LienePrint project file.") from e
    if not isinstance(root, dict) or root.get("format") != FORMAT:
        raise ProjectError("This is not a LienePrint project file.")
    if _num(root, "version", 1) > VERSION:
        raise ProjectError("This project was saved by a newer LienePrint. Update LienePrint to open it.")
    p = Project(PAPERS.get(str(root.get("paper")), device.STICKER_4X7), _choice(root, "cut", CUTS, layout.CUT_SHAPE),
                _num(root, "offsetMm", 2), _num(root, "spacingMm", 2), _num(root, "marginMm", 3), root.get("allowRotate") is not False)
    pics = [_pic_from_json(d) for d in _dicts(root, "pictures")]
    for d in _dicts(root, "items"):
        i, scale = int(_num(d, "pic", -1)), _num(d, "scale", 1)
        if 0 <= i < len(pics):
            p.items.append(layout.Item(pics[i], int(_num(d, "rot", 0)) % 4, _num(d, "x", 0), _num(d, "y", 0), scale if scale > 0 else 1.0))
    return p


def _pic_to_json(pic):
    if pic.encoded is None:                  # kept, so saving again is quick and never recompresses a photo
        pic.encoded = _encode(pic)
    d = {"name": pic.name, "image": pic.encoded[1], "format": pic.encoded[0]}
    if pic.text is not None:
        d["text"] = _text_to_json(pic.text)
    return d


def _encode(pic):
    if pic.has_alpha:
        data = QByteArray()
        buf = QBuffer(data)
        buf.open(QIODevice.OpenModeFlag.WriteOnly)
        if not pic.src.save(buf, "PNG"):
            raise ProjectError("Could not store the picture %s." % pic.name)
        fmt, raw = "png", bytes(data)
    else:
        flat = QImage(pic.src.size(), QImage.Format.Format_RGB32)
        flat.fill(Qt.GlobalColor.white)
        g = QPainter(flat)
        g.drawImage(0, 0, pic.src)
        g.end()
        fmt, raw = "jpeg", layout.jpeg(flat)
    return fmt, base64.b64encode(raw).decode()


def _pic_from_json(d):
    name = str(d.get("name") or "")
    try:
        raw = base64.b64decode(d.get("image") or "")
    except (ValueError, TypeError):
        raw = b""
    img = QImage.fromData(raw)
    if img.isNull():
        raise ProjectError("The picture “%s” in this project is damaged." % name)
    text = _text_from_json(d["text"]) if isinstance(d.get("text"), dict) else None
    pic = layout.Pic(img, name, text)
    if text is not None:
        # only labels that filled the size limit were drawn smaller than full resolution
        pic.text_k = textlabel.render(text)[1] if max(img.width(), img.height()) >= layout.MAX_SIDE else 1.0
    pic.encoded = ("png" if raw.startswith(b"\x89PNG") else "jpeg", base64.b64encode(raw).decode())
    return pic


def _text_to_json(s):
    # the Windows text box needs \r\n line ends
    return {"text": s.text.replace("\n", "\r\n"), "font": s.font or textlabel.default_font(), "bold": s.bold, "italic": s.italic,
            "align": ALIGNS[s.align], "style": STYLES[s.style], "fore": s.fore, "back": s.back, "border": s.border, "sizeMm": s.size_mm}


def _text_from_json(d):
    s = textlabel.TextSpec()
    s.text = str(d.get("text") or "").replace("\r\n", "\n").replace("\r", "\n")
    s.font = str(d.get("font") or "")
    s.bold, s.italic, s.border = (d.get(k) is True for k in ("bold", "italic", "border"))
    s.align = _choice(d, "align", ALIGNS, textlabel.CENTER)
    s.style = _choice(d, "style", STYLES, textlabel.LABEL)
    for k in ("fore", "back"):
        c = QColor(str(d.get(k) or ""))      # "#1E1E1E" or a name like "White"
        if c.isValid():
            setattr(s, k, c.name())
    s.size_mm = _num(d, "sizeMm", 8)
    return s


def _choice(d, k, names, default):
    v = d.get(k)
    return names.index(v) if v in names else default


def _num(d, k, default):
    v = d.get(k)
    try:
        v = float(v) if isinstance(v, (int, float)) and not isinstance(v, bool) else math.nan
    except OverflowError:
        v = math.nan
    return v if math.isfinite(v) else float(default)


def _dicts(d, k):
    v = d.get(k)
    return [x for x in v if isinstance(x, dict)] if isinstance(v, list) else []
