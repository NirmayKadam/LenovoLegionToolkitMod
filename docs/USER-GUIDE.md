# User guide

What Indra does and how to use it, page by page. Which options appear depends on your laptop: Indra asks the hardware what it supports and hides what it doesn't have.

## What it is

Indra is a modified version of Lenovo Legion Toolkit (LLT). It replaces Lenovo's own apps (Vantage, Legion Zone, Legion Space) on Legion, LOQ and related Lenovo gaming laptops. It's one small app for:

- power modes, including Custom (God Mode) power limits and fan curves;
- battery charging modes;
- the graphics mode (hybrid / discrete GPU);
- display refresh rate, resolution, HDR and overdrive;
- keyboard lighting (white, 4-zone RGB, Spectrum per-key RGB, Windows Dynamic Lighting);
- automations ("when I plug in the charger, switch to Performance");
- keyboard macros;
- driver and BIOS downloads from Lenovo;
- an on-screen display and a command-line tool.

On top of Indra, Indra adds stability and security fixes, new features (Custom mode fan curves, power mode profiles, the Game Center with game profiles and network priority, game-safe mode, the game session report, a health check, sensor history, a battery center, a mode compare test and a tray quick panel) and three UI styles with a live status strip. Sections marked "(this mod)" describe what Indra adds. What it changes on your laptop, and how to undo it, is in [SAFETY.md](SAFETY.md).

## Requirements

- A Lenovo gaming laptop Indra knows: Legion, Legion Slim/Pro, LOQ, Legion Go and some related models. On other PCs it shows an "unsupported" message.
- Windows 10 version 2004 or Windows 11, 64-bit.
- The .NET 9 Desktop Runtime. The installer downloads and installs it if it's missing.
- Administrator rights: Indra talks to firmware and drivers.

## Installing this mod

Download the installer from the project's [Releases](https://github.com/NirmayKadam/LenovoLegionToolkitMod/releases) page and run it (or build your own as described in [BUILDING.md](BUILDING.md)). Keep the default **Program Files** location, because Windows only starts the app from a protected folder. The installer adds Indra's signing certificate to the computer's trusted root certificates (needed for the same reason); uninstalling removes it.

**Before you start:**
- **Smart App Control** must be off. It doesn't trust self-made certificates.
- **Lenovo's apps:** Vantage, Legion Zone and Legion Space fight Indra for control of the same hardware. Indra can turn their services off for you (Settings → Software control).
- **Updates:** Settings → Updates checks this mod's own releases and only opens the release page. Pre-releases are offered on the Beta channel only.

## The window

The left rail has the pages: **Dashboard, Health, Games, Performance, Display, Keyboard, Battery, Actions, Macro, Downloads**, and at the bottom **Settings** and **About**. Pages your laptop can't use (for example Keyboard or Battery) are hidden. The title bar shows the version, a **search box** (Ctrl+K; type "fan", "refresh" or "charge" and press Enter to go to that page or setting), a **theme button** (sun, moon or half circle) that switches between light, dark and the Windows theme, and, if logging is on, a "Log" badge you can click to open the log. Closing or minimizing can send Indra to the tray (Settings → App behavior), where it keeps running automations and listening for Fn keys.

**Tray quick panel (this mod).** A click on the tray icon opens a small panel next to the clock: power mode, GPU mode, refresh rate, charge limit, the on-screen display, CPU and GPU temperature, and **Open Indra**. A click elsewhere, Escape or another click on the icon closes it; a double click opens the main window. It reads temperatures only while it is open and never wakes the discrete GPU to do so. To have a click open the main window instead, turn it off in Settings → App behavior.

**Hover help (this mod).** Every setting, dashboard card, automation action and trigger has a small ⓘ next to its name. Hover over it (or tab to it with the keyboard) to see what the setting does, when to use it and, where there is one, the risk. Turn this off or change the delay in Settings → App behavior → Help on hover.

### Dashboard

The status strip comes first (this mod; turn it off in Customize):

- one tile each for **power mode, CPU, GPU, fans and battery**;
- a **power-mode selector** with one button per mode your laptop has.

Below it are the **sensors** (temperatures, clocks, fan speeds including every system fan the laptop reports, usage; right-click for the refresh rate; which CPU temperature is shown is chosen in Settings → App behavior → sensor options) and the **cards**. **Customize** at the bottom lets you reorder, hide and regroup the cards, or show/hide the sensors and status strip. The same cards also appear, at full width, on the Games, Performance and Display pages.

**Power mode details (this mod)** sits under the selector. It shows what the current power mode sets and what changed from the previous mode ("55 → 80 W"), whether you switched from the dashboard, Fn+Q or an automation:

- CPU long-term, short-term and peak power limits, and the CPU temperature limit;
- GPU power limit (cTGP), Dynamic Boost and GPU temperature limit;
- the fan curve in use: yours (see *Fan curves per power mode*), the Custom preset's, or "firmware built-in";
- live clocks, and a **now** value read back from the firmware for the active mode, so you can see whether the laptop really applied it.

Values come from the firmware's own per-mode table, or from the active preset in Custom mode. A value the laptop doesn't report shows "—". Two things are deliberately not shown rather than made up: Lenovo's firmware doesn't expose its built-in fan curves, and no Intel or Lenovo interface exposes a CPU frequency/voltage curve. The card can be collapsed.

| Card | What it does |
|---|---|
| Power mode | Quiet, Balance, Performance, plus Extreme and Custom where supported. The gear opens Balance (AI) or Custom (God Mode) settings. Same as Fn+Q. |
| Battery mode | Conservation (Lenovo's mode that holds the battery below full to slow wear), Normal, Rapid charge |
| Night charge | Slow overnight charging (some models) |
| Always-on USB | Off; on when sleeping; or always on (USB ports stay powered so you can charge devices) |
| Instant boot | Powers the laptop on when the charger is connected: AC adapter, USB Power Delivery, or both |
| Hybrid mode / GPU working mode | Which GPU drives the screen: Hybrid, Hybrid-iGPU, Hybrid-Auto, UMA, or dGPU (discrete only). Options depend on the model; some changes need a restart. |
| Discrete GPU | Shows whether the NVIDIA GPU is active and which apps keep it awake; can deactivate it |
| GPU overclock | Core/memory offsets for the NVIDIA GPU |
| Resolution, Refresh rate, DPI scale, HDR, Overdrive, Auto color management | Display settings for the built-in screen. Open the Refresh rate card for **Dynamic refresh rate**, on displays that support it |
| Turn off monitors | Turns the screens off without sleeping |
| Microphone | Mutes or unmutes all microphones |
| Flip to start | Opening the lid powers the laptop on |
| Touchpad lock, Fn lock, Win key lock | Keyboard/touchpad locks |
| White keyboard backlight, Panel logo, Ports backlight | Simple lighting on/off and levels |
| ITS mode | Lenovo's power profiles on ITS models (IdeaPad/Yoga-class) |

#### Custom mode (God Mode)

Available on supported models when the charger is connected. It is on the Performance page (**Custom Mode Settings**), and the gear next to the power mode opens the same settings in a window. You set:

- CPU and GPU power limits;
- temperature limits;
- fan curves.

Presets can be saved and switched (also by automations). If you're unsure, start from the defaults the dialog loads. Wrong limits can make the laptop hot or loud.

Every value is checked against the range the firmware reports each time the preset is applied, not only when you edit it. A value outside that range (for example from a settings backup made on another laptop) is replaced by the firmware's default and never sent. The **Minimum offset** and **Maximum offset** fields under Advanced can only narrow a range in this mod; they can no longer take a slider past the firmware's own minimum or maximum.

#### Lightness (this mod)

All animations in Indra run at 30 frames per second, and nothing animates while Indra is in the tray. Sensor and battery readings are shared between the dashboard, the status strip and the HWiNFO integration, so the laptop's sensors are read once per second at most, not once per screen.

#### GPU overclock safety (this mod)

- **Crash guard.** When you apply GPU values that haven't proven stable yet, Indra notes it. After 60 seconds without a crash the note is cleared. If the laptop freezes or restarts before that, Indra turns GPU overclock **off** at the next start, keeps your values so you can lower them, and shows a warning on the GPU overclock card. A crash that only happens later under load is not caught this way; the laptop still starts normally.
- **Limits.** Clock offsets are kept inside the range the NVIDIA driver reports for your GPU. The voltage lock can't go above the top of the GPU's own voltage range, and isn't set at all if that range can't be read.
- **Honest result.** The settings window says whether the driver accepted the values, instead of always "applied".

`docs/SAFETY.md` lists every change Indra can make to the laptop, whether it survives a restart, and how to undo it.

#### Fan curves per power mode (this mod)

It is on the Performance page (**Fan curves per power mode**); **Fan curves…** in the Power mode details card opens it in a window. Pick a mode (Quiet, Balance, Performance, and Extreme where present), draw a curve with the same editor as Custom mode, tick **Use my curve in …**, and **Save**. After every mode change, from Fn+Q, the dashboard or an automation, and once at start and after sleep, Indra writes that mode's curve and reads it back. **Save** reports as soon as that read-back matches (about half a second); Indra then checks once more about 3 seconds later in the background, writes the curve again if the firmware put its own back, and shows a warning in the window if that happens twice. If you change mode again in the meantime, the earlier curve is dropped: a curve is only ever written for the mode the laptop is in.

While Save, Test now or Apply now runs, the window's controls are locked and a status line under the editor says what is happening and how it ended.

**Apply now** writes the curve in the editor to the fans without saving it, so you can hear it first. It works only on the mode the laptop is in. If you close the window without saving, the fans go back to what is saved for that mode (your saved curve, or the firmware's).

Many Lenovo firmwares only honour custom curves in Custom mode and put their own curve back after a mode change. So:

1. **Test now** (it asks first) tests the curve of the mode the laptop is **in**; if the list shows another mode, it switches to the active one first. It writes the curve, checks about 3 seconds later whether the firmware kept it (about 4 seconds in all), and remembers the answer. Afterwards the fans go back to the curve they had before, without a power mode change, unless this was your saved curve for that mode and the firmware kept it. Only this test records the answer; if the firmware didn't respond or the mode changed during the test, nothing is recorded and you can test again.
2. If the firmware keeps it, your curves are used from then on.
3. If it doesn't, Indra stops trying and offers **Create Custom preset**: a Custom preset with that mode's own firmware power and temperature limits plus your curve. Choose it in Custom mode. Fn+Q keeps cycling the built-in modes with the firmware's curves. Creating it again for the same mode replaces that preset; it doesn't add another.

Curves below the laptop's minimum fan levels are refused, full speed stays off, and turning a curve off, or the whole feature off, brings the firmware's curve back at once.

### Health (this mod)

A read-only check of Windows settings that matter on a laptop: the low-battery action, Windows Update, virus protection, security warnings, memory integrity, disabled services, GPU driver errors, disk space and battery wear. Each item has a button that opens the Windows page where you can change it yourself; **Check now** runs the check again. It also runs two minutes after Indra starts and then once a day, and notifies you only about problems that are new.

### Games (this mod)

**Game Center.** Every game on this laptop in one list: Steam, Epic, GOG, Xbox / Microsoft Store, the games Windows knows, and games Indra has a profile or a session for. **Installed** (the default) shows the ones whose files are there; **All** also shows the others, marked **Not installed**. Programs that are never games (Windows services, overlays) are left out. For the selected game:

- **Play** starts it through its launcher;
- **its profile**, edited in place: on or off, a power mode while it runs, game-safe mode always, network priority, and **Keep Indra's extras running** (see *While a game runs*). **Edit profiles** opens the full editor (apps to slow down or close, services to pause). A profile can be saved for a game that isn't installed; it applies when it's installed again;
- **its sessions:** a trend over the last sessions, the latest ones, and two side by side;
- **Problems:** GPU driver errors recorded while it ran.

**Network priority** (in a game's profile) marks the game's traffic as high priority and can limit the upload speed of programs you list (for example cloud sync) while the game runs. It uses Windows' own network rules, which a restart always removes; the mark only helps if your router honours it, and downloads can't be prioritised on the laptop. Details are in [SAFETY.md](SAFETY.md).

Below the list are the game cards (game detection, game-safe mode, game profiles, background services, the game session report), **While a game runs**, and the **On-screen display** settings.

**While a game runs.** Indra's optional parts you tick here pause when a game starts and start again when the last game ends: the HWiNFO integration and the sensor history. Nothing asks you during a game; the first time, a notification that doesn't take the focus says what was paused. A game's profile can keep them running for that game.

### Performance

The power mode selector and **Power mode details**, the hybrid mode, discrete GPU and GPU overclock cards, then these sections:

- **History (this mod):** when **Keep a history of temperatures and fans** is on, a reading every 30 seconds, kept 30 days on this laptop only. Charts of CPU and GPU temperature and fan speed for the last hour, day or week; **what may be slowing it down now** (a CPU or GPU that is fully used or hot); and, after three weeks, whether the fans spin faster for the same temperature than in the first two weeks (dust is a common cause).
- **Mode compare test (this mod):** loads every CPU core for 2 minutes in each power mode and shows what each one holds: sustained watts and clock, highest temperature and fan speed. It takes about 3 minutes per mode, needs the charger, stops at 95 °C or on battery, and always sets your power mode again afterwards. Close games first.
- **Custom Mode Settings**, **Fan curves per power mode** and **Power mode profiles** (what each mode changes) — see above.
- **GPU overclock** and **Discrete GPU management.**
- **Power settings:** the mapping between the laptop's power mode and the Windows power plan or Windows power mode (see *Power mode, Windows power plan, Windows power mode*), whether Fn+Q includes Custom mode, restoring the ITS mode at start (ITS models), and resetting the "on battery since" timer.

### Display

The resolution, refresh rate (including **Dynamic refresh rate** where supported), DPI scale, HDR, auto color management, overdrive and **Turn off monitors** cards, then the display settings: the custom boot logo, and brightness sync across power plans.

### Battery

Live battery details:

- charge, charging state and discharge rate (with min/max);
- design vs. full-charge capacity, and health;
- cycle count and battery temperature;
- manufacture and first-use dates;
- time on battery.

It warns when a low-wattage charger is connected. Laptops whose battery isn't reported have no Battery page.

**Battery center (this mod)**, at the bottom of the page:

- **Health:** how much of its designed capacity the battery holds now and how many charge cycles it has done, compared with what it held earlier.
- **How long it lasts from now:** an estimate for each power mode, learned from how fast each mode drained the battery while you used the laptop on battery.
- **Travel charge:** when conservation mode is on, **Charge to 100% once** charges the battery full one time, then turns conservation mode on again by itself at 100%, also after a restart. **Cancel** stops it.

**Charge threshold** (dashboard card, only on laptops with Lenovo's power management driver, mostly ThinkPads): charging stops at **Stop** and starts again below **Start**, so the battery doesn't sit at 100%. The new range takes effect once the battery is unplugged and drops below Stop.

### Keyboard

Depends on your keyboard:

- **White backlight:** off, low, high and, where the firmware has it, **Auto**.
- **4-zone RGB:** presets with effect, speed, brightness and a color per zone.
- **Spectrum (per-key RGB):** profiles, brightness, and effects per key or zone, including screen-sync ambient effects.
- **Dynamic Lighting (LampArray):** on newer models (Gen 10 and later), the zones Windows exposes, with effects. Turned on with the `--enable-lamp-array` startup option.

**Power button light** (dashboard card, where the firmware has it): its brightness, or let it follow the keyboard backlight.

### Actions (automation)

Build **pipelines**: a **trigger** ("when…") and **steps** ("do…"). Examples:

- *When AC adapter connected* → Power mode Performance, Refresh rate 240 Hz.
- *When AC adapter disconnected* → Power mode Quiet, Refresh rate 60 Hz, Battery mode Conservation.
- *When a game starts* → God Mode preset "Gaming"; *when games stop* → back to Balance.
- *At sunset every day* → Keyboard backlight preset "Warm".

**Triggers:**
- the charger connected or disconnected (and low-wattage charger);
- battery percentage;
- power mode changed or God Mode preset changed;
- games or specific processes started or stopped;
- a time, or a time range (sunrise/sunset too);
- Wi-Fi connected or disconnected;
- display on/off, or an external display connected;
- lid opened/closed;
- session lock/unlock, user inactivity;
- startup, resume, or periodic;
- and/or combinations.

**Steps:** nearly every dashboard setting, plus delays, notifications, running a program, closing an app, playing a macro, playing a sound, and the OSD.

You can also make **quick actions**: pipelines without a trigger, run from the tray menu or `llt quickAction`. **Run** tests a pipeline immediately.

**Ready-made… (this mod)** adds a finished automation for you to check and change before pressing Save: **Travel** (Quiet and a low refresh rate on battery, Balance and the highest refresh rate when plugged in), **Quiet night** (Quiet from 22:00 to 07:00), **Gaming** (Performance and the highest refresh rate while a game runs) and **Battery saver** (below 30%: integrated GPU only, a low refresh rate and Quiet). If you already have an automation with the same trigger, it says so and adds nothing; add its steps to the one you have instead.

### Macro

Record a series of key presses and play it back with the number pad. Macros can also be used as an automation step. Indra must be running for macros to work.

### Downloads

Lists Lenovo driver, BIOS and software updates for your exact machine type and Windows version, from Lenovo's catalogs (primary and secondary source). Filter, sort, show only updates, and download to a folder you choose. Installing is up to you. Read the disclaimer, especially for BIOS updates.

### Settings

| Tab | Highlights |
|---|---|
| **App behavior** | Help on hover, game detection, game-safe mode, game profiles, background services, the game session report, start at login (starts in the tray), minimize to tray, **a tray click opens the quick panel**, minimize on close, always on top, compact mode, window size lock and position, notifications, OSD, hardware sensors and sensor options, location for sunrise and sunset, startup arguments, detailed log, safety report, the tour, settings backup and restore, reset |
| **Appearance** | Language, **Style** (Fluent glass / Neon / Retro CRT), **Animations**, theme, accent color, background image, backdrop, hardware acceleration |
| **Software control** | Turn Lenovo Vantage, Legion Zone, Legion Space and Lenovo's hotkey software off or back on. If something keeps running, a message names the services or programs that are still running, or that need a restart |
| **Special keys** | Smart keys, Smart Fn Lock, key discovery, refresh rates to skip when cycling. Fn+I, Fn+K and the media keys can be given an action too (see *Anti-cheat and game-safe mode* for how they are listened to) |
| **Integrations** | The **CLI** pipe (off by default) and adding `llt` to PATH, HWiNFO sensor sharing (fan speeds and battery temperature, updated every 2 s while HWiNFO runs; while it doesn't, Indra only checks every 10 s whether it has started) |
| **Updates** | Update checks, channel, frequency and method |

**Settings backup** saves your settings to a file. When restoring a backup, this mod shows any programs, macros or startup options inside it and asks before applying them.

### Power mode, Windows power plan, Windows power mode

Three different things with similar names:

| | What it is | What it changes |
|---|---|---|
| **Power mode** | The laptop's own mode, set in the firmware (Fn+Q, the dashboard) | Fan behavior and CPU/GPU power and temperature limits |
| **Windows power plan** | Windows' classic plan (Control Panel → Power Options) | Sleep and screen-off timers, minimum/maximum processor state |
| **Windows power mode** | The Windows 11 slider: Best power efficiency / Balanced / Best performance | How Windows schedules work on the CPU; only applies with the Balanced plan |

The Performance page → Power settings can switch the Windows plan or the Windows power mode whenever the laptop's power mode changes. The display settings that used to be in Settings → Display are on the Display page. On laptops with Modern Standby, keep the Balanced plan and map to Windows power modes instead.

## On-screen display and notifications

Changing a mode (from the app, Fn+Q or an automation) shows a short notification. The **OSD** is an always-on-top overlay with FPS, temperatures and usage. It is its own window drawn over the game; Indra never injects into a game or reads its memory. Turn it on and position it in its settings window, or toggle it from an automation.

**Quick toggle (this mod).** In the OSD settings window:

- **Hotkey:** click the box and press a combination with Ctrl, Alt or Win (for example Ctrl+Shift+O). Indra registers it with Windows' `RegisterHotKey`, the same way media apps do; there is no keyboard hook. If another app already uses the combination, you're told so.
- **Fn / special key:** **Create quick action** makes a "Toggle OSD" quick action, and **Open special keys** lets you put it on a key.

The OSD no longer needs hardware sensors. Without them it shows what Lenovo's firmware, the NVIDIA driver and Windows report.

## Anti-cheat and game-safe mode (this mod)

**Game-safe mode** (Settings → App behavior, on by default) checks every second whether an anti-cheat service is running: Riot Vanguard (`vgc`), Easy Anti-Cheat (`EasyAntiCheat`, `EasyAntiCheat_EOS`) or BattlEye (`BEService`). It only reads the service's status and never looks at the game. While one runs:

- detailed sensor reads through the PawnIO driver stop. The OSD keeps going with driver-free readings and shows a **GAME-SAFE** label; values that need the driver show "—";
- macros are stopped and their keyboard hook is removed;
- the Caps Lock / Num Lock keyboard hook is removed;
- the keyboard hook and media-key listener for Fn+I, Fn+K and the media keys are removed. They are only installed at all while one of those keys has an action.
- FPS keeps working through Windows' event tracing (ETW). Indra finds the game in the process list without opening it.

Everything comes back when the service stops. The user-inactivity trigger doesn't use hooks at all: it reads Windows' last-input time.

**What can't be promised:** only the anti-cheat vendors decide what they flag. Indra avoids what they're known to look for: injection, opening the game's process, reading its memory, simulated input, and driver use during play. Two limits remain. Pausing stops Indra's driver requests but doesn't unload the PawnIO driver, and Vanguard decides by itself at boot whether that driver may load. No ban-safety guarantee is made.

## The command line (`llt.exe`)

1. Turn on **Settings → Integrations → CLI**.
2. Run `llt.exe` from the install folder, while the app is running.

```bash
llt quickAction --list
llt quickAction "Gaming"
llt feature --list
llt feature get power-mode
llt feature set power-mode --list
llt feature set power-mode performance
llt spectrum brightness set 50
llt rgb set 2
```

Only your own Windows account can talk to your running Indra.

## Startup options

Add these to the shortcut or the command line:

| Option | Effect |
|---|---|
| `--minimized` | Start in the tray |
| `--trace` | Write a detailed log to `%LOCALAPPDATA%\LenovoLegionToolkit\log\` |
| `--skip-compat-check` | Start on a model Indra doesn't recognize (features may not work) |
| `--disable-update-checker` | Don't check for updates |
| `--allow-all-power-modes-on-battery` | Allow Performance/Custom without the charger |
| `--force-disable-rgbkb`, `--force-disable-spectrumkb`, `--force-disable-lenovolighting` | Skip a lighting subsystem (if it misbehaves) |
| `--disable-tray-tooltip`, `--disable-conflicting-software-warning` | Quieter UI |
| `--proxy-url`, `--proxy-username`, `--proxy-password` | Network proxy for update checks and downloads |
| `--enable-lamp-array` | Control the keyboard through Windows Dynamic Lighting (LampArray) instead of Lenovo's RGB / Spectrum interface |
| `--experimental-gpu-working-mode` | Read and set the GPU working mode through Lenovo's newer firmware interfaces instead of the GameZone one (may not work on every model) |
| `--experimental-its-mode` | On ThinkBooks: switch ITS mode through Lenovo's driver instead of the older method (may not work on every model) |
| `--debug` | Developer mode: console window, every feature shown as available |

## Where your data is

| What | Where |
|---|---|
| Settings (installed copy) | `C:\Program Files\LenovoLegionToolkit\UserData\<your user ID>\`; only administrators can change it |
| Settings (portable or Debug copy) | `%LOCALAPPDATA%\LenovoLegionToolkit\` |
| Logs | `%LOCALAPPDATA%\LenovoLegionToolkit\log\` |

On first start after installing this mod, settings from the old location are copied to the new one.

## Troubleshooting

| Problem | What to do |
|---|---|
| "Smart App Control blocked part of this app" | Smart App Control rejects self-signed builds. Turn it off, or sign the app with a trusted certificate ([BUILDING.md](BUILDING.md)). |
| The app won't start after installing to a custom folder | Reinstall to Program Files (uiAccess needs a protected folder) |
| "Unsupported" message | Your model isn't in Indra's list. `--skip-compat-check` lets you try at your own risk. |
| Indra closed by itself, or showed an error | Look in `%LOCALAPPDATA%\LenovoLegionToolkit\log` for `error_*.txt`. Indra writes one there for any unexpected error, even with logging off, and keeps the newest 20. They stay on your PC; nothing is sent anywhere. Attach the newest one when reporting a problem. |
| A card is missing | Your laptop doesn't support it, or Lenovo's software is interfering (turn it off in Software control) |
| Settings snap back or modes change by themselves | Vantage, Legion Zone or Legion Space is still running |
| Performance/Custom is refused | You're on battery; plug in the charger (or use `--allow-all-power-modes-on-battery`) |
| Animations seem minimal | Hardware acceleration is off by default. Turn it on in Appearance and restart. |
| Anything else | Turn on logging (App behavior, or `--trace`), reproduce the problem, then read or share the log |

## Uninstalling

Use Windows Settings → Apps. The uninstaller removes the app and the certificate it trusted. At the end it asks whether to delete all settings:

- **Yes:** deletes the settings of every Windows user on this PC (`Program Files\LenovoLegionToolkit\UserData\`), plus `%LOCALAPPDATA%\LenovoLegionToolkit` (logs and settings from older versions). The install folder goes too, unless you put plug-ins in it.
- **No:** keeps everything, so a later reinstall picks your settings up again.

If you turned Lenovo's services off, turn them back on (Settings → Software control) **before** uninstalling.
