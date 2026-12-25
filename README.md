# OpenLCR Studio

An independent Windows app to **build** and **flash**
[OpenLCR-P1](https://github.com/lefterisgar/openlcr-p1) firmware. It is an
add-on: it adds no files to the upstream project (builds write to its
`artifacts` folder) and is not the upstream author's flasher GUI.

## Requirements

- Windows 11
- .NET 10 Desktop Runtime (SDK to build the app yourself)
- Python 3.11+
- LLVM for building firmware (16 is upstream's reference; 23 also builds v1.2.0)
- WCH CH341SER driver for flashing

## Use

1. Run `publish\OpenLCR-Studio.exe` (or `build.cmd` first).
2. On **Settings**, press **Download latest from GitHub**, or choose your own
   checkout of openlcr-p1.
3. **Build**, then **Flash**. Read upstream's `docs\recovery.md` first.

Downloads go to `%LOCALAPPDATA%\OpenLCR\source`, one new folder each time.

## Staying compatible

The app talks to upstream only through `tools\openlcr.py`. After an upstream
update, run:

```powershell
py check_compat.py C:\path\to\openlcr-p1
```
