<p align="center">
  <img src="Assets/Benchmark_Poster_EN.png" alt="Nothing Explorer vs Windows File Explorer Benchmark" width="100%" />
</p>

<h1 align="center">NOTHING EXPLORER</h1>

<p align="center">
  <strong>An ultra-fast, crash-isolated, industrial-minimalist replacement for Windows File Explorer built with C# (.NET 8) &amp; WPF.</strong>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-8.0-D71921?style=for-the-badge&logo=dotnet&logoColor=white" alt=".NET 8" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011-141414?style=for-the-badge&logo=windows11&logoColor=white" alt="Windows 10/11" />
  <img src="https://img.shields.io/badge/Benchmark-90.3%20%2F%20100-D71921?style=for-the-badge" alt="Benchmark Score" />
  <img src="https://img.shields.io/badge/License-MIT-262626?style=for-the-badge" alt="MIT License" />
</p>

---

## Interface Showcase

### This PC Bento Dashboard & Live Hardware Telemetry (Dark Mode)
<p align="center">
  <img src="Assets/Screenshot_ThisPC_Dark.png" alt="Nothing Explorer This PC Dashboard & Live Telemetry" width="100%" />
</p>

### Dual-Pane Split View (`F3`) & Per-Folder Custom Colors / Tags (`Ctrl+Shift+C`)
<p align="center">
  <img src="Assets/Screenshot_SplitView_Dark.png" alt="Nothing Explorer Dual-Pane Split View and Custom Folder Colors" width="100%" />
</p>

### Instant `Spacebar` Quick Look Pro (Syntax-Highlighted Code, Media Timeline, ZIP & Images)
<p align="center">
  <img src="Assets/Screenshot_QuickLook_Dark.png" alt="Nothing Explorer Spacebar Quick Look" width="100%" />
</p>

### Light Mode & Personalization Studio (`Settings // Studio`)
<p align="center">
  <img src="Assets/Screenshot_Studio_Light.png" alt="Nothing Explorer Light Mode and Personalization Studio" width="100%" />
</p>

---

## Performance Benchmarks (UI Automation · True TTI)

Measured head-to-head against native **Windows 11 File Explorer (`explorer.exe`)** using our included automated Windows UI Automation suite ([`ExplorerBenchmark`](ExplorerBenchmark/)), across 1 warm-up + 4 isolated measured runs on a 16-core Windows 11 machine. Full report in [`Benchmark_Report.md`](Benchmark_Report.md).

| Test Scenario | Windows 11 Explorer | Nothing Explorer (R2R) | Advantage |
| :--- | :---: | :---: | :---: |
| **Launch to Interactive** | `898.4 ms` | **`369.6 ms`** | **2.4× faster (+58.9%)** |
| **Heavy 10,000-File Folder** | `942.4 ms` | **`332.4 ms`** | **2.8× faster (+64.7%)** |
| **Deep Search (25,000 Nested Files)** | `2,035.0 ms` | **`521.6 ms`** | **3.9× faster (+74.4%)** |
| **RAM Footprint (3 Tabs / Windows)** | `562.2 MB` | **`201.0 MB`** | **64.2% less RAM (-361 MB)** |
| **Overall Weighted Score** | `41.6 / 100` | **`90.3 / 100`** | **+48.7 pts lead** |

---

## Key Features

### Design & Personalization
- **Industrial Bento Minimalism:** Deep Matte Obsidian (`#0A0A0A`) Dark Mode & Soft Alabaster (`#F4F4F4`) Light Mode with elevated rounded cards, 1px hairline borders, Win32 DWM rounded corners, and `Solid Matte / Mica / Acrylic` backdrops.
- **Custom Vector Icon System:** Crisp state-aware vector icons (`Themes/Icons.xaml`) for empty vs active folders, engraved Quick Access folders (`Desktop`, `Downloads`, `Documents`, `Pictures`, `Music`, `Videos`), SSD cartridge drive icons, and live `SHQueryRecycleBin` empty/full canister icons.
- **Personalization Studio & Per-Folder Colors (`Ctrl+Shift+C`):** Customize global Accent Color, Default Folder Color, List Density (`Compact / Standard / Relaxed`), Card Radius, Font Size — plus customize **any individual folder on any drive** with its own body/tab/dot color and monospace tag badge (`WORK`, `VIP`, `GAMES`).

### This PC Bento Dashboard & Live Hardware Telemetry
- **Collapsible Live Hardware Telemetry Deck:** Real-time **CPU** load & temperature (`°C`), **RAM** usage & commit, **GPU** core load, VRAM & die temperature (direct `nvml.dll` on NVIDIA without Admin), and live **Network** download/upload speeds (`↓ / ↑`), link speed & local IP — auto-pauses when leaving `This PC` for zero background overhead.
- **Modular 3-Column Drive Cards:** Segmented dot-matrix storage meters that automatically highlight in red at ≥85% capacity, plus collapsible Quick Access folder grid.

### Power-User Productivity
- **Pro `Spacebar` Quick Look:** macOS-style spring-animated floating preview for **Video & Audio** (interactive seek timeline, `-10s/+10s`, `0.5×–2.0×` speed, volume/mute, dedicated Audio Deck), **Images** (zoom + 90° rotate), **Code & Markdown** (syntax highlighting, `A-/A+`, 1-click Copy), **ZIP Archives** (inspect contents without extracting), and **PDFs**.
- **Dual-Pane Split View (`F3`):** Split any tab horizontally into two independent panes with full drag & drop between panes.
- **Dual-Engine Fast Search (`Ctrl+F` + `Enter`):** Barrier-free, zero-allocation `ReadOnlySpan<char>` parallel worker pool for non-admin use + 512 KB buffered **NTFS Master File Table (MFT)** scanner when elevated.
- **Non-Blocking Copy/Move Queue:** Chunked async transfer manager with Pause/Resume, live `MB/s` telemetry, conflict policies, and optional **SHA-256 integrity verification**.
- **Batch Rename (`Ctrl+M`):** Bulk rename with Find/Replace, **Regex**, sequential numbering, and live Before → After collision preview.
- **Background Folder Sizes & Live Auto-Refresh:** Optional async directory sizing + debounced `FileSystemWatcher` auto-refresh.

### Stability & Safe OS Integration
- **Crash-Isolated Architecture:** Dedicated STA worker threads with exception trapping & timeouts isolate `IContextMenu` shell extensions and `IShellItemImageFactory` thumbnails from the UI thread.
- **Smart OS Fallback:** Virtual namespaces (`shell:`, Control Panel, Recycle Bin, MTP/PTP) hand off cleanly to native `explorer.exe`.
- **Single-Instance NamedPipe IPC + Safe Default Integration:** Optional user-level (`HKCU`, no Admin required) **Set as Default File Explorer** + `Win + E` hook + **Start with Windows (`--background`)** + 1-click **Restore Windows Default**.

---

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Space` | Toggle Quick Look Preview (`←` / `→` to browse files) |
| `F3` | Toggle Dual-Pane Split View |
| `Ctrl + T` / `Ctrl + W` / `Ctrl + Tab` | New Tab / Close Tab / Switch Tab |
| `Alt + D` / `Ctrl + L` | Focus Editable Breadcrumb Path Bar |
| `Ctrl + F` (then `Enter`) | Filter Directory / Deep Recursive Search |
| `Ctrl + Shift + C` | Customize Selected Folder Color & Tag |
| `Ctrl + M` | Batch Rename (Regex + Sequential + Live Preview) |
| `F2` / `Ctrl + Shift + N` | Inline Rename / New Folder |
| `Del` / `Shift + Del` | Recycle Bin / Permanent Delete |
| `Alt + Enter` | Native Windows Properties Dialog |
| `Alt + Left` / `Alt + Right` / `Backspace` | Back / Forward / Up |

---

## Build & Run

### Prerequisites
- Windows 10 (19041+) or Windows 11
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### Quick Start (Development)
```powershell
git clone https://github.com/miladbahmanyar/NothingExplorer.git
cd NothingExplorer
dotnet run -c Release
```

### Publish Native ReadyToRun (Recommended for Maximum Speed)
```powershell
dotnet publish NothingExplorer.csproj -c Release -r win-x64 --self-contained false
```
Run the compiled binary at:
`bin\Release\net8.0-windows\win-x64\publish\NothingExplorer.exe`

### Run the Automated Benchmark Suite
```powershell
dotnet run --project ExplorerBenchmark\ExplorerBenchmark.csproj -c Release
```

---

## Project Structure

```text
NothingExplorer/
├── Assets/                 # AppIcon.svg, app.ico, Benchmark Posters (EN/FA)
├── Controls/               # BreadcrumbBar, FilePaneView, QuickLookOverlay, SegmentedDriveBar, Modals
├── Core/                   # Models, LRU Cache, Settings, ThemeService, IconProviderService, SingleInstanceService
├── IO/                     # AsyncFileSystemEnumerator, DualEngineSearchService, TransferQueueService, FolderSizeCalculator
├── Native/                 # DwmWindowHelper, StaWorkerExecutor, ShellContextMenuService, ShellIconService, SystemTelemetryService
├── Themes/                 # NothingDark.xaml, NothingLight.xaml, Icons.xaml, NothingStyles.xaml
├── ViewModels/             # MVVM ViewModels (CommunityToolkit.Mvvm)
└── ExplorerBenchmark/      # Automated UI Automation Benchmark Suite vs Windows Explorer
```

---

## Code signing policy 

Free code signing provided by [SignPath.io](https://about.signpath.io/), certificate by [SignPath Foundation](https://signpath.org/).  Nothing Explorer releases are built from the public source code in this repository via GitHub Actions and signed through SignPath. Only binaries built from this repository's source are signed, and every release is manually approved before signing.

## License

Distributed under the **MIT License**. See [`LICENSE`](LICENSE) for details.
