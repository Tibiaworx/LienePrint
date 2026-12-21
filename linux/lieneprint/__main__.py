"""LienePrint entry point.

  lieneprint [pictures...]         open the app
  lieneprint FILE.lieneprint       open a saved project
  lieneprint --status              printer info and state (prints nothing on paper)
  lieneprint --resume              clear a stopped printer
  lieneprint --setup-usb           allow this computer's users to use the printer (asks for a password)
  lieneprint --dryrun OUTDIR sticker|photo none|shape|box 0|1 IMAGES...   layout only, no printing
"""
import json
import os
import sys
import time


def _query(resume):
    from . import device
    try:
        p = device.Printer(log=print)
        try:
            if resume:
                p.resume()
                time.sleep(1.5)
            else:
                p.call("get-prop", ["device-info", "mac-address", "auto-off-interval"])
            p.state()
        finally:
            p.close()
    except device.PrinterError as e:
        print("ERROR", e)
        if isinstance(e, device.NoAccess):
            print("Run with --setup-usb once to fix this.")
        return 1
    return 0


def _dryrun(a):
    from PySide6.QtGui import QGuiApplication, QPainter
    from . import cutpath, device, layout
    app = QGuiApplication(sys.argv[:1])  # noqa: F841 (needed for fonts)
    out, paper, cut, fill, files = a[0], a[1], a[2], a[3], a[4:]
    os.makedirs(out, exist_ok=True)
    s = layout.Settings(device.PHOTO_4X6 if paper == "photo" else device.STICKER_4X7, ("none", "shape", "box").index(cut))
    items = [layout.Item(layout.Pic.load(f)) for f in files]
    for it in items:
        layout.default_size(it, s)
        it.scale *= 0.6
    t = time.time()
    failed = layout.nest_all(items, s)
    if fill == "1":
        items += layout.fill_with_copies(items, list(items), s)
    info = {"items": len(items), "failed": len(failed), "layout_s": round(time.time() - t, 2)}
    page = layout.render_page(items, s.page_w, s.page_h)
    with open(os.path.join(out, "page.jpg"), "wb") as f:
        f.write(layout.jpeg(page))
    if s.cut != layout.CUT_NONE:
        t = time.time()
        mask, info["cut_off_page"] = layout.cut_mask(items, s)
        with open(os.path.join(out, "cut.plt"), "wb") as f:
            f.write(cutpath.generate(mask))
        info["cut_s"] = round(time.time() - t, 2)
        layout.outline_image(mask, 0).save(os.path.join(out, "mask.png"))
        g = QPainter(page)
        g.drawImage(0, 0, layout.outline_image(mask))
        g.end()
        page.save(os.path.join(out, "preview.png"))
    print(json.dumps(info))
    return 0


def main():
    a = sys.argv[1:]
    if a and a[0] in ("-h", "--help"):
        print(__doc__)
        return 0
    if a and a[0] in ("--status", "--resume"):
        return _query(a[0] == "--resume")
    if a and a[0] == "--setup-usb":
        from . import usbaccess
        err = usbaccess.install()
        print(err or "USB access is set up.")
        return 1 if err else 0
    if a and a[0] == "--dryrun":
        if len(a) < 6 or a[2] not in ("sticker", "photo") or a[3] not in ("none", "shape", "box"):
            print(__doc__)
            return 2
        return _dryrun(a[1:])

    from PySide6.QtCore import QTimer
    from PySide6.QtWidgets import QApplication
    from .window import MainWindow, use_light_theme
    app = QApplication(sys.argv[:1])
    app.setApplicationName("LienePrint")
    app.setDesktopFileName("lieneprint")
    use_light_theme(app)
    w = MainWindow()
    w.show()
    files = [f for f in a if os.path.isfile(f)]
    if files:
        QTimer.singleShot(0, lambda: w.open_files(files))
    return app.exec()


if __name__ == "__main__":
    sys.exit(main())
