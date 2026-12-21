# LienePrint

> A standalone, fully-offline **print + cut** app for the **Liene DHP700** photo/sticker printer — **Windows and Linux**. No network code, no sign-in.

`LienePrint` is a separate, standalone Windows app that replaces the vendor UI entirely. It
talks to the printer (Liene **DHP700**) directly over USB using the vendor's own
driver DLLs, and contains **no network code at all**. It also unlocks the **6x4 photo
paper** mode that the vendor PC app hides (it is only in the Android app).

**Install:** download `LienePrint-Setup.exe` from the Release and run it. It installs for
the current Windows user (no admin rights), adds Start menu / desktop shortcuts, and an
entry in *Settings > Apps* to uninstall. The **Liene Photo** app must also be installed,
because LienePrint loads its printer DLLs (`ht_device_usb_core.dll`, `ht_plt_core.dll`)
from `C:\Program Files\Liene Photo`. Close Liene Photo while using LienePrint: only one
program can hold the USB connection.

### Screenshots

| | |
|---|---|
| ![Sticker sheet with shape cut](docs/screenshots/1-sticker-sheet.png) | ![Fill with copies](docs/screenshots/2-fill-copies.png) |
| Pictures and text labels nested on a 4x7 sticker sheet; the red line is the cut path. | *Fill with copies* repeats the stickers until the sheet is full. |
| ![Text label editor](docs/screenshots/3-text-label-editor.png) | ![6x4 photo paper](docs/screenshots/4-photo-6x4.png) |
| The text label editor with live preview. | 6x4 photo paper (print only); a landscape photo is turned to fit. |
| ![Installer](docs/screenshots/5-installer.png) | |
| Per-user installer, no admin rights. | |

### Features

- **Paper:** 4x7 sticker sheet (print + cut) or 6x4 photo paper (print only — the cutter
  rejects 6x4 sheets with a paper-length error, so cutting is disabled for it).
- **Canvas:** add many pictures at once (or drag-drop), move, resize (corner handle,
  mouse wheel or exact mm), rotate, duplicate, fit/fill sheet.
- **Text labels:** type text and pick font, colour, size and style — *Label* (rounded
  coloured tag), *Outlined* (sticker outline) or *Plain*. Double-click to edit; editing
  updates every copy.
- **Cutting:** around each shape (transparent PNGs and text) or a box per picture, with
  an adjustable **border offset**; red preview of the exact cut path.
- **Nesting:** *Auto-nest* packs everything by real outline (optional rotation, gap and
  edge margin); *Fill with copies* repeats a sticker until the sheet is full.
- **Projects:** *Save* / *Open* a sheet as a `.lieneprint` file (Ctrl+S / Ctrl+O, *New* =
  Ctrl+N). The file holds the paper, cut settings, every picture's position and size, and
  the pictures themselves (PNG, or JPEG for photos), so it still opens if the originals are
  moved. Text labels stay editable. Double-click a `.lieneprint` file to open it; you are
  asked before unsaved changes are lost. Projects go to *Documents\LienePrint projects*
  by default.
- **Connection indicator:** connects automatically and shows ready / printing / needs
  attention / not found, with a one-click *Clear printer error*.

### Protocol notes

Everything goes over USB channel 2:

| Kind | Format |
|------|--------|
| Command | `cmd json\n` + `{"method","params","id"}` → JSON reply |
| Data | `cmd data EXTLEN=<n>\n` + 4-byte LE job id + n bytes (n ≤ 10215), acked with `... OK` |
| Print + cut | `combo-job` [`print-job`, `cut-job`], job-type 600; payload = PLT cut file then JPEG |
| Print only | `print-job`, job-type 0 |

Media codes (decoded from the Android app): size 5012 = 4x6, 5013 = 4x7 sticker;
type 2010 = 4x6 photo paper, 2030 = 4x7 sticker film. Pages are 300 dpi
(4x6 = 1200×1800, 4x7 = 1200×2100). Cut files come from `plt_generate_from_file` in
`ht_plt_core.dll`; LienePrint passes dilation 0 and applies its own border offset, because
the DLL's default 1.5 mm dilation merges stickers that sit close together.

## LienePrint for Linux (AppImage)

The same app for Linux, in [`linux/`](linux/), with the features of the Windows v2.1.0. `.lieneprint`
projects use the same format on both. It needs **no vendor files, Windows or Wine**: it talks to the
printer directly through libusb and has its own cut-path generator. No network code.

**Install:** make `LienePrint-<version>-x86_64.AppImage` executable and run it. Needs a 64-bit PC with glibc 2.34 or
newer (Ubuntu 22.04+, Debian 12+, Fedora 35+).

**First connection:** Linux doesn't let normal users open the printer. When LienePrint shows *USB access not set up*,
click **Set up USB access...** (or run it with `--setup-usb`). This adds `/etc/udev/rules.d/70-liene-dhp700.rules`; delete
that file to undo it.

| Command | What it does |
|---------|--------------|
| `--status` | Printer info and state (uses no paper) |
| `--resume` | Clear a stopped printer |
| `--dryrun OUTDIR sticker\|photo none\|shape\|box 0\|1 IMAGES...` | Writes the page, cut file and a preview without printing |

**Build:** `linux/build-appimage.sh` (result in `linux/dist/`). **Tests:** `python -m unittest discover -s tests` from
`linux/`, with `requirements.txt` installed; they use a simulated printer.

### USB and cut file notes

- USB id `302c:3101`, interface 2, bulk OUT `0x06`, bulk IN `0x86`. "Channel 2" in the notes above is this interface.
- The cut file is text: `IN VER0.1.0 KP42 U<a>,<b> D<a>,<b> ... U6476,0  @ `. `U` moves with the blade up, `D` cuts, 40 units
  per mm. `a` runs from the bottom edge of the page, `b` from the left edge, `KP` is the blade force.
- The page is scaled 1.01333x about its centre, and every outline starts and ends with a ~1.5 mm curved tail outside the
  sticker. Outlines agree with the vendor generator's to within about 0.3 mm on test shapes.


### Building (Windows)

Everything compiles with the C# compiler that ships inside Windows (.NET Framework 4) — no SDK or
Visual Studio needed. From the `LienePrint` folder:

```
build.cmd
```

| Output | What it is |
|--------|------------|
| `LienePrint.exe` | the app |
| `dist\LienePrint-Setup.exe` | the per-user installer (`Setup.cs`); `/silent` for unattended, `Uninstall.exe /uninstall` to remove |

The installer needs **no admin rights** and installs to `%LOCALAPPDATA%\Programs\LienePrint`.

> **Windows runtime dependency:** the vendor **Liene Photo** app must be installed, because the Windows build loads
> its USB printer DLLs (`ht_device_usb_core.dll`, `ht_plt_core.dll`) from `C:\Program Files\Liene Photo`.
> LienePrint itself contains no vendor code. Close Liene Photo while using LienePrint — only one program can hold the USB connection.

### Building (Linux)

The Linux app lives in [`linux/`](linux/) (Python + libusb; needs **no vendor files**). Build the AppImage with:

```
linux/build-appimage.sh      # result in linux/dist/
```

Tests use a simulated printer: `python -m unittest discover -s tests` from `linux/`, with `requirements.txt` installed.

## License

LienePrint is licensed under the **GNU General Public License v3.0** — see the [LICENSE](LICENSE) file for full terms.

Copyright (C) 2026 Tibiaworx. You may use, modify, and distribute this software (including commercially), but any distributed derivative work must also be released as open source under the GPL.
