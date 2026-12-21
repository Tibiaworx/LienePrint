"""Main window: header with connection indicator, sidebar of cards, sheet canvas, status bar."""
import os
import threading
import time

from PySide6.QtCore import QStandardPaths, Qt, QTimer, Signal
from PySide6.QtGui import QColor, QIcon, QKeySequence, QPainter, QPalette, QPixmap, QShortcut
from PySide6.QtWidgets import (QApplication, QButtonGroup, QCheckBox, QColorDialog, QDialog, QDialogButtonBox, QDoubleSpinBox,
                               QFileDialog, QFontComboBox, QFrame, QGridLayout, QHBoxLayout, QLabel, QMainWindow, QMessageBox,
                               QPlainTextEdit, QPushButton, QScrollArea, QSpinBox, QVBoxLayout, QWidget)

from . import cutpath, device, layout, project, textlabel, usbaccess
from .canvas import Canvas

ICON = os.path.join(os.path.dirname(__file__), "icon.png")

STYLE = """
QMainWindow, #side, QScrollArea, QDialog { background: #f3f4f6; }
#header { background: #181b22; }
#title { color: white; font-size: 15pt; font-weight: bold; }
#subtitle { color: #9ca3af; font-size: 8.5pt; }
#conn { color: white; }
#header QPushButton { background: #181b22; color: white; border: 1px solid #4b5563; }
#header QPushButton:hover { background: #2d323e; }
#card { background: white; border: 1px solid #dee1e7; border-radius: 8px; }
#cardTitle { font-weight: bold; }
#muted { color: #6b7280; font-size: 8.5pt; }
QPushButton { background: white; border: 1px solid #dee1e7; border-radius: 5px; padding: 6px 10px; }
QPushButton:hover { background: #f0f2f6; }
QPushButton:pressed { background: #dee1e7; }
QPushButton:focus { border: 1px solid #2563eb; }
QPushButton:disabled { color: #9ca3af; background: #f6f7f9; }
QPushButton:checked { background: #e8f0fe; border: 1px solid #2563eb; color: #1d4ed8; font-weight: bold; }
QPushButton[primary="true"] { background: #2563eb; border: 1px solid #2563eb; color: white; font-weight: bold; }
QPushButton[primary="true"]:hover { background: #1d4ed8; }
QPushButton[primary="true"]:disabled { background: #a5b8e8; border-color: #a5b8e8; }
QPushButton[kind="danger"] { color: #dc2626; }
QPushButton[kind="danger"]:disabled { color: #e5a5a5; }
QPushButton[kind="warn"] { color: #a35f00; font-weight: bold; }
QPushButton[flat="true"] { border: none; color: #6b7280; padding: 2px 8px; background: transparent; }
QPlainTextEdit { background: white; border: 1px solid #dee1e7; border-radius: 4px; padding: 3px; }
#statusBar { background: white; border-top: 1px solid #dee1e7; }
"""


def use_light_theme(app):
    """The app has one light look; don't mix in a dark desktop palette."""
    app.setStyle("Fusion")
    app.styleHints().setColorScheme(Qt.ColorScheme.Light)
    p, r = QPalette(QColor("#f3f4f6")), QPalette.ColorRole
    for role, c in ((r.WindowText, "#1f2937"), (r.Text, "#1f2937"), (r.ButtonText, "#1f2937"), (r.Base, "#ffffff"),
                    (r.Button, "#ffffff"), (r.Highlight, "#2563eb"), (r.HighlightedText, "#ffffff"), (r.Accent, "#2563eb")):
        p.setColor(role, QColor(c))
    for role in (r.WindowText, r.Text, r.ButtonText):
        p.setColor(QPalette.ColorGroup.Disabled, role, QColor("#9ca3af"))
    app.setPalette(p)


def button(text, click, primary=False, kind=None, tip=None):
    b = QPushButton(text)
    b.setCursor(Qt.CursorShape.PointingHandCursor)
    b.setProperty("primary", primary)
    if kind:
        b.setProperty("kind", kind)
    if tip:
        b.setToolTip(tip)
    b.clicked.connect(lambda: click())
    return b


def label(text, name=None, wrap=False):
    w = QLabel(text)
    w.setWordWrap(wrap)
    if name:
        w.setObjectName(name)
    return w


def number(lo, hi, value, step=0.5):
    n = QSpinBox() if step == 1 else QDoubleSpinBox()
    if step != 1:
        n.setDecimals(1)
    n.setRange(lo, hi)
    n.setSingleStep(step)
    n.setValue(value)
    n.setFixedSize(84, 28)
    n.setAlignment(Qt.AlignmentFlag.AlignRight)
    return n


def row(*widgets):
    h = QHBoxLayout()
    h.setSpacing(6)
    for w in widgets:
        h.addWidget(w)
    return h


def field(text, w):
    h = QHBoxLayout()
    lab = QLabel(text)
    lab.setBuddy(w)
    h.addWidget(lab, 1)
    h.addWidget(w)
    return h


class Card(QFrame):
    def __init__(self, title):
        super().__init__()
        self.setObjectName("card")
        self.box = QVBoxLayout(self)
        self.box.setContentsMargins(14, 10, 14, 12)
        self.box.setSpacing(7)
        self.box.addWidget(label(title, "cardTitle"))

    def add(self, x):
        self.box.addLayout(x) if isinstance(x, (QHBoxLayout, QGridLayout)) else self.box.addWidget(x)
        return x


class Segmented(QWidget):
    changed = Signal(int)

    def __init__(self, *names, index=0):
        super().__init__()
        h = QHBoxLayout(self)
        h.setContentsMargins(0, 0, 0, 0)
        h.setSpacing(4)
        self.group = QButtonGroup(self)
        for i, n in enumerate(names):
            b = QPushButton(n)
            b.setCheckable(True)
            b.setChecked(i == index)
            self.group.addButton(b, i)
            h.addWidget(b)
        self.group.idClicked.connect(self.changed)

    @property
    def index(self):
        return self.group.checkedId()

    @index.setter
    def index(self, i):
        self.group.button(i).setChecked(True)


class TextDialog(QDialog):
    """Editor for a text label with live preview."""

    def __init__(self, parent, spec, editing):
        super().__init__(parent)
        self.spec = spec.clone()
        self.setWindowTitle("Edit text" if editing else "Add text")
        self.text = QPlainTextEdit(self.spec.text)
        self.text.setFixedHeight(90)
        self.text.setTabChangesFocus(True)
        self.font_box = QFontComboBox()
        self.font_box.setFontFilters(QFontComboBox.FontFilter.ScalableFonts)
        self.font_box.setCurrentFont(self.spec.font or textlabel.default_font())
        self.bold, self.italic = QCheckBox("Bold"), QCheckBox("Italic")
        self.bold.setChecked(self.spec.bold)
        self.italic.setChecked(self.spec.italic)
        self.align = Segmented("Left", "Center", "Right", index=self.spec.align)
        self.style_seg = Segmented("Plain text", "Outlined", "Label", index=self.spec.style)
        self.fore = button("", lambda: self._pick("fore"))
        self.back = button("", lambda: self._pick("back"))
        self.fore.setAccessibleName("Text colour")
        self.back.setAccessibleName("Background colour")
        for b in (self.fore, self.back):
            b.setFixedSize(48, 28)
        self.back_label = QLabel()
        self.border = QCheckBox("Border line inside the label")
        self.border.setChecked(self.spec.border)
        self.size_mm = number(2, 80, self.spec.size_mm)
        self.preview = QLabel()
        self.preview.setFixedSize(360, 360)

        g = QGridLayout()
        g.setVerticalSpacing(10)
        checks, colours = row(self.bold, self.italic), row(self.fore, self.back_label, self.back)
        checks.addStretch(1)
        colours.addStretch(1)
        for i, (name, w) in enumerate((("Text", self.text), ("Font", self.font_box), ("", checks), ("Align", self.align),
                                       ("Style", self.style_seg), ("Text colour", colours), ("", self.border),
                                       ("Line height (mm)", self.size_mm))):
            g.addWidget(QLabel(name), i, 0)
            g.addLayout(w, i, 1) if isinstance(w, QHBoxLayout) else g.addWidget(w, i, 1)
        g.setRowStretch(9, 1)
        right = QVBoxLayout()
        right.addWidget(self.preview)
        right.addWidget(label("The cut line follows this shape, plus the border offset.", "muted", True))
        right.addStretch(1)
        top = QHBoxLayout()
        top.setSpacing(18)
        top.addLayout(g, 1)
        top.addLayout(right)
        box = QDialogButtonBox()
        ok = box.addButton("Update" if editing else "Add to sheet", QDialogButtonBox.ButtonRole.AcceptRole)
        ok.setProperty("primary", True)
        box.addButton("Cancel", QDialogButtonBox.ButtonRole.RejectRole)
        box.accepted.connect(self.accept)
        box.rejected.connect(self.reject)
        v = QVBoxLayout(self)
        v.setContentsMargins(18, 18, 18, 14)
        v.addLayout(top)
        v.addWidget(box)

        self.text.textChanged.connect(self._refresh)
        self.font_box.currentFontChanged.connect(self._refresh)
        for c in (self.bold, self.italic, self.border):
            c.toggled.connect(self._refresh)
        self.align.changed.connect(self._refresh)
        self.style_seg.changed.connect(self._refresh)
        self.size_mm.valueChanged.connect(self._refresh)
        self.text.selectAll()
        self.text.setFocus()
        self._refresh()

    def _pick(self, which):
        c = QColorDialog.getColor(QColor(getattr(self.spec, which)), self, "Pick a colour")
        if c.isValid():
            setattr(self.spec, which, c.name())
            self._refresh()

    def _refresh(self, *_):
        s = self.spec
        s.text, s.font = self.text.toPlainText(), self.font_box.currentFont().family()
        s.bold, s.italic, s.border = self.bold.isChecked(), self.italic.isChecked(), self.border.isChecked()
        s.align, s.style, s.size_mm = self.align.index, self.style_seg.index, self.size_mm.value()
        for b, c in ((self.fore, s.fore), (self.back, s.back)):
            b.setStyleSheet("background: %s; border: 1px solid #9ca3af;" % c)
        self.back.setVisible(s.style != textlabel.PLAIN)
        self.back_label.setVisible(s.style != textlabel.PLAIN)
        self.back_label.setText("Outline" if s.style == textlabel.OUTLINE else "Background")
        self.border.setVisible(s.style == textlabel.LABEL)
        img, _ = textlabel.render(s)
        pm = QPixmap(360, 360)
        g = QPainter(pm)
        g.fillRect(pm.rect(), Qt.GlobalColor.white)
        for y in range(0, 360, 8):
            for x in range(y // 8 % 2 * 8, 360, 16):
                g.fillRect(x, y, 8, 8, QColor("#e8eaee"))
        k = min(340 / img.width(), 340 / img.height(), 0.4)
        img = img.scaled(max(1, int(img.width() * k)), max(1, int(img.height() * k)), Qt.AspectRatioMode.KeepAspectRatio,
                         Qt.TransformationMode.SmoothTransformation)
        g.drawImage((360 - img.width()) // 2, (360 - img.height()) // 2, img)
        g.end()
        self.preview.setPixmap(pm)


class MainWindow(QMainWindow):
    _ui = Signal(object)                     # runs a callable on the window's thread

    DOTS = {device.READY: "#16a34a", device.BUSY: "#3b82f6", device.ATTENTION: "#ea8a00", device.NO_ACCESS: "#ea8a00",
            device.NOT_FOUND: "#dc2626", device.CONNECTING: "#9ca3af", device.OFF: "#6b7280"}

    def __init__(self, open_printer=device.Printer):
        super().__init__()
        self._ui.connect(lambda f: f(), Qt.ConnectionType.QueuedConnection)
        self.setWindowIcon(QIcon(ICON))
        self.setStyleSheet(STYLE)
        self.media = device.STICKER_4X7
        self.printing = False
        self._last_text = textlabel.TextSpec()
        self._updating = False
        self.project_path = None             # None until saved or opened
        self.dirty = self._loading = False
        self.canvas = Canvas()
        self.link = device.PrinterLink(lambda: self._ui.emit(self._show_connection), self.log, open_printer)
        self._overlay_timer = QTimer(self, singleShot=True, interval=150)
        self._overlay_timer.timeout.connect(self._rebuild_overlay)

        root = QWidget()
        self.setCentralWidget(root)
        v = QVBoxLayout(root)
        v.setContentsMargins(0, 0, 0, 0)
        v.setSpacing(0)
        v.addWidget(self._header())
        mid = QHBoxLayout()
        mid.setSpacing(0)
        mid.addWidget(self._sidebar())
        mid.addWidget(self.canvas, 1)
        v.addLayout(mid, 1)
        self.log_box = QPlainTextEdit(readOnly=True, maximumBlockCount=2000)
        self.log_box.setFixedHeight(130)
        self.log_box.setStyleSheet("font-family: monospace; font-size: 8.5pt; border-radius: 0;")
        self.log_box.hide()
        v.addWidget(self.log_box)
        v.addWidget(self._statusbar())

        c = self.canvas
        c.layout_changed.connect(self._schedule_overlay)
        c.selection_changed.connect(self._selection_changed)
        c.files_dropped.connect(self.open_files)
        c.item_double_clicked.connect(lambda it: self.edit_text(it) if it.pic.text else None)
        c.delete_pressed.connect(self.delete_selected)
        c.duplicate_pressed.connect(self.duplicate_selected)
        c.rotate_pressed.connect(self.rotate_selected)
        self._change_paper(0)
        self._show_connection()
        c.layout_changed.connect(self._mark_dirty)
        for signal in (self.cut.changed, self.paper.changed, self.offset.valueChanged, self.spacing.valueChanged,
                       self.margin.valueChanged, self.allow_rotate.toggled):
            signal.connect(self._mark_dirty)
        for keys, action in (("Ctrl+N", self.new_project), ("Ctrl+O", self.open_project), ("Ctrl+S", self.save_project),
                             ("Ctrl+Shift+S", lambda: self.save_project(True))):
            QShortcut(QKeySequence(keys), self, action)
        self._show_title()
        screen = QApplication.primaryScreen().availableGeometry()
        self.resize(min(1180, screen.width() - 40), min(860, screen.height() - 60))
        self.link.connect()

    # ---------- construction ----------
    def _header(self):
        w = QFrame(objectName="header")
        h = QHBoxLayout(w)
        h.setContentsMargins(18, 8, 16, 8)
        t = QVBoxLayout()
        t.setSpacing(0)
        t.addWidget(label("LienePrint", "title"))
        t.addWidget(label("Offline sticker and photo printing", "subtitle"))
        h.addLayout(t)
        h.addSpacing(18)
        for b in (button("New", self.new_project, tip="New empty sheet (Ctrl+N)"),
                  button("Open...", self.open_project, tip="Open a saved project (Ctrl+O)"),
                  button("Save", self.save_project, tip="Save the project (Ctrl+S)"),
                  button("Save as...", lambda: self.save_project(True), tip="Save the project under a new name (Ctrl+Shift+S)")):
            h.addWidget(b)
        h.addStretch(1)
        self.dot = QLabel()
        self.dot.setFixedSize(12, 12)
        self.conn_text = label("", "conn")
        self.access_btn = button("Set up USB access...", self.setup_access)
        self.conn_btn = button("Connect", self._toggle_connection)
        for x in (self.dot, self.conn_text, self.access_btn, self.conn_btn):
            h.addWidget(x)
        return w

    def _sidebar(self):
        inner = QWidget(objectName="side")
        v = QVBoxLayout(inner)
        v.setContentsMargins(14, 14, 10, 4)
        v.setSpacing(10)

        c = Card("Pictures")
        c.add(row(button("Add pictures", self.add_pictures, True), button("Add text", self.add_text, True), button("Clear", self.clear_sheet)))
        c.add(label("Or drag files onto the sheet. Text and transparent PNGs are cut around their shape.", "muted", True))
        v.addWidget(c)

        c = Card("Paper")
        self.paper = c.add(Segmented("Sticker sheet 4x7", "Photo paper 6x4"))
        self.paper.changed.connect(self._change_paper)
        self.paper_note = c.add(label("", "muted", True))
        v.addWidget(c)

        c = Card("Cutting and layout")
        self.cut = c.add(Segmented("No cut", "Shape", "Box", index=1))
        self.cut.changed.connect(self._schedule_overlay)
        self.offset, self.spacing, self.margin = number(0, 15, 2), number(0, 20, 2), number(0, 20, 3)
        c.add(field("Border offset (mm)", self.offset))
        c.add(field("Gap between stickers (mm)", self.spacing))
        c.add(field("Edge margin (mm)", self.margin))
        self.offset.valueChanged.connect(self._schedule_overlay)
        self.allow_rotate = c.add(QCheckBox("Rotate pieces to fit better"))
        self.allow_rotate.setChecked(True)
        c.add(row(button("Auto-nest", self.auto_nest, tip="Pack everything on the sheet"),
                  button("Fill with copies", self.fill_copies, tip="Repeat the selected picture (or all of them) until the sheet is full")))
        v.addWidget(c)

        self.sel_card = c = Card("Selected picture")
        self.width_mm = number(3, 400, 50)
        self.width_mm.valueChanged.connect(self._width_edited)
        c.add(field("Width (mm)", self.width_mm))
        self.size_label = c.add(label("", "muted", True))
        self.edit_btn = c.add(button("Edit text...", lambda: self.edit_text(self.canvas.selected)))
        rot = button("Rotate", self.rotate_selected)
        dup = button("Duplicate", self.duplicate_selected)
        rem = button("Delete", self.delete_selected, kind="danger")
        fit = button("Fit to sheet", lambda: self._fit(False))
        fill = button("Fill sheet (crop)", lambda: self._fit(True))
        c.add(row(rot, dup, rem))
        c.add(row(fit, fill))
        self._sel_widgets = [self.width_mm, self.edit_btn, rot, dup, rem, fit, fill]
        v.addWidget(c)
        v.addStretch(1)

        scroll = QScrollArea(widgetResizable=True)
        scroll.setFrameShape(QFrame.Shape.NoFrame)
        scroll.setHorizontalScrollBarPolicy(Qt.ScrollBarPolicy.ScrollBarAlwaysOff)
        scroll.setWidget(inner)

        c = Card("Print")
        self.copies = number(1, 20, 1, 1)
        c.add(field("Copies", self.copies))
        self.print_btn = c.add(button("Print", self.do_print, True))
        self.print_btn.setMinimumHeight(42)
        self.resume_btn = c.add(button("Clear printer error", self.clear_error, kind="warn"))
        side = QWidget(objectName="side")
        o = QVBoxLayout(side)
        o.setContentsMargins(0, 0, 0, 0)
        o.addWidget(scroll, 1)
        p = QHBoxLayout()
        p.setContentsMargins(14, 0, 10, 14)
        p.addWidget(c)
        o.addLayout(p)
        side.setFixedWidth(max(340, inner.sizeHint().width() + 14))
        return side

    def _statusbar(self):
        w = QFrame(objectName="statusBar")
        h = QHBoxLayout(w)
        h.setContentsMargins(12, 4, 6, 4)
        self.status = label("Add pictures to start.", wrap=True)
        h.addWidget(self.status, 1)
        b = button("Show log", lambda: None)
        b.setProperty("flat", True)

        def toggle():
            self.log_box.setVisible(self.log_box.isHidden())
            b.setText("Show log" if self.log_box.isHidden() else "Hide log")
        b.clicked.connect(toggle)
        h.addWidget(b)
        return w

    # ---------- helpers (log and set_status may be called from any thread) ----------
    def log(self, s):
        self._ui.emit(lambda: self.log_box.appendPlainText(s if len(s) <= 600 else s[:600] + "..."))

    def set_status(self, s):
        self._ui.emit(lambda: self.status.setText(s))

    def _ask(self, title, text):
        return QMessageBox.question(self, title, text) == QMessageBox.StandardButton.Yes

    def _busy(self, work):
        QApplication.setOverrideCursor(Qt.CursorShape.WaitCursor)
        try:
            return work()
        finally:
            QApplication.restoreOverrideCursor()

    def settings(self):
        return layout.Settings(self.media, self.cut.index, self.offset.value(), self.spacing.value(), self.margin.value(),
                               self.allow_rotate.isChecked())

    # ---------- connection ----------
    def _toggle_connection(self):
        if not self.link.wanted:
            self.link.connect()
        elif self.printing:
            QMessageBox.information(self, "LienePrint", "Wait for the current print to finish.")
        else:
            self.link.disconnect()

    def _show_connection(self):
        st = self.link.state
        self.dot.setStyleSheet("background: %s; border-radius: 6px;" % self.DOTS[st])
        self.conn_text.setText(self.link.detail)
        self.conn_btn.setText("Disconnect" if self.link.wanted else "Connect")
        self.access_btn.setVisible(st == device.NO_ACCESS)
        self.resume_btn.setVisible(st == device.ATTENTION)

    def setup_access(self):
        if not self._ask("Set up USB access", "Linux doesn't let normal users open this printer yet.\n\nLienePrint can add a small "
                         "system rule (%s) that allows it. You'll be asked for your password, and it's only needed once.\n\nAdd it now?"
                         % usbaccess.RULE_PATH):
            return
        self.access_btn.setEnabled(False)

        def work():
            err = usbaccess.install()

            def done():
                self.access_btn.setEnabled(True)
                if err:
                    QMessageBox.warning(self, "Set up USB access", err)
                else:
                    self.status.setText("USB access is set up. If the printer isn't found, unplug it and plug it back in.")
                self.link.poke()
            self._ui.emit(done)
        threading.Thread(target=work, daemon=True).start()

    def clear_error(self):
        def work():
            self.link.use(lambda p: p.resume())
            time.sleep(1.5)
            self.set_status("Sent “clear error” to the printer.")
        self._run_printer(work)

    # ---------- projects ----------
    def _mark_dirty(self, *_):
        if not self.dirty and not self._loading:
            self.dirty = True
            self._show_title()

    def _project_name(self):
        return os.path.splitext(os.path.basename(self.project_path))[0] if self.project_path else "Untitled"

    def _show_title(self):
        self.setWindowTitle("%s%s - LienePrint" % (self._project_name(), " *" if self.dirty else ""))

    def _set_project(self, path):
        self.project_path, self.dirty = path, False
        self._show_title()

    def _confirm_discard(self):
        """True = go ahead (saved, discarded, or nothing to lose)."""
        if not self.dirty or not (self.canvas.items or self.project_path):
            return True
        b = QMessageBox.StandardButton
        r = QMessageBox.question(self, "LienePrint", "Save changes to %s?" % (self._project_name() if self.project_path else "this sheet"),
                                 b.Save | b.Discard | b.Cancel, b.Save)
        return self.save_project() if r == b.Save else r == b.Discard

    def _replace_items(self, items):
        self.canvas.items[:] = items
        self.canvas.selected = None
        self.canvas.changed()

    def new_project(self):
        if not self._confirm_discard():
            return
        self._loading = True
        try:
            self._replace_items([])
        finally:
            self._loading = False
        self._set_project(None)
        self.set_status("New sheet.")

    @staticmethod
    def _project_folder():
        return os.path.join(QStandardPaths.writableLocation(QStandardPaths.StandardLocation.DocumentsLocation), "LienePrint projects")

    def open_project(self):
        if not self._confirm_discard():
            return
        start = os.path.dirname(self.project_path) if self.project_path else self._project_folder()
        if not os.path.isdir(start):
            start = os.path.dirname(start)
        path, _ = QFileDialog.getOpenFileName(self, "Open project", start, "LienePrint project (*%s);;All files (*)" % project.EXT)
        if path:
            self.load_project(path)

    def open_files(self, files):
        """Files dropped on the sheet or given on the command line: one project, or pictures."""
        if len(files) == 1 and project.is_project(files[0]):
            if self._confirm_discard():
                self.load_project(files[0])
        else:
            self.load_files(files)

    def load_project(self, path):
        path = os.path.abspath(path)
        try:
            p = self._busy(lambda: project.load(path))
        except (project.ProjectError, OSError) as e:
            QMessageBox.warning(self, "Open project", "Could not open %s:\n%s"
                                % (os.path.basename(path), getattr(e, "strerror", None) or e))
            return False
        self._loading = True
        try:
            self._replace_items([])          # first, so switching paper doesn't rescale the loaded pictures
            i = 1 if p.paper == device.PHOTO_4X6 else 0
            self.paper.index = i
            self._change_paper(i)
            self.cut.index = p.cut
            self.offset.setValue(p.offset_mm)
            self.spacing.setValue(p.spacing_mm)
            self.margin.setValue(p.margin_mm)
            self.allow_rotate.setChecked(p.allow_rotate)
            self._replace_items(p.items)
        finally:
            self._loading = False
        self._last_text = next((it.pic.text.clone() for it in reversed(p.items) if it.pic.text), self._last_text)
        self._set_project(path)
        self.set_status("Opened %s (%d picture%s)." % (os.path.basename(path), len(p.items), "" if len(p.items) == 1 else "s"))
        return True

    def _ask_save_path(self):
        start = self.project_path
        if not start:
            folder = self._project_folder()
            try:
                os.makedirs(folder, exist_ok=True)
            except OSError:
                folder = os.path.expanduser("~")
            start = os.path.join(folder, "My stickers" + project.EXT)
        path, _ = QFileDialog.getSaveFileName(self, "Save project", start, "LienePrint project (*%s)" % project.EXT)
        if path and not project.is_project(path):
            path += project.EXT              # the dialog only asked about the name without the ending
            if os.path.exists(path) and not self._ask("Save project", "%s already exists. Replace it?" % os.path.basename(path)):
                return ""
        return path

    def save_project(self, save_as=False):
        """True if the project was saved."""
        path = self.project_path if self.project_path and not save_as else self._ask_save_path()
        if not path:
            return False
        p = project.Project(self.media, self.cut.index, self.offset.value(), self.spacing.value(), self.margin.value(),
                            self.allow_rotate.isChecked(), list(self.canvas.items))
        try:
            self._busy(lambda: project.save(path, p))
        except (project.ProjectError, OSError, RuntimeError) as e:
            QMessageBox.warning(self, "Save project", "Could not save the project:\n%s" % (getattr(e, "strerror", None) or e))
            return False
        self._set_project(path)
        self.set_status("Saved %s." % os.path.basename(path))
        return True

    # ---------- sheet ----------
    def _change_paper(self, i):
        old, m = self.media, (device.STICKER_4X7, device.PHOTO_4X6)[i]
        self.media = m
        if old != m:
            f = min(m.w / old.w, m.h / old.h)
            for it in self.canvas.items:
                it.x, it.y, it.scale = it.x * f, it.y * f, it.scale * f
        self.canvas.page_w, self.canvas.page_h = m.w, m.h
        self.cut.setEnabled(m.can_cut)
        self.offset.setEnabled(m.can_cut)
        self.paper_note.setText("Prints and cuts." if m.can_cut else "Print only - the cutter can't take 6x4 paper.")
        self.canvas.changed()
        self._selection_changed()

    def _schedule_overlay(self, *_):
        self._overlay_timer.start()

    def _rebuild_overlay(self):
        s = self.settings()
        self.canvas.overlay = None
        if s.cut != layout.CUT_NONE and self.canvas.items:
            self.canvas.overlay = layout.outline_image(layout.cut_mask(self.canvas.items, s)[0])
        self.canvas.update()

    def add_pictures(self):
        start = QStandardPaths.writableLocation(QStandardPaths.StandardLocation.PicturesLocation)
        files, _ = QFileDialog.getOpenFileNames(self, "Add pictures", start,
                                                "Pictures (*.png *.jpg *.jpeg *.bmp *.gif *.tif *.tiff *.webp *.svg);;All files (*)")
        if files:
            self.load_files(files)

    def clear_sheet(self):
        if self.canvas.items and self._ask("Clear sheet", "Remove all pictures from the sheet?"):
            self.canvas.items.clear()
            self.canvas.selected = None
            self.canvas.changed()
            self.set_status("Sheet cleared.")

    def load_files(self, files):
        s, items = self.settings(), self.canvas.items

        def work():
            fresh, errors = [], []
            for f in files:
                try:
                    it = layout.Item(layout.Pic.load(f))
                    layout.default_size(it, s)
                    fresh.append(it)
                except Exception as e:
                    errors.append("%s: %s" % (os.path.basename(f), e))
            failed = []
            if not self.media.can_cut and not items and len(fresh) == 1:
                w, h = fresh[0].src_size()
                if s.allow_rotate and (w > h) != (s.page_w > s.page_h):  # turn a landscape photo instead of cropping it
                    fresh[0].rot = 1
                layout.fit_page(fresh[0], s, True)
            elif fresh:
                failed = layout.place_new(items, fresh, s)
            for k, it in enumerate(failed):
                it.x = it.y = 20.0 + 30 * k
            return fresh, errors, failed
        fresh, errors, failed = self._busy(work)
        if fresh:
            items.extend(fresh)
            self.canvas.selected = fresh[-1]
            self.canvas.changed()
            msg = "Added %d picture%s." % (len(fresh), "" if len(fresh) == 1 else "s")
            if failed:
                msg += " %d didn't fit in the free space - resize or use Auto-nest." % len(failed)
            self.set_status(msg)
        if errors:
            QMessageBox.warning(self, "Some files could not be opened", "\n".join(errors[:15]))

    def add_text(self):
        d = TextDialog(self, self._last_text, False)
        if d.exec() != QDialog.DialogCode.Accepted:
            return
        self._last_text = d.spec.clone()
        pic, scale = textlabel.make_pic(d.spec)
        s, it = self.settings(), layout.Item(pic, scale=scale)
        it.scale *= min(1.0, (s.page_w - 2 * s.margin_px) / it.w)
        if layout.place_new(self.canvas.items, [it], s):
            it.x = it.y = 20.0
            self.set_status("Added text, but there was no free space for it - move or resize things.")
        else:
            self.set_status("Added text. Double-click it to edit.")
        self.canvas.items.append(it)
        self.canvas.selected = it
        self.canvas.changed()

    def edit_text(self, item):
        """Edits a label; every copy of it on the sheet is updated too."""
        if item is None or item.pic.text is None:
            return
        spec = item.pic.text.clone()
        spec.size_mm = round(textlabel.size_mm_of(item) * 2) / 2
        d = TextDialog(self, spec, True)
        if d.exec() != QDialog.DialogCode.Accepted:
            return
        self._last_text = d.spec.clone()
        old, (pic, scale) = item.pic, textlabel.make_pic(d.spec)

        def swap(it):
            it.pic, it.scale = pic, scale
        copies = [it for it in self.canvas.items if it.pic is old]
        for it in copies:
            it.recenter(swap)
        self.canvas.changed()
        self._selection_changed()
        self.set_status("Updated %d copies of the label. Use Auto-nest if they now overlap." % len(copies) if len(copies) > 1 else "Text updated.")

    def auto_nest(self):
        items = self.canvas.items
        if not items:
            return
        failed = self._busy(lambda: layout.nest_all(items, self.settings()))
        self.canvas.changed()
        self._selection_changed()
        self.set_status("%d picture(s) didn't fit and were left where they were. Make them smaller or remove some." % len(failed)
                        if failed else "Packed %d picture(s)." % len(items))

    def fill_copies(self):
        items, sel = self.canvas.items, self.canvas.selected
        if not items:
            return
        templates = [sel] if sel else list({id(it.pic): it for it in reversed(items)}.values())[::-1]
        added = self._busy(lambda: layout.fill_with_copies(items, templates, self.settings()))
        items.extend(added)
        self.canvas.changed()
        self._selection_changed()
        self.set_status("Added %d cop%s. %d on the sheet." % (len(added), "y" if len(added) == 1 else "ies", len(items))
                        + ("" if sel else " (Select one picture first to fill with only that one.)"))

    # ---------- selected picture ----------
    def _selection_changed(self):
        sel = self.canvas.selected
        for w in self._sel_widgets:
            w.setEnabled(sel is not None)
        self.edit_btn.setVisible(sel is not None and sel.pic.text is not None)
        if sel is None:
            self.size_label.setText("Click a picture on the sheet to select it.")
            return
        self._updating = True
        self.width_mm.setValue(layout.px_to_mm(sel.w))
        self._updating = False
        self._show_size(sel)

    def _show_size(self, sel):
        self.size_label.setText("%.1f x %.1f mm  -  %s" % (layout.px_to_mm(sel.w), layout.px_to_mm(sel.h), sel.pic.name))

    def _width_edited(self, mm):
        sel = self.canvas.selected
        if self._updating or sel is None:
            return
        sel.recenter(lambda it: setattr(it, "scale", layout.mm_to_px(mm) / it.src_size()[0]))
        self._show_size(sel)
        self.canvas.changed()

    def rotate_selected(self):
        sel = self.canvas.selected
        if sel:
            sel.recenter(lambda it: setattr(it, "rot", (it.rot + 1) % 4))
            self.canvas.changed()
            self._selection_changed()

    def duplicate_selected(self):
        sel = self.canvas.selected
        if sel:
            c = sel.clone()
            if layout.place_new(self.canvas.items, [c], self.settings()):
                c.x, c.y = sel.x + 40, sel.y + 40
            self.canvas.items.append(c)
            self.canvas.selected = c
            self.canvas.changed()

    def delete_selected(self):
        sel = self.canvas.selected
        if sel:
            self.canvas.items.remove(sel)
            self.canvas.selected = None
            self.canvas.changed()

    def _fit(self, cover):
        sel = self.canvas.selected
        if sel:
            layout.fit_page(sel, self.settings(), cover)
            self.canvas.changed()
            self._selection_changed()

    # ---------- printing ----------
    def _run_printer(self, work):
        if not self.link.wanted:
            self.link.connect()
        self.printing = True
        self.print_btn.setEnabled(False)
        self.resume_btn.setEnabled(False)

        def done():
            self.printing = False
            self.print_btn.setEnabled(True)
            self.resume_btn.setEnabled(True)

        def run():
            try:
                work()
            except Exception as e:
                self.set_status("Error: %s" % e)
                self.log("ERROR %s" % e)
            finally:
                self.link.poke()
                self._ui.emit(done)
        threading.Thread(target=run, daemon=True).start()

    def do_print(self):
        items, s, media = self.canvas.items, self.settings(), self.media
        if not items:
            QMessageBox.information(self, "Print", "Add some pictures first.")
            return
        plt = None
        try:
            if s.cut != layout.CUT_NONE:
                mask, off = self._busy(lambda: layout.cut_mask(items, s))
                if off and not self._ask("Cut lines", "Some cut lines touch or run off the edge of the sheet. Print anyway?"):
                    return
                plt = self._busy(lambda: cutpath.generate(mask))
            jpg = self._busy(lambda: layout.jpeg(layout.render_page(items, s.page_w, s.page_h)))
        except Exception as e:
            QMessageBox.warning(self, "Print", "Could not prepare the print: %s" % e)
            return
        copies = self.copies.value()
        self.set_status("Connecting to the printer...")
        self._run_printer(lambda: self._print_job(media, jpg, plt, copies))

    def _print_job(self, media, jpg, plt, copies):
        job = self.link.use(lambda p: p.send_job(media, jpg, plt, copies, self.set_status))
        self.set_status("Job %d sent. Printing..." % job)

        def info(p):
            p.quiet = True
            try:
                return p.job_info(job)
            finally:
                p.quiet = False
        misses, end = 0, time.monotonic() + 1800
        while time.monotonic() < end:
            time.sleep(2)
            try:
                j = self.link.use(info)
                misses = 0
            except device.PrinterError:              # the job runs on the printer; a hiccup here doesn't stop it
                misses += 1
                if misses >= 5 or not self.link.wanted:
                    raise device.PrinterError("Lost contact with the printer. Job %d may still be printing." % job)
                continue
            if j is None:
                self.set_status("Job %d finished." % job)
                return
            state = int(j.get("job-state", 0))
            if state == 9:
                self.set_status("Job %d done." % job)
                return
            if state in (7, 8):
                self.set_status("Job %d was stopped by the printer (reason %s). Check the paper, then “Clear printer error”."
                                % (job, j.get("job-state-reason", "?")))
                return
            cuts = int(j.get("cut-contours") or 0)
            self.set_status("Job %d: printing (stage %s%s)" % (job, j.get("job-sub-state", "?"),
                            ", cutting %s/%d" % (j.get("cutting-progress", "?"), cuts) if cuts else ""))

    def closeEvent(self, e):
        if self.printing and not self._ask("LienePrint", "A job is still being sent or printed. Quit anyway?"):
            e.ignore()
            return
        if not self._confirm_discard():
            e.ignore()
            return
        self.link.wanted = False
        e.accept()
