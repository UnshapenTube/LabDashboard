# LabDashboard (free version)

LabDashboard is a small, always-on stats dashboard for Windows, by ShaferWare.
It shows your PC's numbers in a small window you can move anywhere, or on a
VoCore 5" USB touch screen.

This repository holds the source code of the **free version**.

## What the free version does

- **PC stats**: CPU, GPU, fans, memory and more, read with LibreHardwareMonitor.
- **Floating window or VoCore screen**, with touch (swipe, double-tap to zoom).
- **Layout editor** for the PC stats screen.
- **Light and dark themes** that follow Windows.
- **Tray menu and Settings window**, and a welcome wizard on the first start.
- **Ads**: the free version shows a ShaferWare ad between stats screens.

The Pro screens (DNS, Server, Network, Website and Safe Chain) are listed in
Settings with a lock and "Available in LabDashboard Pro."

## LabDashboard Pro

Pro adds the DNS (Technitium), Server (Netdata), Network (UniFi), Website and
Safe Chain screens, and removes the ads. Pro is not in this repository. The
official download, with Pro, is built by ShaferWare only:

**https://shaferware.com/labdashboard/**

## How to build

You need Windows 10 or 11 (64-bit) and the .NET SDK (this was built with
.NET SDK 10). The program itself runs on .NET Framework 4.7.2, which Windows
already has.

1. Get the source (download it, or `git clone`).
2. Double-click `build.bat`, or run:

   ```
   dotnet build LabDashboard.csproj -c Release
   ```

3. The program is in `deploy\release\LabDashboard.exe`. Start it; it makes its
   own `settings.ini` on the first start.

A build from this source is always the free version.

## License

This source code is licensed under PolyForm Strict 1.0.0 (personal, noncommercial use). The official free
download from https://shaferware.com/labdashboard/ comes with its own license that also allows business use.

The source code is under the **PolyForm Strict License 1.0.0**: see `LICENSE`.
In short, you may read it and use it for personal and other noncommercial
purposes; you may not hand out copies or changed versions, and you may not sell
or reuse it. `LICENSE` is the full and only wording that counts.

The ShaferWare and LabDashboard names and logos are not covered by that
license: see `NOTICE`.

The libraries in `lib\` are under their own licenses: see `THIRD-PARTY.txt`.

## Contact

https://shaferware.com/contact/
