# NetThrottle

<p align="center">
  <img src="docs/screenshot.png" alt="NetThrottle main window" width="880">
</p>
<p align="center">
  <img src="docs/screenshot-light.png" alt="NetThrottle in the light theme" width="880">
</p>

A Windows desktop app that rate-limits per-process network bandwidth, with separate download and upload caps for each application.

**English** | [한국어](README.ko.md)

## Features

- Per-process bandwidth limits keyed by image name (e.g. `chrome.exe`), so rules survive process restarts.
- Independent **download** and **upload** caps in Kbps (or Mbps); leave a box empty for no limit.
- Protocol selection per rule: **TCP**, **UDP**, or both.
- **IPv4 and IPv6.**
- Traffic shaping that **delays** packets, in order, to honor the configured average rate. Only what a sender keeps pushing past the limit (more than about two seconds' worth, e.g. a UDP flood) is dropped.
- Live up/down throughput shown per process, sampled once per second.
- Live list of every running process (name-sorted) with inline caps that apply instantly.
- A limited process stays listed (its name turns **red**) after it exits, and the limit re-applies automatically when it runs again.
- Live total up/down readout and a "limited only" filter.
- Closing the window minimizes to the notification tray; throttling keeps running in the background.
- Multi-language UI that follows the OS language (English & Korean included). Add a language by dropping a JSON file into the `locales/` folder next to the executable.
- Settings live in a dedicated dialog: language, **start with Windows** (elevated scheduled task), **start minimized to the tray**, and a **Kbps ⇄ Mbps** unit toggle.
- Sort any column (e.g. by live usage to find bandwidth hogs); the window remembers its size and position.
- **Light, dark and high-contrast** themes (or whatever Windows uses), an optional Mica / Acrylic glass background, and text that stays sharp at every display scale.
- Starting it a second time brings the running window up.
- Installer and portable distributions, with automatic update notifications from GitHub Releases.

## How it works

NetThrottle shapes traffic at the network layer using [WinDivert](https://github.com/basil00/WinDivert). A dedicated pump thread reads every TCP/UDP packet, attributes it to a process, and releases it through a per-(process, direction) token bucket.

The pipeline is:

1. **WinDivert** captures TCP/UDP packets at the network layer (filter `tcp or udp`).
2. The packet's local port is mapped to a **PID** via the Windows IP Helper extended TCP/UDP tables, and the PID resolves to a process image name.
3. Rules are matched by **image name + protocol**.
4. Matching packets pass through a **token bucket** that says how long to hold each of them back; a single queue sends them on in order. The queue is bounded, so a sender that ignores the limit loses packets the way it would at a slow router.

Throughput counters are accumulated for every matched process and differentiated into a live rate by the UI once per second.

## Requirements

- **Windows 10 or 11 (x64).**
- Must run **as Administrator** — WinDivert loads a signed kernel-mode driver.
- `WinDivert.dll` and `WinDivert64.sys` (v2.2.x, x64) must sit next to `NetThrottle.exe`. The installer and portable zip bundle these for you.

## Installation

### Installer (`.exe`)

1. Download `NetThrottle_vX.Y.Z_Setup.exe` from the [latest release](https://github.com/akon47/NetThrottle/releases/latest).
2. Run it and follow the wizard. Administrator elevation is requested automatically.
3. Launch NetThrottle from the Start menu or desktop shortcut.

Installed builds store settings in `%AppData%\NetThrottle\settings.json`.

### Portable (`.zip`)

1. Download `NetThrottle_vX.Y.Z_Portable.zip` from the [latest release](https://github.com/akon47/NetThrottle/releases/latest).
2. Extract the `NetThrottle/` folder anywhere you like.
3. Run `NetThrottle.exe` directly (it will request Administrator elevation).

The portable folder ships a `portable.marker` file next to the executable. When that marker is present, `settings.json` is stored next to the exe, so the whole folder is self-contained and movable.

## Usage

1. Press **Start** to begin monitoring and shaping. The app requires Administrator elevation to open the WinDivert driver.
2. The grid lists every running process by image name, sorted alphabetically. Type in the search box to find one; the list keeps itself up to date.
3. On a process row, type a **Download** and/or **Upload** cap and press Enter. An empty box means no limit; the cap applies immediately while the engine is running.
4. Optionally change the **Protocol** (TCP, UDP, or both) for that process.
5. The two **Live** columns show each process's current throughput, updated once per second.
6. A process you have limited stays in the list after it exits — its name turns **red** — and the limit re-applies automatically when it runs again. Click the **×** at the end of the row to remove a limit. Press **Stop** to release all traffic.

## Updating

On launch, NetThrottle queries the GitHub Releases API for the latest release and compares the tag to its own assembly version. When a newer version is available it asks whether to update. You can also check from the settings window.

- **Installed build:** can self-update — it downloads the `*_Setup.exe` asset into a folder only administrators can write to, compares its SHA-256 with the one GitHub publishes, runs it, and exits.
- **Portable build:** does not self-install; it links to the releases page for a manual download.

## Building from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download), then build the solution:

```bash
dotnet build NetThrottle.sln -c Release
```

To run locally you still need the WinDivert native files present and must launch elevated. For development, drop `WinDivert.dll` and `WinDivert64.sys` (v2.2.x, x64) into:

```
src/NetThrottle.Engine/native/x64/
```

The Engine project copies them to the build output. Alternatively, place the two files beside the built `NetThrottle.exe`.

### Verifying the engine

`dotnet test` covers the parts that need no driver. `tools/NetThrottle.SmokeTest` is a headless end-to-end check with the real one: over loopback, with IPv4 and with IPv6, it compares the throughput without the engine, with the engine but no limit, and with a per-process cap, checks that every byte arrives, and floods a limited process with UDP. CI runs it on every push. To run it yourself, place the WinDivert files next to the built `NetThrottle.SmokeTest.exe` and start it **as administrator**.

To look at the windows without touching the network, `NetThrottle.exe --screenshot out.png --page main|settings|dialog|error|progress|menu --theme Dark|Light|HighContrast --glass Mica --lang en|ko --dpi 144` renders one with made-up data to a file.

## Releasing

Releases are tag-driven. Pushing a `vX.Y.Z` tag runs [`.github/workflows/release.yml`](.github/workflows/release.yml), which:

1. Derives the version from the tag.
2. Publishes a self-contained single-file `win-x64` executable (`NetThrottle.exe`).
3. Downloads the pinned WinDivert release, checks its hash, and bundles `WinDivert.dll` + `WinDivert64.sys`.
4. Produces and uploads exactly two assets to the GitHub Release:
   - `NetThrottle_vX.Y.Z_Setup.exe` — NSIS installer.
   - `NetThrottle_vX.Y.Z_Portable.zip` — extract the `NetThrottle/` folder and run `NetThrottle.exe` directly.

```bash
git tag v1.2.3
git push origin v1.2.3
```

## Project structure

| Project | Target | Description |
| --- | --- | --- |
| `src/NetThrottle.Core` | `net10.0` | Models (`ThrottleRule`, `Direction`, `ProtocolKind`), the token-bucket shaper, and settings (`AppSettings`, `SettingsStore`). |
| `src/NetThrottle.Engine` | `net10.0-windows` | WinDivert P/Invoke, IP Helper port→PID mapping, the packet pump (`PacketEngine`), and packet parsing. |
| `src/Hwans.Wpf` | `net10.0-windows` (WPF) | The look: themes, window frame, controls, sharp text. A self-contained library that knows nothing about this app. |
| `src/NetThrottle.App` | `net10.0-windows` (WPF) | MVVM UI, services (`EngineController`, `SettingsService`, `ProcessListProvider`, `GitHubUpdateService`), and the `requireAdministrator` manifest. |
| `tests/NetThrottle.Tests` | `net10.0-windows` | Unit tests. |
| `tools/NetThrottle.SmokeTest` | `net10.0-windows` | Headless loopback check with the real driver (run as administrator). |

## License

Released under the [MIT License](LICENSE).

Author: Kim, Hwan (akon47@naver.com)
