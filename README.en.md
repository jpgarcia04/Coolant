<p align="center">
  <img src="docs/img/logo.png" width="96" alt="Coolant logo: a coolant drop with a fan inside">
</p>

<h1 align="center">Coolant</h1>

<p align="center">
  <b>Fan, performance profile and battery control for Acer Nitro laptops.</b><br>
  A lightweight NitroSense alternative: opens in half a second and uses about 40 MB.
</p>

<p align="center">
  <a href="https://github.com/jpgarcia04/coolant/releases/latest"><img alt="Download" src="https://img.shields.io/github/v/release/jpgarcia04/coolant?label=download&color=4FD8EB"></a>
  <img alt="Windows 10/11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-0F1216">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4">
  <img alt="Tested on Acer Nitro V15 ANV15-51" src="https://img.shields.io/badge/tested%20on-ANV15--51-FFB547">
  <a href="LICENSE"><img alt="MIT license" src="https://img.shields.io/badge/license-MIT-4FD8EB"></a>
</p>

<p align="center"><a href="README.md">Español</a> · <b>English</b></p>

<p align="center">
  <img src="docs/img/inicio.png" width="860" alt="Coolant home screen: CPU and GPU temperature and load, fan RPM and RAM">
</p>

> **Note:** the app's interface is in Spanish for now. The labels are short (Inicio = Home, Ventiladores = Fans, Automático / Manual / Curva = Auto / Manual / Curve), and the screenshots below show where everything is.

---

## Why

NitroSense does its job, but it is slow to open, sometimes freezes and is heavy. Measured on a Nitro V15 ANV15-51:

| | NitroSense | Coolant |
| --- | --- | --- |
| Time to window | ~1.8 s | **~0.45 s** |
| Private RAM with the window open | ~612 MB (4 processes) | **~40 MB** (1 process) |
| In the background | 17 Acer services, ~220 MB | A tray icon |

Coolant talks to the laptop through **the same Acer WMI functions NitroSense uses**. It installs no drivers or services, doesn't touch the EC and doesn't touch the BIOS.

> Acer's services stay installed and running: Coolant doesn't remove them or need them. The ~220 MB in the table belong to Acer, not to Coolant.

## Features

- **Live temperatures and load.** CPU and GPU side by side: temperature, load % (calculated the same way as Task Manager), RPM of each fan and system RAM. If the NVIDIA GPU is powered off (Optimus), Coolant says so instead of waking it up.
- **Performance profiles.** Eco, Quiet, Balanced and Performance: only the ones your model's firmware reports.
- **Fans in Auto, Manual or Curve mode.**
  - Manual: fixed speed from 30 to 100 %.
  - Curve: each fan follows its own temperature (CPU and GPU separately). Three presets (Quiet, Balanced, Aggressive) and a **drag-and-drop editor** to make your own, with the live operating point.
  - **Protection always on:** in Manual or Curve mode, if the CPU reaches 90 °C or the GPU 85 °C, the fans go to 100 % until they cool down by 10 °C; if Coolant can no longer read the temperatures, the firmware takes over again. On exit, sign-out or sleep, the fans go back to auto.
- **Watchdog.** While the fans are in manual or curve mode, a separate process watches Coolant. If Coolant crashes or stops responding, it puts the fans back to auto within about 15 s.
- **80 % / 100 % charge limit.** One click, or the global shortcut **Ctrl+Alt+Shift+B**, to switch between protecting the battery at home and charging it fully before you leave.
- **NitroSense key.** Optional: the dedicated key on the keyboard opens Coolant instead of NitroSense. Turn it off and it opens NitroSense again.
- **Profile suggestions, never automatic changes.** A subtle line in the window: "5 minutes in Performance with almost no load, Balanced?", or a rule you set for a game. You decide whether to apply it. Coolant **never changes the profile on its own**.
- **Stuck-EC detector.** If the laptop's embedded controller starts reporting impossible data (CPU at 25 °C under load, fans stopped with a hot CPU), Coolant warns you and tells you what to do. See [Known issues](#known-issues).
- **Processes.** The apps using the most, with the same figures as Task Manager (CPU, memory and GPU), grouped per app ("Claude (13)") and without Windows processes or services. It only reads while they are on screen: in its tab (Procesos) or, in a tall window, on the "Apps" card in Inicio.
- **History (black box).** Keeps the last 48 h of temperatures, load and fan mode in a fixed ~270 KB file, with no extra firmware queries. The History tab (Historial) shows it as charts and exports it to CSV: handy to see what happened when something felt off.
- **Start with Windows** in the tray, without a UAC prompt on every boot.
- **The tray drop changes colour** (amber, orange, red) when the CPU or GPU heats up while the window is closed, with no extra firmware queries. On Windows 11, drag the icon onto the taskbar to keep it in sight.
- **Actually lightweight.** With the window closed it only reads what it needs, and it stays idle during sleep, with the screen off or while NitroSense is open.

<p align="center">
  <img src="docs/img/ventiladores.png" width="860" alt="Fans tab with the drag-and-drop curve editor">
</p>

## Supported models

| Model | Status |
| --- | --- |
| **Acer Nitro V15 ANV15-51** (i5-13420H, RTX 4050) | ✅ Fully tested: sensors, profiles, fans, battery and NitroSense key |
| Other Nitro / Predator | ❓ Untested |

Other Acer laptops with NitroSense use the same WMI interface (`AcerGamingFunction`), so it **may** work, but it hasn't been verified. Coolant only shows the profiles the firmware reports, and on an untested model **Manual mode and curves are locked** until you enable them yourself (it asks the first time): they use the ANV15-51 fan IDs, which may differ on other models. If you try it on another model, please open a [compatibility report](https://github.com/jpgarcia04/coolant/issues/new?template=compatibilidad.yml): that's the best way to grow this list. How to do it: [CONTRIBUTING.md](CONTRIBUTING.md#english).

## Installation

1. Download **`Coolant-Setup.exe`** from the [latest release](https://github.com/jpgarcia04/coolant/releases/latest).
2. Run it. Windows will ask for administrator permission: Coolant needs it to talk to the firmware, just like NitroSense.
3. It installs to `C:\Program Files\Coolant`, with a Start menu shortcut (and a desktop one if you tick it). The **Start Coolant with Windows** box is ticked by default: it starts in the tray, with no UAC prompt. After sign-in it waits 3 minutes before talking to the firmware (see [Known issues](#known-issues)); meanwhile the tray icon shows the countdown.
4. The drop icon appears next to the clock. In **Ajustes** (Settings: the icon on the right of the window, or *Ajustes…* in the tray menu) you can turn on the NitroSense key option and the rest of the options. *Acerca de* (About) shows the version and links to report a problem.

**The installer isn't signed yet**, so Windows SmartScreen may warn about an "unknown publisher". Every release lists the SHA-256 of `Coolant-Setup.exe` so you can check it's the original: `Get-FileHash .\Coolant-Setup.exe` must show the same value (more in [SECURITY.md](SECURITY.md#english)).

**Requirements:** 64-bit Windows 10 or 11 (tested on Windows 11) and an Acer laptop with NitroSense (see [Supported models](#supported-models)). No need to install .NET: the installer includes it.

**Updating or uninstalling:** run the new installer over the old one, or uninstall from *Settings > Apps*. Either way Coolant closes cleanly and leaves the fans in auto. Your settings stay in `%LOCALAPPDATA%\Coolant\` (`settings.json`, `curvas.json`, `perfiles-por-app.json`, the `historial.bin` history and the `coolant.log` log, with its previous copy `coolant.old.log`); delete that folder by hand if you don't want them.

**You don't need to uninstall NitroSense.** They can coexist: Acer's services don't override the profile, charge limit or fan settings Coolant applies. If you open the NitroSense window, Coolant puts the fans in auto and steps aside until you close it.

## Safety

Coolant controls the fans of a real laptop, so it was built with strict rules you should know about:

- **It only uses Acer's WMI functions**, the same ones NitroSense uses. It never writes directly to the embedded controller (EC), uses no memory or port access drivers (WinRing0, RW-Everything...) and **never touches the BIOS or firmware**.
- **Every function that writes was first tested together with its way back.** For the fans, the way back is the firmware's auto mode, and it backs everything: temperature limits, exit, sleep and the watchdog.
- **Always auto on startup.** Coolant doesn't reapply a manual mode or curve when the laptop boots or wakes, and if it finds the fans in manual when it starts, it puts them back to auto.
- Even so, **use it at your own risk**. It's a personal project, not affiliated with or endorsed by Acer, and it has only been tested on one model.
- Found a security issue? Please report it privately, as explained in [SECURITY.md](SECURITY.md#english).

## Known issues

**The EC sometimes hangs after a restart.** On the ANV15-51 it has been seen twice that, right after a Windows *Restart*, the laptop's embedded controller reports frozen readings: the CPU shows ~25 °C under load and the fans 0 RPM. **It happens in NitroSense too**, and the first time Coolant wasn't even running. The cause is under investigation.

- **What to do:** save your work and do a full **Shut down** (not *Restart*). When you turn it back on, everything is normal again. Meanwhile the CPU protects itself (it throttles at 100 °C and shuts down if needed).
- Coolant detects it and warns you, and with *Start with Windows* it waits 3 minutes after sign-in before talking to the firmware, so it doesn't overlap with Acer's services at boot.
- There is no sign of permanent damage.

## Building from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows. `Coolant.sln` opens the app and the tests in Visual Studio or Rider.

```powershell
git clone https://github.com/jpgarcia04/coolant
cd coolant

# Run (PowerShell as administrator)
dotnet run --project src\Coolant -c Release

# Publish to Program Files (PowerShell as administrator)
dotnet publish src\Coolant -c Release -o "C:\Program Files\Coolant"
```

To build the installer you also need [Inno Setup 6](https://jrsoftware.org/isinfo.php):

```powershell
dotnet publish src\Coolant -c Release -r win-x64 --self-contained true -o publish
& "C:\Program Files (x86)\Inno Setup 6\ISCC.exe" installer\coolant.iss   # → installer\Output\Coolant-Setup.exe
```

GitHub Actions runs the tests and builds the installer (`.github/workflows/instalador.yml`) on every PR and push to `main`. When a `v*` tag is pushed, it publishes it to Releases with its SHA-256 and the notes from [CHANGELOG.md](CHANGELOG.md).

If you publish by hand, install to `C:\Program Files` if you plan to use *Start with Windows*: the startup task runs with administrator rights, and a folder any program can write to (Documents, `bin\`) would let something replace the `.exe`.

Hardware-free tests (curves and temperature limits, curve editor and EC detector, profile suggestions, black box, fan protection and app grouping):

```powershell
dotnet run --project tests\FanCurve.Tests
dotnet run --project tests\FanEditor.Tests
dotnet run --project tests\ProfileAdvisor.Tests
dotnet run --project tests\BlackBox.Tests
dotnet run --project tests\FanGuard.Tests
dotnet run --project tests\AppGroups.Tests
```

### How it's built

- C# / .NET 10 with WinForms, and the interface **hand-drawn with GDI+**: WPF took ~180 MB with just the home screen; this way it stays around 40 MB. Details (in Spanish) in [docs/diseno.md](docs/diseno.md).
- `src/Coolant/Hardware/`: everything that talks to the firmware over WMI (profiles, fans, battery, curves, watchdog, EC detector).
- `src/Coolant/Platform/`: Windows integration (global shortcut, NitroSense key, startup task, CPU/GPU/RAM load, sleep).
- `src/Coolant/History/`: the black box (48 h history).
- `scripts/probe/`: **read-only** PowerShell scripts to explore the WMI interface on your laptop. The ones that write are kept apart in `scripts/escritura/`, each with its way back.
- What is known about Acer's WMI interface and where it comes from: [docs/viabilidad.md](docs/viabilidad.md). How the curves were derived: [docs/curvas.md](docs/curvas.md). The docs are in Spanish.

## Contributing

The most useful thing right now is **testing on other Acer models**. How to do it, the safety rules (they apply to everyone) and how to build and test are in [CONTRIBUTING.md](CONTRIBUTING.md#english). Security issues are reported privately: [SECURITY.md](SECURITY.md#english). What changed in each version: [CHANGELOG.md](CHANGELOG.md) (in Spanish). The development diary, with every decision and measurement, is in [docs/estado.md](docs/estado.md) (in Spanish). Issues and PRs in English are welcome.

## Acknowledgements

- [G-Helper](https://github.com/seerge/g-helper), the reference lightweight app for ASUS laptops. Coolant follows its idea for Acer (it doesn't reuse its code).
- The Linux kernel [`acer-wmi`](https://github.com/torvalds/linux/blob/master/drivers/platform/x86/acer-wmi.c) driver and [Linuwu Sense](https://github.com/PXDiv/Div-Linuwu-Sense), for documenting Acer's WMI interface.
- [Manrope](https://github.com/sharanda/manrope) and [Unbounded](https://github.com/googlefonts/unbounded) fonts, under the SIL Open Font License.

Coolant is not affiliated with Acer. Acer, Nitro, Predator and NitroSense are trademarks of Acer Inc.

## License

[MIT](LICENSE). You can use, modify and redistribute Coolant freely as long as you keep the copyright notice. It comes as is, without warranty of any kind.

The Manrope and Unbounded fonts bundled with the app have their own license (SIL Open Font License, in `src/Coolant/Assets/fonts/`).
