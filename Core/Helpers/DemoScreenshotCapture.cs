using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NothingExplorer.Core.Interfaces;
using NothingExplorer.Core.Models;
using NothingExplorer.Native;
using NothingExplorer.ViewModels;

namespace NothingExplorer.Core.Helpers;

/// <summary>
/// Developer showcase helper triggered strictly via `--demo-capture &lt;outputDir&gt;`.
/// Captures 100% real WPF UI screenshots populated exclusively with sanitized demo data
/// (zero personal usernames, machine names, IPs, or user directories).
/// </summary>
public static class DemoScreenshotCapture
{
    public static async Task RunAsync(
        MainWindow window,
        MainWindowViewModel vm,
        IThemeService themeService,
        IIconProviderService iconProvider,
        string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        var demoRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "NothingExplorer_Demo");
        var projectsDir = Path.Combine(demoRoot, "Projects");
        var designDir = Path.Combine(projectsDir, "DesignSystem");
        var releaseDir = Path.Combine(projectsDir, "Release_v1");
        var mediaDir = Path.Combine(projectsDir, "Media");
        var archiveDir = Path.Combine(projectsDir, "Archive");
        var emptyDir = Path.Combine(projectsDir, "Scratch");

        try
        {
            BuildDemoFilesystem(demoRoot, projectsDir, designDir, releaseDir, mediaDir, archiveDir, emptyDir);

            // Apply temporary demo per-folder colors & tags
            themeService.SetFolderOverride(designDir, new FolderCustomization { BodyColorHex = "#3B82F6", TabColorHex = "#1D4ED8", DotColorHex = "#F4F4F4", ShowDot = true, TagLabel = "DESIGN" });
            themeService.SetFolderOverride(releaseDir, new FolderCustomization { BodyColorHex = "#D71921", TabColorHex = "#7F0D12", DotColorHex = "#F4F4F4", ShowDot = true, TagLabel = "RELEASE" });
            themeService.SetFolderOverride(mediaDir, new FolderCustomization { BodyColorHex = "#22C55E", TabColorHex = "#15803D", DotColorHex = "#F4F4F4", ShowDot = true, TagLabel = "MEDIA" });
            themeService.SetFolderOverride(archiveDir, new FolderCustomization { BodyColorHex = "#2C2C30", TabColorHex = "#18181B", DotColorHex = "#D71921", ShowDot = true, TagLabel = "ARCHIVE" });

            // Ensure dark theme + clean default settings for shots 1-3
            themeService.ApplyTheme(AppTheme.Dark);
            vm.ProToolsExpanded = false;
            vm.IsSettingsOpen = false;
            window.DismissStartupSplash(instant: true);

            // Sanitize Sidebar Drives & TreeRoots with demo drives (zero real drive names/sizes)
            var demoDrives = BuildDemoDrives(iconProvider);
            vm.Sidebar.Drives.Clear();
            vm.Sidebar.TreeRoots.Clear();
            foreach (var d in demoDrives)
            {
                vm.Sidebar.Drives.Add(d);
                vm.Sidebar.TreeRoots.Add(new DirectoryTreeNodeViewModel(d.DisplayName, d.RootPath, null, null));
            }

            // Shot 1: This PC Bento Dashboard + Live Hardware Telemetry (Dark Mode)
            var pane = vm.ActiveTab!.PrimaryPane;
            await pane.NavigateToAsync(FilePaneViewModel.ThisPcPath, recordHistory: false);
            pane.StopHardwareTelemetryForDemo();
            pane.IsThisPcTelemetryExpanded = true;
            pane.IsThisPcFoldersExpanded = true;
            pane.StopHardwareTelemetryForDemo();
            pane.MachineTelemetry = "NOTHING-WORKSTATION  //  3 DRIVE(S)  ·  X64";
            pane.SystemStorageSummary = "1.28 TB USED  /  2.50 TB TOTAL  ·  1.22 TB FREE";
            pane.StatusTelemetry = "THIS PC  ·  3 DRIVE(S)  ·  1.22 TB AVAILABLE";
            pane.LoadTimeTelemetry = "4.2 ms";
            pane.HardwareTelemetry = new HardwareTelemetrySnapshot
            {
                CpuName = "Intel Core i9-14900K",
                CpuLoadPercent = 16,
                CpuClockAndCores = "3.20 GHz  ·  24T",
                CpuTempText = "42°C",
                CpuIsHot = false,
                RamLoadPercent = 41,
                RamUsedTotalText = "13.1 / 32.0 GB",
                RamDetailsText = "18.9 GB FREE  ·  COMMIT 16.4 GB",
                GpuName = "NVIDIA GeForce RTX 4080",
                GpuLoadPercent = 11,
                GpuVramText = "VRAM 2.4 / 16.0 GB",
                GpuTempText = "38°C",
                GpuIsHot = false,
                NetAdapterName = "ETHERNET",
                NetDownText = "↓ 14.8 MB/s",
                NetUpText = "↑ 2.4 MB/s",
                NetIpAndLinkText = "192.168.1.42  ·  1 Gbps",
                NetActivityRatio = 0.42
            };

            pane.ThisPcDrives.Clear();
            foreach (var d in demoDrives) pane.ThisPcDrives.Add(d);

            // Also neutralize Recycle Bin count in demo shots
            vm.Sidebar.RecycleBinLabel = "Recycle Bin";
            for (int i = 0; i < pane.ThisPcFolders.Count; i++)
            {
                if (pane.ThisPcFolders[i].Path.StartsWith("shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase))
                {
                    pane.ThisPcFolders[i] = pane.ThisPcFolders[i] with { Name = "Recycle Bin" };
                }
            }

            await WaitForRenderAsync(300);
            SaveWindowPng(window, Path.Combine(outputDir, "Screenshot_ThisPC_Dark.png"));

            // Shot 2: Dual-Pane Split View (F3) with Custom Folder Colors & Tags
            await pane.NavigateToAsync(projectsDir, recordHistory: false, bypassCache: true);
            pane.ViewMode = FileViewMode.Details;
            await vm.ToggleSplitViewAsync();
            if (vm.ActiveTab.SecondaryPane is { } rightPane)
            {
                await rightPane.NavigateToAsync(designDir, recordHistory: false, bypassCache: true);
                rightPane.ViewMode = FileViewMode.Grid;
            }
            vm.ActiveTab.FocusPane(pane);
            vm.ProToolsExpanded = true;

            await WaitForRenderAsync(500);
            SaveWindowPng(window, Path.Combine(outputDir, "Screenshot_SplitView_Dark.png"));

            // Shot 3: Spacebar Quick Look Pro (Syntax-Highlighted Code Preview)
            await vm.ToggleSplitViewAsync(); // back to single pane for clean showcase
            vm.ProToolsExpanded = false;
            var csItem = pane.Items.FirstOrDefault(i => i.Name.Equals("Program.cs", StringComparison.OrdinalIgnoreCase));
            if (csItem is not null)
            {
                vm.QuickLook.PositionTelemetry = "5 / 11";
                await vm.QuickLook.PreviewItemAsync(csItem);
            }

            await WaitForRenderAsync(600);
            SaveWindowPng(window, Path.Combine(outputDir, "Screenshot_QuickLook_Dark.png"));
            vm.QuickLook.Close();

            // Shot 4: Light Mode + Personalization Studio Drawer
            themeService.ApplyTheme(AppTheme.Light);
            vm.IsSettingsOpen = true;
            await WaitForRenderAsync(450);
            SaveWindowPng(window, Path.Combine(outputDir, "Screenshot_Studio_Light.png"));

            // Restore dark mode & close settings cleanly
            vm.IsSettingsOpen = false;
            themeService.ApplyTheme(AppTheme.Dark);
        }
        finally
        {
            themeService.SetFolderOverride(designDir, null);
            themeService.SetFolderOverride(releaseDir, null);
            themeService.SetFolderOverride(mediaDir, null);
            themeService.SetFolderOverride(archiveDir, null);
            try { if (Directory.Exists(demoRoot)) Directory.Delete(demoRoot, recursive: true); } catch { }
        }
    }

    private static List<DriveCardViewModel> BuildDemoDrives(IIconProviderService iconProvider)
    {
        var specs = new[]
        {
            new DriveMetrics { RootPath = @"C:\", VolumeLabel = "System", DriveFormat = "NTFS", DriveType = DriveType.Fixed, TotalBytes = 512L * 1024 * 1024 * 1024, FreeBytes = 61L * 1024 * 1024 * 1024, IsReady = true },
            new DriveMetrics { RootPath = @"D:\", VolumeLabel = "Projects", DriveFormat = "NTFS", DriveType = DriveType.Fixed, TotalBytes = 1024L * 1024 * 1024 * 1024, FreeBytes = 492L * 1024 * 1024 * 1024, IsReady = true },
            new DriveMetrics { RootPath = @"E:\", VolumeLabel = "Media", DriveFormat = "exFAT", DriveType = DriveType.Removable, TotalBytes = 1024L * 1024 * 1024 * 1024, FreeBytes = 685L * 1024 * 1024 * 1024, IsReady = true }
        };

        return specs.Select(m => new DriveCardViewModel(m, iconProvider.GetDriveIcon(m))).ToList();
    }

    private static void BuildDemoFilesystem(params string[] dirs)
    {
        foreach (var d in dirs) Directory.CreateDirectory(d);

        var projectsDir = dirs[1];
        var designDir = dirs[2];
        var releaseDir = dirs[3];
        var mediaDir = dirs[4];
        var archiveDir = dirs[5];

        // Non-empty markers for folders (so active folders get Nothing Red dot, Scratch stays empty gray dot)
        File.WriteAllText(Path.Combine(designDir, "Tokens.json"), "{\n  \"canvas\": \"#0A0A0A\",\n  \"accent\": \"#D71921\"\n}");
        File.WriteAllText(Path.Combine(designDir, "Typography.md"), "# Nothing Explorer Typography\n- Monospace telemetry\n- Geometric sans-serif file lists");
        File.WriteAllText(Path.Combine(designDir, "Icons.xaml"), "<ResourceDictionary />");
        File.WriteAllText(Path.Combine(designDir, "BentoGrid.cs"), "public sealed class BentoGrid { }");
        File.WriteAllText(Path.Combine(releaseDir, "NothingExplorer.exe.sha256"), "b7e6f05c666640816a26ba7c641661f04934e7ac29b3551d37bc01d96e4f2d39");
        File.WriteAllText(Path.Combine(mediaDir, "LaunchTrailer.mp4"), "demo");
        File.WriteAllText(Path.Combine(archiveDir, "v0.9_Backup.zip"), "demo");

        // Rich demo files in Projects root
        File.WriteAllText(Path.Combine(projectsDir, "Program.cs"), """
            using System.Threading.Channels;
            using NothingExplorer.Core.Cache;

            namespace NothingExplorer.Engine;

            /// <summary>
            /// Zero-allocation directory pipeline with sub-10ms LRU snapshot hits.
            /// </summary>
            public sealed class FastDirectoryPipeline
            {
                private readonly LruCache<string, DirectorySnapshot> _cache = new(64);

                public async Task<int> ScanAsync(string rootPath, CancellationToken ct)
                {
                    // Stream entries asynchronously without blocking the WPF UI thread
                    var channel = Channel.CreateBounded<string>(512);
                    int count = 0;

                    await foreach (var entry in channel.Reader.ReadAllAsync(ct))
                    {
                        count++;
                    }

                    return count;
                }
            }
            """);
        File.WriteAllText(Path.Combine(projectsDir, "Architecture.md"), "# Nothing Explorer Architecture\n\n- STA-Isolated Shell Extensions\n- Dual-Engine Parallel & NTFS MFT Search\n- ReadyToRun Native Compilation\n");
        File.WriteAllText(Path.Combine(projectsDir, "TelemetryConfig.json"), "{\n  \"refreshMs\": 1500,\n  \"nvmlEnabled\": true,\n  \"theme\": \"Dark\"\n}");
        File.WriteAllText(Path.Combine(projectsDir, "Benchmark_Results.txt"), "Nothing Explorer: 90.3 / 100\nWindows Explorer: 41.6 / 100\n");
        File.WriteAllText(Path.Combine(projectsDir, "NothingExplorer.sln"), "Microsoft Visual Studio Solution File, Format Version 12.00");
        File.WriteAllText(Path.Combine(projectsDir, "Release_Notes.pdf"), "%PDF-1.7 Demo");
    }

    private static async Task WaitForRenderAsync(int delayMs)
    {
        await Task.Delay(delayMs);
        await Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Render);
    }

    private static void SaveWindowPng(Window window, string filePath)
    {
        window.UpdateLayout();
        int width = (int)Math.Ceiling(window.ActualWidth);
        int height = (int)Math.Ceiling(window.ActualHeight);
        if (width <= 0 || height <= 0) return;

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(window);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(filePath);
        encoder.Save(fs);
    }
}
