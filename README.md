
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

## License

LienePrint is licensed under the **GNU General Public License v3.0** — see the [LICENSE](LICENSE) file for full terms.

Copyright (C) 2026 Tibiaworx. You may use, modify, and distribute this software (including commercially), but any distributed derivative work must also be released as open source under the GPL.
