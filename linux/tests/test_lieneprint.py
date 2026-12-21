"""Run with:  python -m unittest discover -s tests   (from the linux/ folder; needs no printer)"""
import json
import os
import re
import sys
import tempfile
import time
import unittest
from dataclasses import replace
from unittest import mock

os.environ.setdefault("QT_QPA_PLATFORM", "offscreen")
sys.path[:0] = [os.path.join(os.path.dirname(__file__), ".."), os.path.dirname(__file__)]

import numpy as np
from PySide6.QtCore import QRectF, Qt
from PySide6.QtGui import QColor, QImage, QPainter
from PySide6.QtWidgets import QApplication, QMessageBox

from fake_printer import FakeTransport
from lieneprint import cutpath, device, layout, masks, project, textlabel

app = QApplication.instance() or QApplication([])


def disc(size=600, colour="red"):
    img = QImage(size, size, QImage.Format.Format_ARGB32_Premultiplied)
    img.fill(Qt.GlobalColor.transparent)
    p = QPainter(img)
    p.setBrush(QColor(colour))
    p.drawEllipse(QRectF(5, 5, size - 10, size - 10))
    p.end()
    return layout.Pic(img, "disc")


class Masks(unittest.TestCase):
    def test_dilate_matches_brute_force(self):
        rng = np.random.default_rng(1)
        m = rng.random((60, 70)) > 0.995
        yy, xx = np.nonzero(m)
        Y, X = np.mgrid[:60, :70]
        for d in (1, 4, 13):
            want = (((Y[..., None] - yy) ** 2 + (X[..., None] - xx) ** 2) <= d * d).any(-1)
            np.testing.assert_array_equal(masks.dilate(m, d), want)

    def test_holes_filled_and_nested_blob_ignored(self):
        m = np.zeros((50, 50), bool)
        m[5:45, 5:45] = True
        m[10:40, 10:40] = False
        m[20:25, 20:25] = True
        self.assertEqual(masks.fill_holes(m).sum(), 1600)
        self.assertEqual(len(masks.outer_contours(m)), 1)

    def test_trace_visits_every_border_pixel(self):
        rng = np.random.default_rng(3)
        for _ in range(30):
            m = masks.fill_holes(masks.dilate(rng.random((40, 40)) > 0.99, 3))
            p = np.pad(m, 1)
            border = m & ~(p[1:-1, :-2] & p[1:-1, 2:] & p[:-2, 1:-1] & p[2:, 1:-1])
            seen = np.zeros_like(m)
            for c in masks.outer_contours(m):
                for x, y in c:
                    seen[y, x] = True
            np.testing.assert_array_equal(seen, border)


class CutPath(unittest.TestCase):
    def test_rectangle_matches_reference(self):
        """Numbers from the original Windows cut generator for the same mask; 4 units = 0.1 mm."""
        m = np.zeros((2100, 1200), bool)
        m[400:1000, 300:700] = True
        text = cutpath.generate(m).decode()
        self.assertTrue(text.startswith("IN VER0.1.0 KP42 U"))
        self.assertTrue(text.endswith(" U6476,0  @ "))
        want = [(3688, 1036), (3688, 1036), (3708, 1030), (3719, 1016), (3725, 1002), (5781, 1002), (5781, 2374), (3725, 2374),
                (3725, 1002), (3719, 986), (3708, 972), (3688, 965)]
        got = [(int(a), int(b)) for a, b in re.findall(r"[UD](\d+),(\d+)", text)][:-1]
        self.assertEqual(len(got), len(want))
        self.assertLessEqual(np.abs(np.array(got) - want).max(), 4)

    def test_simplified_outline_stays_within_a_tenth_of_a_mm(self):
        Y, X = np.mgrid[:900, :900]
        for r in (60, 200, 400):
            c = masks.outer_contours((X - 450) ** 2 + (Y - 450) ** 2 <= r * r)[0]
            s = np.array(cutpath.simplify(c), float)
            a, b = s, np.roll(s, -1, 0)
            q = np.array(c, float)[:, None]
            t = np.clip(((q - a) * (b - a)).sum(-1) / ((b - a) ** 2).sum(-1), 0, 1)[..., None]
            d = np.sqrt(((q - a - t * (b - a)) ** 2).sum(-1)).min(1)
            self.assertLess(layout.px_to_mm(d.max()), 0.15)

    def test_never_negative_and_empty_is_an_error(self):
        m = np.zeros((2100, 1200), bool)
        with self.assertRaises(ValueError):
            cutpath.generate(m)
        m[:300, :300] = m[1800:, 900:] = True
        self.assertNotIn("-", cutpath.generate(m).decode())


class Layout(unittest.TestCase):
    def test_fill_has_no_overlap_and_keeps_margins(self):
        s = layout.Settings(device.STICKER_4X7)
        it = layout.Item(disc())
        it.scale = 0.4
        items = [it]
        items += layout.fill_with_copies(items, [it], s)
        self.assertGreater(len(items), 10)
        shapes = [layout.cut_mask([i], s) for i in items]
        self.assertFalse(any(off for _, off in shapes))
        self.assertEqual(sum(m.astype(int) for m, _ in shapes).max(), 1)
        ys, xs = np.nonzero(sum(m.astype(int) for m, _ in shapes))
        edge = s.margin_px - layout.CELL
        self.assertGreaterEqual(min(ys.min(), xs.min(), 2099 - ys.max(), 1199 - xs.max()), edge)
        self.assertEqual(len(cutpath.paths(layout.cut_mask(items, s)[0])), len(items))

    def test_photo_paper_never_cuts(self):
        self.assertEqual(layout.Settings(device.PHOTO_4X6, layout.CUT_SHAPE).cut, layout.CUT_NONE)

    def test_off_page_is_reported(self):
        s = layout.Settings(device.STICKER_4X7)
        self.assertTrue(layout.cut_mask([layout.Item(disc(), x=-100, y=300)], s)[1])
        self.assertTrue(layout.cut_mask([layout.Item(disc(), x=-5000, y=300)], s)[1])

    def test_text_size(self):
        for style in range(3):
            pic, scale = textlabel.make_pic(textlabel.TextSpec("Hello\nworld " * 9, size_mm=10, style=style))
            self.assertAlmostEqual(textlabel.size_mm_of(layout.Item(pic, scale=scale)), 10)
        textlabel.make_pic(textlabel.TextSpec(""))


class Protocol(unittest.TestCase):
    def test_print_and_cut_payload(self):
        for split in (False, True):
            t = FakeTransport(split_replies=split)
            jpg, plt = bytes(range(256)) * 200, b"IN VER" * 50
            job = device.Printer(t).send_job(device.STICKER_4X7, jpg, plt, 2)
            j = t.jobs[job]
            self.assertEqual(j["data"], plt + jpg)
            self.assertEqual(j["parts"][0], {"channel": 0, "copies": 2, "file-size": len(jpg), "media-size": 5013, "media-type": 2030, "job-type": 600})
            self.assertEqual(j["parts"][1], {"file-size": len(plt), "job-type": 600})

    def test_photo_payload_and_errors(self):
        t = FakeTransport()
        p = device.Printer(t)
        job = p.send_job(device.PHOTO_4X6, b"x" * 30000, None, 1)
        self.assertEqual(t.jobs[job]["parts"][0]["job-type"], 0)
        with self.assertRaises(device.PrinterError):
            p.send_job(device.PHOTO_4X6, b"x", b"cut", 1)
        with self.assertRaises(device.PrinterError):
            p.call("nonsense", {})
        with self.assertRaises(device.PrinterError):
            device.Printer(FakeTransport(reject_data=True)).send_job(device.PHOTO_4X6, b"x", None, 1)


class Window(unittest.TestCase):
    def wait(self, cond, seconds=12):
        end = time.time() + seconds
        while not cond() and time.time() < end:
            app.processEvents()
            time.sleep(0.01)
        self.assertTrue(cond())

    def test_print_through_the_window(self):
        from lieneprint.window import MainWindow
        t = FakeTransport(state="60")
        w = MainWindow(lambda log: device.Printer(t, log))
        w.show()
        self.wait(lambda: "attention" in w.conn_text.text())
        self.assertTrue(w.resume_btn.isVisible())
        w.clear_error()
        self.wait(lambda: w.conn_text.text() == "Connected - ready" and not w.printing)
        it = layout.Item(disc())
        layout.default_size(it, w.settings())
        w.canvas.items.append(it)
        w.canvas.selected = it
        w.fill_copies()
        w.do_print()
        self.wait(lambda: w.status.text().endswith("done.") and not w.printing)
        data = next(iter(t.jobs.values()))
        self.assertEqual(len(data["data"]), data["want"])
        plt, jpg = data["data"].split(b"  @ ", 1)
        self.assertEqual(plt.count(b"U"), len(w.canvas.items) + 1)
        img = QImage.fromData(jpg)
        self.assertEqual((img.width(), img.height()), (1200, 2100))
        w._change_paper(1)
        w.do_print()
        self.wait(lambda: len(t.jobs) == 2 and not w.printing)
        self.assertTrue(t.jobs[42]["data"].startswith(b"\xff\xd8"))
        w.dirty = False                      # closing asks about unsaved changes
        w.close()

    def test_landscape_photo_is_turned_to_fit(self):
        from lieneprint.window import MainWindow
        with tempfile.TemporaryDirectory() as d:
            f = os.path.join(d, "a.png")
            img = QImage(1800, 1200, QImage.Format.Format_RGB32)
            img.fill(0xff336699)
            img.save(f)
            for rotate, expected in ((True, (1200, 1800)), (False, (2700, 1800))):
                w = MainWindow(lambda log: device.Printer(FakeTransport(), log))
                w._change_paper(1)
                w.allow_rotate.setChecked(rotate)
                w.load_files([f])
                it = w.canvas.items[0]
                self.assertEqual((round(it.w), round(it.h)), expected)
                w.dirty = False
                w.close()


class ProjectTest(unittest.TestCase):
    def setUp(self):
        d = tempfile.TemporaryDirectory()
        self.addCleanup(d.cleanup)
        self.path = os.path.join(d.name, "Zine fair.lieneprint")

    def window(self):
        from lieneprint.window import MainWindow
        w = MainWindow(lambda log: device.Printer(FakeTransport(), log))
        self.addCleanup(w.close)
        self.addCleanup(setattr, w, "dirty", False)
        return w

    @staticmethod
    def photo():
        img = QImage(90, 60, QImage.Format.Format_RGB32)
        img.fill(0xff336699)
        return layout.Pic(img, "photo.jpg")

    def test_round_trip(self):
        text, scale = textlabel.make_pic(textlabel.TextSpec("Zine\nFair é", border=True, italic=True, style=textlabel.OUTLINE,
                                                            align=textlabel.RIGHT, fore="#123456", size_mm=11.5))
        d = disc(200)
        items = [layout.Item(d, 1, -3.5, 20.25, 0.5), layout.Item(self.photo(), 3, 100, 200, 2), layout.Item(d, 0, 400, 500, 0.75),
                 layout.Item(text, 0, 50, 900, scale)]
        project.save(self.path, project.Project(device.PHOTO_4X6, layout.CUT_BOX, 1.5, 0, 4, False, items))
        p = project.load(self.path)
        self.assertEqual((p.paper, p.cut, p.offset_mm, p.spacing_mm, p.margin_mm, p.allow_rotate),
                         (device.PHOTO_4X6, layout.CUT_BOX, 1.5, 0, 4, False))
        self.assertEqual([(i.rot, i.x, i.y, i.scale, i.pic.name) for i in p.items], [(i.rot, i.x, i.y, i.scale, i.pic.name) for i in items])
        self.assertIs(p.items[0].pic, p.items[2].pic)
        self.assertEqual(p.items[0].pic.src, d.src)
        self.assertEqual([i.pic.has_alpha for i in p.items], [True, False, True, True])
        self.assertEqual(p.items[3].pic.text, replace(text.text, font=text.text.font or textlabel.default_font()))
        self.assertAlmostEqual(textlabel.size_mm_of(p.items[3]), 11.5)
        with open(self.path, encoding="utf-8") as f:
            first = json.load(f)
        self.assertEqual([x["format"] for x in first["pictures"]], ["png", "jpeg", "png"])
        self.assertEqual(first["pictures"][2]["text"]["text"], "Zine\r\nFair é")
        project.save(self.path, p)                       # saving again must not recompress the photo
        with open(self.path, encoding="utf-8") as f:
            self.assertEqual(json.load(f), first)
        self.assertEqual(os.listdir(os.path.dirname(self.path)), ["Zine fair.lieneprint"])

    def test_long_label_keeps_its_size(self):
        pic, scale = textlabel.make_pic(textlabel.TextSpec("A label too long for full resolution", size_mm=6))
        self.assertLess(pic.text_k, 1)
        project.save(self.path, project.Project(items=[layout.Item(pic, scale=scale)]))
        self.assertAlmostEqual(textlabel.size_mm_of(project.load(self.path).items[0]), 6)

    def test_opens_what_the_windows_app_writes(self):
        png = project._encode(disc(40))[1]
        with open(self.path, "w", encoding="utf-8") as f:   # laid out as LienePrint/Project.cs does
            f.write('{"format":"lieneprint-project","version":1,"paper":"sticker-4x7","cut":"none","offsetMm":2.5,"spacingMm":1,'
                    '"marginMm":3,"allowRotate":true,"pictures":[{"name":"a\\u0026b.png","image":"%s","format":"png"},'
                    '{"name":"Text: Hi there","image":"%s","format":"png","text":{"text":"Hi\\r\\nthere","font":"Segoe UI","bold":true,'
                    '"italic":false,"align":"left","style":"plain","fore":"White","back":"#FFECA0","border":false,"sizeMm":8}}],'
                    '"items":[{"pic":0,"x":12.5,"y":-1,"scale":0.33333334,"rot":2},{"pic":1,"x":1E-05,"y":3,"scale":0.39,"rot":0}]}' % (png, png))
        p = project.load(self.path)
        t = p.items[1].pic.text
        self.assertEqual((p.cut, p.offset_mm, p.items[0].pic.name, p.items[0].rot), (layout.CUT_NONE, 2.5, "a&b.png", 2))
        self.assertEqual((t.text, t.font, t.align, t.style, t.fore, t.back),
                         ("Hi\nthere", "Segoe UI", textlabel.LEFT, textlabel.PLAIN, "#ffffff", "#ffeca0"))

    def test_bad_files_give_a_clear_error(self):
        head = '{"format":"lieneprint-project",'
        for data, message in (("\x89PNG", "not a LienePrint project"), ("[]", "not a LienePrint project"), ("{}", "not a LienePrint project"),
                              (head + '"version":2}', "newer"), (head + '"pictures":[{"name":"x","image":"AAAA"}]}', "damaged")):
            with open(self.path, "w", encoding="latin-1") as f:
                f.write(data)
            with self.assertRaisesRegex(project.ProjectError, message):
                project.load(self.path)
        with open(self.path, "w") as f:
            f.write(head + '"paper":[],"cut":7,"offsetMm":1%s,"items":[{"pic":0},3]}' % ("0" * 400))
        self.assertEqual(project.load(self.path), project.Project())

    def test_failed_save_keeps_the_old_project(self):
        project.save(self.path, project.Project(offset_mm=5))
        with mock.patch.object(project.os, "replace", side_effect=OSError("disk full")), self.assertRaises(OSError):
            project.save(self.path, project.Project(offset_mm=9))
        self.assertEqual(project.load(self.path).offset_mm, 5)
        self.assertEqual(len(os.listdir(os.path.dirname(self.path))), 1)

    def test_window_save_open_new(self):
        w = self.window()
        self.assertEqual(w.windowTitle(), "Untitled - LienePrint")
        w._change_paper(1)
        w.paper.index = 1
        w.canvas.items.append(layout.Item(self.photo(), 1, 10, 20, 3))
        w.canvas.changed()
        w.margin.setValue(7)
        self.assertEqual(w.windowTitle(), "Untitled * - LienePrint")
        with mock.patch("lieneprint.window.QFileDialog.getSaveFileName", return_value=(self.path[:-len(project.EXT)], "")):
            self.assertTrue(w.save_project())
        self.assertEqual(w.windowTitle(), "Zine fair - LienePrint")
        w.new_project()
        self.assertEqual((w.canvas.items, w.windowTitle()), ([], "Untitled - LienePrint"))

        w = self.window()
        w.open_files([self.path])
        it = w.canvas.items[0]
        self.assertEqual((it.rot, it.x, it.y, it.scale), (1, 10, 20, 3))
        self.assertEqual((w.media, w.paper.index, w.canvas.page_h, w.margin.value()), (device.PHOTO_4X6, 1, 1800, 7))
        self.assertFalse(w.dirty)
        w.canvas.selected = it
        w.rotate_selected()
        self.assertTrue(w.dirty)

    def test_unsaved_changes_are_not_lost(self):
        project.save(self.path, project.Project(offset_mm=5))
        w = self.window()
        w.canvas.items.append(layout.Item(self.photo()))
        w.canvas.changed()
        ask, b = "lieneprint.window.QMessageBox.question", QMessageBox.StandardButton
        w.show()
        with mock.patch(ask, return_value=b.Cancel) as q:
            w.new_project()
            w.open_files([self.path])
            self.assertFalse(w.close())
            self.assertEqual((q.call_count, len(w.canvas.items), w.isVisible()), (3, 1, True))
        with mock.patch(ask, return_value=b.Save), mock.patch("lieneprint.window.QFileDialog.getSaveFileName", return_value=("", "")):
            self.assertFalse(w.close())                  # backing out of the file dialog cancels too
        with mock.patch(ask, return_value=b.Discard):
            w.open_files([self.path])
        self.assertEqual((w.canvas.items, w.offset.value()), ([], 5))


if __name__ == "__main__":
    unittest.main()
