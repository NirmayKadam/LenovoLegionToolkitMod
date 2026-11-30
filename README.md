<div align="center">
  <img height="112" src="assets/logo.png" alt="Logo">

  # Indra – Legion Toolkit Mod

  **A fork of [Lenovo Legion Toolkit](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit) v2.36.0.0, with the v2.38.0.0 changes merged in, developed and maintained by Nirmay Kadam**

  ![Base](https://img.shields.io/badge/synced%20with-LLT%20v2.38.0.0-blue)
  ![.NET](https://img.shields.io/badge/.NET-9.0-512BD4?logo=dotnet&logoColor=white)
  ![Platform](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D6?logo=windows&logoColor=white)
  ![Status](https://img.shields.io/badge/status-pre--release-orange)
  ![License](https://img.shields.io/badge/license-GPL--3.0-informational)
</div>

> [!IMPORTANT]
> This is an **unofficial, personal modification**. It is not affiliated with, endorsed by, or supported by Lenovo or the LenovoLegionToolkit-Team. "Lenovo" and "Legion" are trademarks of Lenovo. The software comes with **no warranty** (see [LICENSE](LICENSE)). For the original app, use the [official releases](https://github.com/LenovoLegionToolkit-Team/LenovoLegionToolkit/releases).

> [!WARNING]
> **Pre-release.** Indra has so far only been tested on one laptop: a **LOQ 15IRH8** (Intel CPU, RTX 3050). It should run on the models listed below, but on other models some features may be missing or behave differently. Reports from other models are very welcome (see [Reporting a problem](#reporting-a-problem)).

![Dashboard](assets/screenshots/01-dashboard.png)

## What is it?

Indra is a lightweight Windows app for Lenovo gaming laptops that replaces Lenovo Vantage, Legion Zone and Legion Space. It keeps everything Lenovo Legion Toolkit does (power modes, battery modes, keyboard lighting, display settings, automations, a command line) and adds:

- **Custom mode and fan curves:** your own power limits and a fan curve for each power mode, with a 30-second undo.
- **Power mode profiles:** what each mode changes (fan curve, Windows power plan or mode) on one page.
- **Game Center:** every installed game (Steam, Epic, GOG, Xbox / Microsoft Store and the games Windows knows) with its profile, sessions and problems in one place. Game profiles set a per-game power mode, close or slow other apps, pause services and can give the game's network traffic priority. Game mode covers any game Windows knows, and game-safe mode steps aside while an anti-cheat game runs. Indra's optional extras can pause by themselves while you play.
- **Game session report:** a short summary after each game (FPS, temperatures, GPU clock and power, driver errors), with history and CSV export.
- **On-screen display** with FPS, frame times and sensors, and a quick toggle.
- **Performance tools:** a history of temperatures and fans (with a hint when the fans start working harder than they used to), what may be slowing the laptop down, and a mode compare test that shows what each power mode really holds.
- **Battery center:** battery health over time, how long the battery lasts in each power mode, and a one-time charge to 100%.
- **Easier to reach:** pages for Games, Performance, Display and Health, a search box (Ctrl+K), a tray quick panel, and ready-made automations.
- **A calmer, safer app:** safe start after a crash, a freeze watchdog, a health check of your Windows settings, and a read-only safety report of what Indra changed.
- **Three looks:** Fluent glass, Neon and Retro CRT, with an animation setting, a live status strip and a quick light/dark toggle in the title bar.
- **From Lenovo Legion Toolkit 2.38:** more supported laptops, readings for every system fan, a choice of CPU temperature source, dynamic refresh rate, the power button light, charge thresholds (on laptops with Lenovo's power management driver), more Fn keys (Fn+I, Fn+K and the media keys), an Auto setting for the white keyboard backlight, and a report of what is still running when Lenovo's software can't be fully disabled. The extra Fn keys use a keyboard hook only while one of them has an action, and game-safe mode removes it while an anti-cheat game runs.

![Power mode profiles](assets/screenshots/02-power-mode-profiles.png)

## Supported laptops

Indra starts on Lenovo laptops and recognises these families: **Legion 5, Legion Slim 5, Legion Pro 5, Legion 7, Legion Pro 7, Legion 9, Legion Go, LOQ, IdeaPad Gaming** and **IdeaPad**. Each feature checks what your laptop supports and hides what it doesn't. On a laptop it can't recognise, Indra asks before going on.

**Not tested yet:** AMD laptops (the CPU overclocking part has not been run on AMD hardware), per-key RGB (Spectrum) keyboards, the Legion Go, and laptops without an NVIDIA GPU.

## Installing

1. Download `Indra-LegionToolkitMod-Setup-v….exe` from [Releases](https://github.com/NirmayKadam/LenovoLegionToolkitMod/releases), and compare its SHA-256 with the one on the release page.
2. **Smart App Control must be off** (Windows Security → App & browser control). It doesn't trust self-made certificates, and blocks Indra.
3. Windows SmartScreen may warn about an unknown app: choose **More info → Run anyway**.
4. Run the installer. It needs administrator rights. Keep the default Program Files location.

**About the certificate:** Indra asks Windows for `uiAccess` (so its overlay and hotkeys work over other windows). Windows only starts such an app when it is signed by a certificate it trusts and installed in Program Files. Indra is signed with its own certificate, so **the installer adds that certificate to your computer's trusted root certificates**. Uninstalling Indra removes it again.

**If you used Lenovo Legion Toolkit before:** close it first. Indra keeps its settings in its install folder.

## Updates

Settings → Updates checks this fork's releases and opens the release page; it never downloads or installs anything by itself. **Pre-releases are only offered on the Beta channel**; the default Stable channel gets normal releases only.

## Reporting a problem

Open an [issue](https://github.com/NirmayKadam/LenovoLegionToolkitMod/issues) with your laptop model and what happened. These help a lot:

- **The log:** Settings → App behaviour → Detailed log, reproduce the problem, then the log folder (it can contain program and Wi-Fi network names, so read it before sharing).
- **The safety report:** Settings → App behaviour → Safety report → Copy.

## Documentation

- [User guide](docs/USER-GUIDE.md): every page, the command line, startup options, where data lives, troubleshooting.
- [Safety](docs/SAFETY.md): what Indra writes, and how to undo it.
- [Building](docs/BUILDING.md): building and testing it yourself.

## Credits

- **Nirmay Kadam**: developer and maintainer of Indra (this fork), 2026
- **Bartosz Cichecki**: original author of Lenovo Legion Toolkit
- **LenovoLegionToolkit-Team** (Kaguya, Dr. Skinner and contributors): maintainers of v2.36.0.0, on which this fork is based, and of v2.38.0.0, whose changes are merged in
- Third-party components and their licenses: [NOTICE](NOTICE)

In the app, About shows the original project's copyright and licence under **Original project and licence**.

## License

Lenovo Legion Toolkit is licensed under the **GNU General Public License v3.0**, and so is this modified version. See [LICENSE](LICENSE). The modification notice required by GPL-3.0 section 5 is in [docs/CHANGES.md](docs/CHANGES.md). Third-party components keep their own licenses ([NOTICE](NOTICE)).
