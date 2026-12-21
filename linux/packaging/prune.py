"""Removes the parts of Python, Qt and numpy that LienePrint doesn't use.  prune.py <python prefix>"""
import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

root = Path(sys.argv[1])
lib = root / "lib/python3.12"
site = lib / "site-packages"
qt = site / "PySide6"


def drop(p):
    shutil.rmtree(p) if p.is_dir() and not p.is_symlink() else p.unlink(missing_ok=True)


for d in ("test", "idlelib", "tkinter", "turtledemo", "ensurepip", "lib2to3"):
    drop(lib / d)
for p in [*root.glob("lib/libtcl*"), *root.glob("lib/libtk*"), *root.glob("lib/tcl*"), *root.glob("lib/tk*"), *root.glob("lib/itcl*"),
          *root.glob("lib/thread*"), *lib.glob("lib-dynload/_tkinter*"), *site.glob("pip*"), root / "include", root / "share",
          *site.glob("numpy/**/tests"), *site.rglob("*.pyi"), *site.glob("bin")]:
    drop(p)

keep_modules = {"QtCore", "QtGui", "QtWidgets", "QtDBus", "QtSvg"}
keep_files = {"__init__.py", "_config.py", "_git_pyside_version.py", "Qt", "support"}
for p in qt.iterdir():
    if p.name not in keep_files and p.name.split(".")[0] not in keep_modules and not p.name.startswith("libpyside6.abi3"):
        drop(p)
keep_plugins = {"platforms": {"libqxcb.so", "libqwayland.so", "libqoffscreen.so"}, "platformthemes": None, "imageformats": None,
                "iconengines": None, "platforminputcontexts": None, "xcbglintegrations": None, "wayland-shell-integration": None,
                "wayland-decoration-client": None, "wayland-graphics-integration-client": None}
for d in (qt / "Qt").iterdir():
    if d.name not in ("lib", "plugins"):
        drop(d)
for d in (qt / "Qt/plugins").iterdir():
    if d.name not in keep_plugins:
        drop(d)
        continue
    for f in d.iterdir():
        if (keep_plugins[d.name] and f.name not in keep_plugins[d.name]) or f.name == "libqpdf.so":
            drop(f)

# keep only the Qt libraries something still links to
used, queue = set(), [*qt.glob("*.so*"), *(qt / "Qt/plugins").rglob("*.so"), *site.glob("shiboken6/*.so*")]
libs = {p.name: p for p in (qt / "Qt/lib").iterdir()}
while queue:
    out = subprocess.run(["readelf", "-d", queue.pop()], capture_output=True, text=True, check=True).stdout
    for name in re.findall(r"NEEDED.*\[(.+?)\]", out):
        if name in libs and name not in used:
            used.add(name)
            queue.append(libs[name])
real = {os.path.realpath(libs[n]) for n in used}
for n, p in libs.items():
    if n not in used and str(p.resolve()) not in real:
        drop(p)
print("kept Qt libraries:", " ".join(sorted(used)))
