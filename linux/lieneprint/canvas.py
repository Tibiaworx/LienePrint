"""Interactive sheet: select, drag, resize (corner handle or mouse wheel), keyboard shortcuts."""
from PySide6.QtCore import QPointF, QRectF, Qt, Signal
from PySide6.QtGui import QColor, QPainter, QPen
from PySide6.QtWidgets import QSizePolicy, QWidget

ACCENT = QColor("#2563eb")
HANDLE = 12
MIN_PX = 40                                  # ~3.4 mm


class Canvas(QWidget):
    layout_changed = Signal()                # geometry changed and settled (mouse up, key, ...)
    selection_changed = Signal()
    files_dropped = Signal(list)
    item_double_clicked = Signal(object)
    delete_pressed = Signal()
    duplicate_pressed = Signal()
    rotate_pressed = Signal()

    def __init__(self):
        super().__init__()
        self.items, self.page_w, self.page_h, self.overlay = [], 1200, 2100, None
        self._selected, self._drag = None, None
        self.setMouseTracking(True)
        self.setAcceptDrops(True)
        self.setFocusPolicy(Qt.FocusPolicy.StrongFocus)
        self.setMinimumSize(360, 360)
        self.setSizePolicy(QSizePolicy.Policy.Expanding, QSizePolicy.Policy.Expanding)
        self.setAccessibleName("Sheet")

    @property
    def selected(self):
        return self._selected

    @selected.setter
    def selected(self, it):
        self._selected = it
        self.update()
        self.selection_changed.emit()

    def changed(self):
        self.update()
        self.layout_changed.emit()

    # ---- view transform ----
    def _view(self):
        s = max(0.01, min((self.width() - 40) / self.page_w, (self.height() - 64) / self.page_h))
        return s, (self.width() - self.page_w * s) / 2, (self.height() - 24 - self.page_h * s) / 2

    def _screen(self, r):
        s, ox, oy = self._view()
        return QRectF(ox + r.x() * s, oy + r.y() * s, r.width() * s, r.height() * s)

    def _page(self, p):
        s, ox, oy = self._view()
        return QPointF((p.x() - ox) / s, (p.y() - oy) / s)

    def _handle(self):
        r = self._screen(self._selected.bounds)
        return QRectF(r.right() - HANDLE / 2, r.bottom() - HANDLE / 2, HANDLE, HANDLE)

    def _hit(self, p):
        return next((i for i in reversed(self.items) if self._screen(i.bounds).contains(p)), None)

    def paintEvent(self, _):
        g = QPainter(self)
        g.setRenderHints(QPainter.RenderHint.Antialiasing | QPainter.RenderHint.SmoothPixmapTransform)
        g.fillRect(self.rect(), QColor("#d6dae1"))
        page = self._screen(QRectF(0, 0, self.page_w, self.page_h))
        g.setPen(Qt.PenStyle.NoPen)
        g.setBrush(QColor(0, 0, 0, 10))
        for i in range(6, 0, -1):
            g.drawRoundedRect(page.adjusted(-i, 3 - i, i, 3 + i), i + 2, i + 2)
        g.fillRect(page, Qt.GlobalColor.white)

        g.save()
        g.setClipRect(page)
        for it in self.items:
            img = it.pic.thumb(it.rot)
            g.drawImage(self._screen(it.bounds), img)
        if self.overlay is not None and self._drag is None:
            g.drawImage(page, self.overlay)
        g.restore()

        g.setBrush(Qt.BrushStyle.NoBrush)
        g.setPen(QColor(0, 0, 0, 40))
        g.drawRect(page)
        if self._selected in self.items:
            g.setPen(QPen(ACCENT, 2, Qt.PenStyle.DashLine))
            g.drawRect(self._screen(self._selected.bounds))
            g.setPen(Qt.GlobalColor.white)
            g.setBrush(ACCENT)
            g.drawRect(self._handle())

        f = g.font()
        f.setPointSizeF(8.5)
        g.setFont(f)
        g.setPen(QColor("#5b6270"))
        hint = "Drag to move  ·  blue corner or scroll to resize  ·  R rotate  ·  Ctrl+D duplicate  ·  Del remove  ·  arrows nudge"
        g.drawText(QRectF(4, self.height() - 24, self.width() - 8, 20), Qt.AlignmentFlag.AlignCenter,
                   g.fontMetrics().elidedText(hint, Qt.TextElideMode.ElideRight, self.width() - 8))
        if not self.items:
            f.setPointSizeF(12)
            g.setFont(f)
            g.setPen(QColor("#6b7280"))
            g.drawText(page, Qt.AlignmentFlag.AlignCenter | Qt.TextFlag.TextWordWrap, "Drop pictures here\nor use “Add pictures” / “Add text”")

    # ---- mouse ----
    def mouseDoubleClickEvent(self, e):
        it = self._hit(e.position())
        if it and e.button() == Qt.MouseButton.LeftButton:
            self._drag = None
            self.item_double_clicked.emit(it)

    def mousePressEvent(self, e):
        self.setFocus()
        if e.button() != Qt.MouseButton.LeftButton:
            return
        p, mode = e.position(), "move"
        if self._selected in self.items and self._handle().adjusted(-4, -4, 4, 4).contains(p):
            mode = "resize"
        else:
            hit = self._hit(p)
            if hit:                          # bring to front
                self.items.remove(hit)
                self.items.append(hit)
            self.selected = hit
            if hit is None:
                return
        it = self._selected
        self._drag = mode, self._page(p), it.x, it.y, it.scale, False

    def mouseMoveEvent(self, e):
        p, it = e.position(), self._selected
        if self._drag is None:
            c = Qt.CursorShape.ArrowCursor
            if it in self.items:
                if self._handle().adjusted(-4, -4, 4, 4).contains(p):
                    c = Qt.CursorShape.SizeFDiagCursor
                elif self._screen(it.bounds).contains(p):
                    c = Qt.CursorShape.SizeAllCursor
            self.setCursor(c)
            return
        mode, start, x, y, scale, _ = self._drag
        self._drag = mode, start, x, y, scale, True
        q = self._page(p)
        if mode == "move":
            it.x, it.y = x + q.x() - start.x(), y + q.y() - start.y()
        else:                                # keep aspect ratio; follow whichever direction moved more
            w, h = it.src_size()
            it.scale = max(MIN_PX / max(w, h), (q.x() - it.x) / w, (q.y() - it.y) / h)
        self.update()
        self.selection_changed.emit()

    def mouseReleaseEvent(self, e):
        if self._drag is not None and e.button() == Qt.MouseButton.LeftButton:
            moved, self._drag = self._drag[5], None
            if moved:
                self.changed()
            self.update()

    def wheelEvent(self, e):
        it, d = self._selected, e.angleDelta().y()
        if it is None or not d:
            return
        f = 1.05 ** (d / 120)
        it.recenter(lambda i: setattr(i, "scale", max(MIN_PX / max(i.src_size()), min(20.0, i.scale * f))))
        self.selection_changed.emit()
        self.changed()

    # ---- keyboard ----
    def keyPressEvent(self, e):
        it, k = self._selected, e.key()
        if it is None:
            return super().keyPressEvent(e)
        step = 30 if e.modifiers() & Qt.KeyboardModifier.ShiftModifier else 5
        move = {Qt.Key.Key_Left: (-step, 0), Qt.Key.Key_Right: (step, 0), Qt.Key.Key_Up: (0, -step), Qt.Key.Key_Down: (0, step)}.get(k)
        if move:
            it.x += move[0]
            it.y += move[1]
            self.changed()
        elif k in (Qt.Key.Key_Delete, Qt.Key.Key_Backspace):
            self.delete_pressed.emit()
        elif k == Qt.Key.Key_D and e.modifiers() & Qt.KeyboardModifier.ControlModifier:
            self.duplicate_pressed.emit()
        elif k == Qt.Key.Key_R:
            self.rotate_pressed.emit()
        else:
            super().keyPressEvent(e)

    # ---- drag and drop ----
    def dragEnterEvent(self, e):
        if e.mimeData().hasUrls():
            e.acceptProposedAction()

    def dropEvent(self, e):
        files = [u.toLocalFile() for u in e.mimeData().urls() if u.isLocalFile()]
        if files:
            e.acceptProposedAction()
            self.files_dropped.emit(files)
