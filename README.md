# OpenLCR Studio

**Build and flash [OpenLCR-P1](https://github.com/lefterisgar/openlcr-p1) firmware for the FNIRSI LCR-P1, and measure with it, from a Windows 11 app.**

[![Build](https://github.com/LokiAnomaly/openlcr-studio/actions/workflows/build.yml/badge.svg)](https://github.com/LokiAnomaly/openlcr-studio/actions/workflows/build.yml)
[![License: GPL v3](https://img.shields.io/badge/License-GPLv3-blue.svg)](LICENSE)

OpenLCR Studio is an independent add-on. It is not part of the upstream project
and is not the upstream author's flasher.

> [!NOTE]
> **The firmware lives in the official repository:**
> [lefterisgar/openlcr-p1](https://github.com/lefterisgar/openlcr-p1). Get
> official firmware from its
> [releases](https://github.com/lefterisgar/openlcr-p1/releases). The releases
> of this repository contain only the Windows app. Images you build yourself
> may differ from the official ones.

![Build page after a successful firmware build](screenshots/build.png)

## Features

- **Build** the firmware with LLVM, optionally with a fixed build date.
- **Flash** the tester over USB, with progress and a confirmation step.
- **Measure** components and Zener diodes from the PC, and export the results as CSV.
- **Live tools** for continuity, resistance, potentiometers, DHT and 1-Wire temperature sensors, and IR remotes.
- **Tester settings**, battery estimate and calibration values.
- **Check** an image without sending anything to the tester.
- **Download** the upstream source from GitHub inside the app.
- Built with [Avalonia](https://avaloniaui.net): Fluent2 theme with Mica, following your Windows light or dark mode.

## Requirements

| What | Needed for |
| --- | --- |
| Windows 11 | Running the app |
| [.NET 11 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/11.0) | Running the app (not needed for the standalone version) |
| [Python 3.11+](https://www.python.org/downloads/windows/) | Building, checking and flashing |
| [LLVM](https://github.com/llvm/llvm-project/releases) | Building firmware |
| WCH CH341SER driver | Flashing and measuring |
| OpenLCR firmware with PC Mode on the tester | Measuring |

Upstream's reference compiler is LLVM 16. LLVM 23 also builds v1.2.0, but
produces a different binary from the published one.

## Get the app

Download a build from [Releases](https://github.com/LokiAnomaly/openlcr-studio/releases)
if one is listed, or from the latest run under
[Actions](https://github.com/LokiAnomaly/openlcr-studio/actions/workflows/build.yml)
(sign in to GitHub to download). `OpenLCR-Studio-standalone` includes the .NET runtime.

To build it yourself, install the .NET 11 SDK and run:

```bat
build.cmd
publish\OpenLCR-Studio.exe
```

Use `build.cmd standalone` to bundle the .NET runtime.

## Usage

### 1. Choose the firmware source

On **Settings**, press **Download latest from GitHub**, or browse to your own
checkout of openlcr-p1. Downloads go to `%LOCALAPPDATA%\OpenLCR\source`, one new
folder each time. The downloaded Python tools run on your PC.

Leave the LLVM fields empty to find the compiler automatically.

![Settings page after downloading v1.2.0](screenshots/settings.png)

### 2. Build

On **Build**, press **Build**. The result is `artifacts\openlcr.bin` in the
project folder.

### 3. Flash

> [!WARNING]
> Flashing erases calibration and settings. Read the
> [recovery guide](https://github.com/lefterisgar/openlcr-p1/blob/main/docs/recovery.md)
> first, and do not unplug the tester during a transfer.

Power the tester off and unplug USB. Hold **ZENER/MODE**, press **TEST**, then
connect USB. Select its COM port and press **Flash…**.

![Flash page with the tester's COM port selected](screenshots/flash%201.png)

Confirm that the right device is connected:

<img src="screenshots/flash%202.png" alt="Confirmation dialog before flashing" width="482">

Wait for the transfer to finish:

![Transfer in progress](screenshots/flash%203.png)

When the bootloader accepts the firmware, wait for the restart, keep all sockets
empty and follow the calibration prompt.

![Bootloader accepted the firmware](screenshots/flash%204.png)

### 4. Measure from the PC

On the tester choose **Tools → PC Mode**, then connect USB. On **Device**, select
its COM port and press **Connect**.

- **Test component** identifies the part and shows its values and socket pins.
- **Test Zener** measures a Zener voltage.
- **Export CSV** saves this session's results. Closing the app discards them.
- **Disconnect** closes the port and leaves the tester in PC Mode.
  **End PC Mode** returns it to normal use.

Discharge capacitors before inserting them.

The **Live tools** tab keeps measuring until you press **Stop**:

| Tool | Shows |
| --- | --- |
| Continuity | Resistance and pins, with an optional beep on the PC (the tester is silent in PC Mode) |
| Live resistance | The current value |
| Potentiometer | Wiper position, total and leg resistance, track condition |
| DHT11 / DHT22 | Temperature, humidity and the detected pinout |
| IR remote | Protocol, address and command of the last five buttons |
| 1-Wire temperature (DS18B20 and similar) | Temperature, model, serial number and pinout. Needs firmware newer than v1.2.0 |

**Hold** freezes a reading. Leaving the tool, disconnecting or closing the app
stops it on the tester. Only test unpowered parts and circuits.

The **Tester** tab shows the tester's own settings: buzzer, idle power-off time
and continuity threshold. Nothing is written until you press **Apply**. The
tester saves settings and calibration together in one flash page, so keep it
connected and powered while it saves. An uncalibrated tester cannot save: new
settings then last only until it is switched off.

The same tab shows the battery estimate, the Transistor / IR switch position and
the calibration values. These are read only. Calibrate from the tester's own
menu, with all sockets empty.

This page does not need Python, LLVM or the firmware source. It implements
[PC-link](https://github.com/lefterisgar/openlcr-p1/blob/main/docs/protocols/usb-companion.md)
from the upstream project: v2, used by firmware newer than v1.2.0, and v1, used
by the v1.2.0 release. The version is chosen when you connect. It is not
[OpenLCR Companion](https://github.com/lefterisgar/openlcr-companion), the
upstream reference app.

## Staying compatible with upstream

Building and flashing use upstream only through `tools\openlcr.py`. The Device
page relies on PC-link v2 (layout documented upstream as frozen) and v1. To check
the tooling of a newer version:

```bat
py check_compat.py C:\path\to\openlcr-p1
```

The GitHub workflow runs the same check weekly. Pushing a tag such as `v1.0.0`
creates a release.

## License

Copyright © 2026 LokiAnomaly

OpenLCR Studio is free software: you can redistribute it and/or modify it under
the terms of the GNU General Public License, version 3 or (at your option) any
later version. It is distributed without any warranty. See [LICENSE](LICENSE).

[OpenLCR-P1](https://github.com/lefterisgar/openlcr-p1) is a separate project by
Lefteris Garyfalakis under the MIT license. This project is not affiliated with
FNIRSI.
