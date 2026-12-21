#!/bin/bash
# Builds dist/LienePrint-<version>-x86_64.AppImage. Needs: bash, curl, tar, readelf (binutils), file, desktop-file-utils.
# Downloads (once, into build/cache) are pinned by checksum or version. Nothing is installed on this computer.
set -euo pipefail
cd "$(dirname "$(readlink -f "$0")")"
VERSION=$(sed -n 's/^__version__ = "\(.*\)"/\1/p' lieneprint/__init__.py)
CACHE=$PWD/build/cache APPDIR=$PWD/build/LienePrint.AppDir OUT=$PWD/dist/LienePrint-$VERSION-x86_64.AppImage
mkdir -p "$CACHE" dist

fetch() { # file sha256 url
    if ! echo "$2  $CACHE/$1" | sha256sum -c --status 2>/dev/null; then
        echo "Downloading $1"
        curl -fsSL -o "$CACHE/$1.part" "$3"
        echo "$2  $CACHE/$1.part" | sha256sum -c --status || { echo "Checksum mismatch: $1" >&2; exit 1; }
        mv "$CACHE/$1.part" "$CACHE/$1"
    fi
}
fetch python.tar.gz 482ab7e324d42b0701f9ae88a8a86e9591b84a9a89d69e91d760796474609aad \
    "https://github.com/astral-sh/python-build-standalone/releases/download/20261215/cpython-3.12.16%2B20261215-x86_64-unknown-linux-gnu-install_only_stripped.tar.gz"
fetch appimagetool.AppImage e8c1169c4af66c3184d7ee110713d4be04befe671fa358e2c1591ee840553b03 \
    "https://github.com/AppImage/appimagetool/releases/download/continuous/appimagetool-x86_64.AppImage"
fetch runtime 617aa77314d57c8b8e4fae9c3f0b35af7b30d5529cb69e98f64f92510ed98a46 \
    "https://github.com/AppImage/type2-runtime/releases/download/continuous/runtime-x86_64"

rm -rf "$APPDIR"
mkdir -p "$APPDIR/usr/fallback" "$APPDIR/usr/share/mime/packages" "$APPDIR/usr/share/applications" "$APPDIR/usr/share/icons/hicolor/256x256/apps"
tar -xzf "$CACHE/python.tar.gz" -C "$APPDIR/usr"
PY=$APPDIR/usr/python/bin/python3.12
PIP_CACHE_DIR="$CACHE/pip" "$PY" -I -m pip install -q --disable-pip-version-check --only-binary :all: --no-compile -r requirements.txt
"$PY" -I packaging/prune.py "$APPDIR/usr/python"
cp -r lieneprint "$APPDIR/usr/python/lib/python3.12/site-packages/"
find "$APPDIR" -name __pycache__ -type d -prune -exec rm -rf {} +
"$PY" -I -m compileall -q --invalidation-mode unchecked-hash -s "$APPDIR" "$APPDIR/usr/python/lib/python3.12" || true

for lib in libxcb-cursor.so.0 libxcb-image.so.0 libxcb-util.so.1 libxcb-render-util.so.0; do
    path=$(ldconfig -p | awk -v l="$lib" '$1 == l && /x86-64/ {print $NF; exit}')
    if [ -n "$path" ]; then cp -L "$path" "$APPDIR/usr/fallback/"; else echo "note: $lib not found here, not bundled" >&2; fi
done

install -m755 packaging/AppRun "$APPDIR/AppRun"
cp packaging/lieneprint.desktop "$APPDIR/"
cp packaging/lieneprint.desktop "$APPDIR/usr/share/applications/"
cp packaging/lieneprint-mime.xml "$APPDIR/usr/share/mime/packages/lieneprint.xml"
cp lieneprint/icon.png "$APPDIR/lieneprint.png"
cp lieneprint/icon.png "$APPDIR/usr/share/icons/hicolor/256x256/apps/lieneprint.png"
ln -sf lieneprint.png "$APPDIR/.DirIcon"

chmod +x "$CACHE/appimagetool.AppImage"
ARCH=x86_64 "$CACHE/appimagetool.AppImage" --appimage-extract-and-run --no-appstream --runtime-file "$CACHE/runtime" "$APPDIR" "$OUT"
echo "Built $OUT ($(du -h "$OUT" | cut -f1))"
