# GPU Lens

**See which apps are using your graphics card, understand why, and stop what you don't need.**

🌐 Website: https://shahid070.github.io/gpu-lens/

GPU Lens is a free, open-source Windows app. It shows every app that's using your GPUs, explains in plain English what each one is doing, and warns you when something hidden keeps a GPU busy, such as a miner, a stuck render or a forgotten AI script.

It's built for laptops with two GPUs (for example AMD or Intel integrated graphics plus an NVIDIA GPU), but it works with any GPU Windows can see.

> Download the installer from the [Releases](../../releases) page.

![GPU Lens showing an AI model running on the NVIDIA GPU](docs/screenshots/live.png)

## Screenshots

| Details for one app | History |
|---|---|
| ![The details panel for llama-server: what it's doing, its stats and actions](docs/screenshots/details.png) | ![History of GPU use today, with the apps that used it most](docs/screenshots/history.png) |

| Settings and modes |
|---|
| ![Settings: Normal, Gaming and Battery modes explained, alerts and history](docs/screenshots/settings.png) |

## Features

**Live view**
- A tile for each GPU in its own colour (AMD teal, NVIDIA amber, Intel blue). Each tile shows usage, the last minute as a graph, which engines are busy (3D, Video, Compute…) and memory.
- An honest state: a sleeping NVIDIA laptop GPU says *Asleep*, not "0%".
- One headline with the most important thing happening right now, plus a useful tip.
- A list of every app using a GPU, with a **What's happening** column ("Playing video", "Running an AI model", "Drawing your desktop"…). Rows hold still while your pointer is over the list.
- Click an app to open its details. The panel explains what the app is doing and lets you:
  - go to its window or open its folder
  - choose which GPU it runs on (the same setting as Windows Graphics settings)
  - lower or restore its priority
  - end it (Windows system processes are protected)

**Background alerts**
- Keeps watching from the system tray after you close the window.
- Sends a Windows notification when an app with no window keeps a GPU busy. Clicking the notification opens GPU Lens on that app.

**Modes**
| Mode | For | What it does |
|---|---|---|
| Normal | Everyday use | Only watches. Puts back anything the other modes changed. Alerts at 40% background use. |
| Gaming | Playing, rendering, editing | Browsers, chat, music and launchers get lower priority while in the background. Optionally moves them to the power-saving GPU. |
| Battery | Unplugged | Moves those apps to the power-saving GPU so the fast GPU can sleep. Lower priority in the background. Alerts from 10%. |

Your game, the app in front and Windows itself are never touched.

**History**
- Saves one small line per minute, only on your PC.
- Charts and app rankings for the last hour, today, 24 hours or 7 days.
- Shows what ran **while you were away** (for example overnight) or **on battery**.

## Privacy

Everything stays on your PC, in `%LocalAppData%\GpuLens`. GPU Lens has no accounts, no analytics and no ads, and it makes no network connections.

## Install

1. Download `GpuLens-Setup-x.y.z.exe` from [Releases](../../releases).
2. Run it. It installs for your Windows account only, with no admin prompt.

The installer isn't code-signed, so Windows SmartScreen may show *"Windows protected your PC"*. Click **More info → Run anyway**. You can always build it yourself from this source.

To uninstall, go to **Settings → Apps → GPU Lens → Uninstall**. The uninstaller asks whether to keep your settings and history.

## Requirements

- Windows 10 version 1809 or newer, or Windows 11
- An up-to-date graphics driver
- For NVIDIA CUDA/AI work: the NVIDIA driver (GPU Lens reads it through `nvml.dll`, which the driver installs)

## Build from source

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download) on Windows.

```bat
git clone https://github.com/<your-username>/gpu-lens.git
cd gpu-lens
dotnet run
```

Or double-click `build-and-run.bat`. It closes a running copy, builds, and starts GPU Lens. The build log goes to `build-log.txt`.

### Make the installer

1. Run `publish.bat`. It builds `publish\GpuLens.exe`: one self-contained file with .NET included, about 78 MB.
2. Install [NSIS 3](https://nsis.sourceforge.io/), then run:
   ```bat
   makensis installer\GpuLens.nsi
   ```
   This makes `GpuLens-Setup-<version>.exe` in the repo folder.

The installer shows `installer\TERMS.txt`, and Next stays disabled until *I accept* is ticked. It adds Start menu and Desktop shortcuts, an optional *Start with Windows* entry, and an entry in Settings → Apps.

GitHub Actions builds every push. When you push a tag such as `v0.3.0`, it also builds the installer and attaches it to a release (see `.github/workflows/build.yml`).

### Tests

`run-tests.bat` runs 16 checks against the running copy and writes `test-results.txt`. It checks:
- single instance
- notifications registration
- the alert link
- history saving
- the NVIDIA driver
- the watchdog, by running a hidden AI job on the NVIDIA GPU with [Ollama](https://ollama.com) and `llama3.2:1b`, then checking an alert fires with the real usage

Start GPU Lens with `build-and-run.bat` first.

## How it works

| Part | Source |
|---|---|
| Per-app and per-GPU usage | Windows `GPU Engine` / `GPU Process Memory` / `GPU Adapter Memory` performance counters (`Core/GpuSampler.cs`) |
| GPU names, vendors, memory | DXGI (`Core/DxgiAdapters.cs`) |
| CUDA work Windows misses | NVIDIA NVML (`Core/NvmlReader.cs`, `Core/NvidiaMonitor.cs`). It handles the laptop GPU sleeping and waking. |
| Plain-English explanations | Offline rules (`Core/Insights.cs`) |
| Modes | `Core/ProfileManager.cs`. Every change is recorded and restored. |
| Per-app GPU choice | `HKCU\Software\Microsoft\DirectX\UserGpuPreferences` (`Core/GpuPreference.cs`) |
| History | Per-day CSV files (`Core/HistoryStore.cs`) |
| Tray and notifications | `Core/TrayService.cs` (WinRT toasts with a `gpulens:` link) |
| UI | WPF: `MainWindow.xaml`, plus `MainWindow.Live.cs`, `.History.cs` and `.Settings.cs` |

## Known limits

- Websites use the GPU through the browser, so all tabs appear under the browser's name. Use **Shift+Esc** in Chrome or Edge to find the busy tab.
- Moving an app to another GPU takes effect the next time that app starts, and only matters on PCs with two GPUs.
- So far it has been tested on one Windows 11 laptop (AMD Radeon + NVIDIA RTX 3050). Reports from other setups are very welcome. Please open an issue.
- If Windows *Do Not Disturb* is on, alerts are held back unless GPU Lens is added to priority notifications.

## Contributing

Issues and pull requests are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[MIT](LICENSE) © 2026 Shahid Shaikh
