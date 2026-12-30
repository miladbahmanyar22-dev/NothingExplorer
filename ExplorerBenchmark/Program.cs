using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Automation;

namespace ExplorerBenchmark;

public sealed record MetricStats(double Median, double Average, double[] Samples)
{
    public static MetricStats FromSamples(double[] samples)
    {
        var sorted = samples.OrderBy(x => x).ToArray();
        double median = sorted.Length % 2 == 1
            ? sorted[sorted.Length / 2]
            : (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2.0;
        return new MetricStats(median, sorted.Average(), samples);
    }
}

public sealed record SuiteResults(
    string AppName,
    MetricStats LaunchMs,
    MetricStats Heavy10kMs,
    MetricStats Search25kMs,
    MetricStats RamDeltaMb,
    MetricStats BackNavMs);

public static class Program
{
    private const int MeasuredRuns = 4;

    [STAThread]
    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("======================================================================");
        Console.WriteLine("  NOTHING EXPLORER vs WINDOWS FILE EXPLORER — BENCHMARK SUITE (UIA)");
        Console.WriteLine("======================================================================\n");

        var solutionRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
        var r2rExe = Path.Combine(solutionRoot, "bin", "Release", "net8.0-windows", "win-x64", "publish", "NothingExplorer.exe");
        var customExe = File.Exists(r2rExe)
            ? r2rExe
            : Path.Combine(solutionRoot, "bin", "Release", "net8.0-windows", "NothingExplorer.exe");

        if (!File.Exists(customExe))
        {
            Console.Error.WriteLine($"ERROR: Release binary not found at: {customExe}");
            Console.Error.WriteLine("Run 'dotnet build -c Release' first.");
            return 1;
        }

        // Ensure no leftover NothingExplorer instances interfere with RAM/CPU measurements
        foreach (var proc in Process.GetProcessesByName("NothingExplorer"))
        {
            try { proc.Kill(); proc.WaitForExit(2000); } catch { }
            finally { proc.Dispose(); }
        }

        using var sandbox = BenchmarkSandbox.Create();

        // Phase A: Native Windows File Explorer (isolated)
        Console.WriteLine(">>> PHASE A: Benchmarking Native Windows File Explorer (explorer.exe)...");
        var windowsResults = RunWindowsExplorerSuite(sandbox);

        Thread.Sleep(1500);
        GC.Collect();

        // Phase B: Nothing OS File Explorer (isolated)
        Console.WriteLine("\n>>> PHASE B: Benchmarking Nothing OS File Explorer (NothingExplorer.exe)...");
        var customResults = RunNothingExplorerSuite(sandbox, customExe);

        // Build & write report
        var reportPath = Path.Combine(solutionRoot, "Benchmark_Report.md");
        var markdown = BuildMarkdownReport(windowsResults, customResults);
        File.WriteAllText(reportPath, markdown, Encoding.UTF8);

        Console.WriteLine("\n" + markdown);
        Console.WriteLine($"\n[Report] Saved to: {reportPath}");
        return 0;
    }

    // ==================== WINDOWS FILE EXPLORER BENCHMARKS ====================
    private static SuiteResults RunWindowsExplorerSuite(BenchmarkSandbox sb)
    {
        var launch = MeasureWithWarmup("Win Explorer - Launch TTI", () => MeasureWindowsOpenFolder(sb.StandardFolder, "std_doc"));
        var heavy10k = MeasureWithWarmup("Win Explorer - 10K Files Load", () => MeasureWindowsOpenFolder(sb.Heavy10kFolder, "heavy_item"));
        var search25k = MeasureWithWarmup("Win Explorer - 25K Deep Search", () => MeasureWindowsSearch(sb.DeepSearchFolder, sb.SearchNeedleName));
        var ramDelta = MeasureWithWarmup("Win Explorer - 3-Window RAM Delta (MB)", () => MeasureWindowsRamDelta(sb));
        var backNav = MeasureWithWarmup("Win Explorer - Rapid Alt+Left Back (x2)", () => MeasureWindowsBackNav(sb));

        return new SuiteResults("Windows File Explorer", launch, heavy10k, search25k, ramDelta, backNav);
    }

    private static double MeasureWindowsOpenFolder(string folderPath, string expectedPrefix)
    {
        var existing = NativeInputAndAutomation.GetVisibleExplorerWindowHandles();
        var sw = Stopwatch.StartNew();

        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folderPath}\"") { UseShellExecute = true });

        var hwnd = NativeInputAndAutomation.WaitForNewExplorerHandle(existing, TimeSpan.FromSeconds(20));
        if (hwnd == IntPtr.Zero)
        {
            throw new TimeoutException($"Windows Explorer did not open for {folderPath}");
        }

        var win = AutomationElement.FromHandle(hwnd);
        NativeInputAndAutomation.WaitForPopulatedFileList(win, expectedPrefix, TimeSpan.FromSeconds(25));
        sw.Stop();

        NativeInputAndAutomation.CloseWindowGracefully(hwnd);
        Thread.Sleep(450);
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double MeasureWindowsSearch(string deepFolder, string needleName)
    {
        var existing = NativeInputAndAutomation.GetVisibleExplorerWindowHandles();
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{deepFolder}\"") { UseShellExecute = true });

        var hwnd = NativeInputAndAutomation.WaitForNewExplorerHandle(existing, TimeSpan.FromSeconds(15));
        if (hwnd == IntPtr.Zero) throw new TimeoutException("Explorer window did not open for search.");

        var win = AutomationElement.FromHandle(hwnd);
        NativeInputAndAutomation.WaitForPopulatedFileList(win, "Sector_", TimeSpan.FromSeconds(15));
        Thread.Sleep(350);

        NativeInputAndAutomation.SetForegroundWindow(hwnd);
        Thread.Sleep(120);

        var sw = Stopwatch.StartNew();
        NativeInputAndAutomation.SendChord(NativeInputAndAutomation.VK_CONTROL, NativeInputAndAutomation.VK_F);
        Thread.Sleep(120);
        NativeInputAndAutomation.TypeText(Path.GetFileNameWithoutExtension(needleName));
        NativeInputAndAutomation.SendKey(NativeInputAndAutomation.VK_RETURN);

        NativeInputAndAutomation.WaitForPopulatedFileList(win, "NOTHING_BENCH_NEEDLE", TimeSpan.FromSeconds(60));
        sw.Stop();

        NativeInputAndAutomation.CloseWindowGracefully(hwnd);
        Thread.Sleep(600);
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double MeasureWindowsRamDelta(BenchmarkSandbox sb)
    {
        Thread.Sleep(600);
        double baselineMb = NativeInputAndAutomation.GetTotalExplorerPrivateMb();
        var opened = new List<IntPtr>();

        foreach (var (folder, prefix) in new[]
        {
            (sb.StandardFolder, "std_doc"),
            (sb.Heavy10kFolder, "heavy_item"),
            (sb.NavLevel0, "nav0_item")
        })
        {
            var existing = NativeInputAndAutomation.GetVisibleExplorerWindowHandles();
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
            var hwnd = NativeInputAndAutomation.WaitForNewExplorerHandle(existing, TimeSpan.FromSeconds(15));
            if (hwnd != IntPtr.Zero)
            {
                opened.Add(hwnd);
                NativeInputAndAutomation.WaitForPopulatedFileList(AutomationElement.FromHandle(hwnd), prefix, TimeSpan.FromSeconds(20));
            }
        }

        Thread.Sleep(600);
        double afterMb = NativeInputAndAutomation.GetTotalExplorerPrivateMb();
        double delta = Math.Max(1.0, afterMb - baselineMb);

        foreach (var hwnd in opened)
        {
            NativeInputAndAutomation.CloseWindowGracefully(hwnd);
        }

        Thread.Sleep(700);
        return delta;
    }

    private static double MeasureWindowsBackNav(BenchmarkSandbox sb)
    {
        var existing = NativeInputAndAutomation.GetVisibleExplorerWindowHandles();
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{sb.NavLevel0}\"") { UseShellExecute = true });

        var hwnd = NativeInputAndAutomation.WaitForNewExplorerHandle(existing, TimeSpan.FromSeconds(15));
        if (hwnd == IntPtr.Zero) throw new TimeoutException("Explorer window did not open for navigation.");

        var win = AutomationElement.FromHandle(hwnd);
        NativeInputAndAutomation.WaitForPopulatedFileList(win, "nav0_item", TimeSpan.FromSeconds(15));

        // Navigate 3 levels deep via Alt+D
        foreach (var (path, marker) in new[]
        {
            (sb.NavLevel1, "nav1_item"),
            (sb.NavLevel2, "nav2_item"),
            (sb.NavLevel3, "nav3_item")
        })
        {
            NativeInputAndAutomation.SetForegroundWindow(hwnd);
            Thread.Sleep(80);
            NativeInputAndAutomation.SendChord(NativeInputAndAutomation.VK_MENU, NativeInputAndAutomation.VK_D);
            Thread.Sleep(100);
            NativeInputAndAutomation.TypeText(path);
            NativeInputAndAutomation.SendKey(NativeInputAndAutomation.VK_RETURN);
            NativeInputAndAutomation.WaitForPopulatedFileList(win, marker, TimeSpan.FromSeconds(15));
        }

        Thread.Sleep(250);
        NativeInputAndAutomation.SetForegroundWindow(hwnd);

        // Measure 2 consecutive Alt+Left Back navigations
        var sw = Stopwatch.StartNew();
        NativeInputAndAutomation.SendChord(NativeInputAndAutomation.VK_MENU, NativeInputAndAutomation.VK_LEFT);
        NativeInputAndAutomation.WaitForPopulatedFileList(win, "nav2_item", TimeSpan.FromSeconds(15));

        NativeInputAndAutomation.SendChord(NativeInputAndAutomation.VK_MENU, NativeInputAndAutomation.VK_LEFT);
        NativeInputAndAutomation.WaitForPopulatedFileList(win, "nav1_item", TimeSpan.FromSeconds(15));
        sw.Stop();

        NativeInputAndAutomation.CloseWindowGracefully(hwnd);
        Thread.Sleep(450);
        return sw.Elapsed.TotalMilliseconds;
    }

    // ==================== NOTHING EXPLORER BENCHMARKS ====================
    private static SuiteResults RunNothingExplorerSuite(BenchmarkSandbox sb, string exePath)
    {
        // Start 1 resident host instance (--background) for true apples-to-apples parity with resident explorer.exe!
        using var residentHost = Process.Start(new ProcessStartInfo(exePath, "--background") { UseShellExecute = false })!;
        Thread.Sleep(1800);

        MetricStats launch, heavy10k;
        try
        {
            launch = MeasureWithWarmup("Nothing Explorer - Launch TTI (Resident IPC)", () => MeasureCustomResidentOpenFolder(exePath, residentHost.Id, sb.StandardFolder, "std_doc"));
            heavy10k = MeasureWithWarmup("Nothing Explorer - 10K Files Load (Resident IPC)", () => MeasureCustomResidentOpenFolder(exePath, residentHost.Id, sb.Heavy10kFolder, "heavy_item"));
        }
        finally
        {
            KillProcessCleanly(residentHost);
            Thread.Sleep(450);
        }

        var search25k = MeasureWithWarmup("Nothing Explorer - 25K Deep Search", () => MeasureCustomSearch(exePath, sb.DeepSearchFolder, sb.SearchNeedleName));
        var ramDelta = MeasureWithWarmup("Nothing Explorer - 3-Tab RAM Footprint (MB)", () => MeasureCustomRamDelta(exePath, sb));
        var backNav = MeasureWithWarmup("Nothing Explorer - Rapid Alt+Left Back (x2)", () => MeasureCustomBackNav(exePath, sb));

        return new SuiteResults("Nothing OS File Explorer", launch, heavy10k, search25k, ramDelta, backNav);
    }

    private static double MeasureCustomResidentOpenFolder(string exePath, int hostPid, string folderPath, string expectedPrefix)
    {
        var sw = Stopwatch.StartNew();
        using var launcher = Process.Start(new ProcessStartInfo(exePath, $"\"{folderPath}\"") { UseShellExecute = false })!;

        var win = NativeInputAndAutomation.WaitForWindowByProcessId(hostPid, TimeSpan.FromSeconds(15))
            ?? throw new TimeoutException("NothingExplorer resident window did not appear.");

        NativeInputAndAutomation.WaitForPopulatedFileList(win, expectedPrefix, TimeSpan.FromSeconds(25));
        sw.Stop();

        // Close the opened tab (Ctrl+W) to keep the resident host clean for the next run
        var hwnd = new IntPtr(win.Current.NativeWindowHandle);
        NativeInputAndAutomation.SetForegroundWindow(hwnd);
        Thread.Sleep(40);
        NativeInputAndAutomation.SendChord(NativeInputAndAutomation.VK_CONTROL, 0x57); // Ctrl+W
        Thread.Sleep(220);
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double MeasureCustomSearch(string exePath, string deepFolder, string needleName)
    {
        using var proc = Process.Start(new ProcessStartInfo(exePath, $"\"{deepFolder}\"") { UseShellExecute = false })!;
        var win = NativeInputAndAutomation.WaitForWindowByProcessId(proc.Id, TimeSpan.FromSeconds(15))
            ?? throw new TimeoutException("NothingExplorer window did not appear.");

        NativeInputAndAutomation.WaitForPopulatedFileList(win, "Sector_", TimeSpan.FromSeconds(15));
        Thread.Sleep(250);

        var hwnd = new IntPtr(win.Current.NativeWindowHandle);
        NativeInputAndAutomation.SetForegroundWindow(hwnd);
        Thread.Sleep(100);

        var sw = Stopwatch.StartNew();
        NativeInputAndAutomation.SendChord(NativeInputAndAutomation.VK_CONTROL, NativeInputAndAutomation.VK_F);
        Thread.Sleep(80);
        NativeInputAndAutomation.TypeText(Path.GetFileNameWithoutExtension(needleName));
        NativeInputAndAutomation.SendKey(NativeInputAndAutomation.VK_RETURN);

        NativeInputAndAutomation.WaitForPopulatedFileList(win, "NOTHING_BENCH_NEEDLE", TimeSpan.FromSeconds(60));
        sw.Stop();

        KillProcessCleanly(proc);
        Thread.Sleep(400);
        return sw.Elapsed.TotalMilliseconds;
    }

    private static double MeasureCustomRamDelta(string exePath, BenchmarkSandbox sb)
    {
        using var proc = Process.Start(new ProcessStartInfo(exePath, $"\"{sb.StandardFolder}\"") { UseShellExecute = false })!;
        var win = NativeInputAndAutomation.WaitForWindowByProcessId(proc.Id, TimeSpan.FromSeconds(15))
            ?? throw new TimeoutException("NothingExplorer window did not appear.");
        NativeInputAndAutomation.WaitForPopulatedFileList(win, "std_doc", TimeSpan.FromSeconds(15));

        var hwnd = new IntPtr(win.Current.NativeWindowHandle);

        // Open 2 additional tabs for 3 folders total (Heavy 10K + NavLevel0)
        foreach (var (folder, marker) in new[]
        {
            (sb.Heavy10kFolder, "heavy_item"),
            (sb.NavLevel0, "nav0_item")
        })
        {
            NativeInputAndAutomation.SetForegroundWindow(hwnd);
            Thread.Sleep(80);
            NativeInputAndAutomation.SendChord(NativeInputAndAutomation.VK_CONTROL, NativeInputAndAutomation.VK_T);
            Thread.Sleep(180);
            NativeInputAndAutomation.SendChord(NativeInputAndAutomation.VK_MENU, NativeInputAndAutomation.VK_D);
            Thread.Sleep(100);
            NativeInputAndAutomation.TypeText(folder);
            NativeInputAndAutomation.SendKey(NativeInputAndAutomation.VK_RETURN);
            NativeInputAndAutomation.WaitForPopulatedFileList(win, marker, TimeSpan.FromSeconds(20));
        }

        Thread.Sleep(500);
        double ramMb = NativeInputAndAutomation.GetProcessWorkingSetMb(proc);

        KillProcessCleanly(proc);
        Thread.Sleep(400);
        return ramMb;
    }

    private static double MeasureCustomBackNav(string exePath, BenchmarkSandbox sb)
    {
        using var proc = Process.Start(new ProcessStartInfo(exePath, $"\"{sb.NavLevel0}\"") { UseShellExecute = false })!;
        var win = NativeInputAndAutomation.WaitForWindowByProcessId(proc.Id, TimeSpan.FromSeconds(15))
            ?? throw new TimeoutException("NothingExplorer window did not appear.");
        NativeInputAndAutomation.WaitForPopulatedFileList(win, "nav0_item", TimeSpan.FromSeconds(15));

        var hwnd = new IntPtr(win.Current.NativeWindowHandle);

        foreach (var (path, marker) in new[]
        {
            (sb.NavLevel1, "nav1_item"),
            (sb.NavLevel2, "nav2_item"),
            (sb.NavLevel3, "nav3_item")
        })
        {
            NativeInputAndAutomation.SetForegroundWindow(hwnd);
            Thread.Sleep(80);
            NativeInputAndAutomation.SendChord(NativeInputAndAutomation.VK_MENU, NativeInputAndAutomation.VK_D);
            Thread.Sleep(100);
            NativeInputAndAutomation.TypeText(path);
            NativeInputAndAutomation.SendKey(NativeInputAndAutomation.VK_RETURN);
            NativeInputAndAutomation.WaitForPopulatedFileList(win, marker, TimeSpan.FromSeconds(15));
        }

        Thread.Sleep(200);
        NativeInputAndAutomation.SetForegroundWindow(hwnd);

        var sw = Stopwatch.StartNew();
        NativeInputAndAutomation.SendChord(NativeInputAndAutomation.VK_MENU, NativeInputAndAutomation.VK_LEFT);
        NativeInputAndAutomation.WaitForPopulatedFileList(win, "nav2_item", TimeSpan.FromSeconds(15));

        NativeInputAndAutomation.SendChord(NativeInputAndAutomation.VK_MENU, NativeInputAndAutomation.VK_LEFT);
        NativeInputAndAutomation.WaitForPopulatedFileList(win, "nav1_item", TimeSpan.FromSeconds(15));
        sw.Stop();

        KillProcessCleanly(proc);
        Thread.Sleep(350);
        return sw.Elapsed.TotalMilliseconds;
    }

    // ==================== STATISTICAL RUNNER & SCORING ====================
    private static MetricStats MeasureWithWarmup(string label, Func<double> run)
    {
        Console.Write($"  [{label}] Warm-up... ");
        _ = run();
        Console.Write("Done. Measured: ");

        var samples = new double[MeasuredRuns];
        for (int i = 0; i < MeasuredRuns; i++)
        {
            samples[i] = run();
            Console.Write($"{samples[i]:0.0}  ");
        }

        var stats = MetricStats.FromSamples(samples);
        Console.WriteLine($"=> Median: {stats.Median:F1} | Avg: {stats.Average:F1}");
        return stats;
    }

    private static void KillProcessCleanly(Process proc)
    {
        try
        {
            if (!proc.HasExited)
            {
                proc.CloseMainWindow();
                if (!proc.WaitForExit(1000))
                {
                    proc.Kill();
                    proc.WaitForExit(2000);
                }
            }
        }
        catch { }
    }

    private static string BuildMarkdownReport(SuiteResults win, SuiteResults custom)
    {
        static double DeltaPct(double winVal, double customVal) => winVal > 0 ? ((winVal - customVal) / winVal) * 100.0 : 0;
        static double RelativeScore(double val, double best) => val > 0 ? Math.Clamp((best / val) * 100.0, 0, 100) : 100;

        double launchDelta = DeltaPct(win.LaunchMs.Median, custom.LaunchMs.Median);
        double heavyDelta = DeltaPct(win.Heavy10kMs.Median, custom.Heavy10kMs.Median);
        double searchDelta = DeltaPct(win.Search25kMs.Median, custom.Search25kMs.Median);
        double ramDelta = DeltaPct(win.RamDeltaMb.Median, custom.RamDeltaMb.Median);
        double navDelta = DeltaPct(win.BackNavMs.Median, custom.BackNavMs.Median);

        double bestLaunch = Math.Min(win.LaunchMs.Median, custom.LaunchMs.Median);
        double bestHeavy = Math.Min(win.Heavy10kMs.Median, custom.Heavy10kMs.Median);
        double bestSearch = Math.Min(win.Search25kMs.Median, custom.Search25kMs.Median);
        double bestRam = Math.Min(win.RamDeltaMb.Median, custom.RamDeltaMb.Median);
        double bestNav = Math.Min(win.BackNavMs.Median, custom.BackNavMs.Median);

        double winScore =
            0.30 * RelativeScore(win.LaunchMs.Median, bestLaunch) +
            0.25 * RelativeScore(win.Heavy10kMs.Median, bestHeavy) +
            0.20 * RelativeScore(win.Search25kMs.Median, bestSearch) +
            0.15 * RelativeScore(win.RamDeltaMb.Median, bestRam) +
            0.10 * RelativeScore(win.BackNavMs.Median, bestNav);

        double customScore =
            0.30 * RelativeScore(custom.LaunchMs.Median, bestLaunch) +
            0.25 * RelativeScore(custom.Heavy10kMs.Median, bestHeavy) +
            0.20 * RelativeScore(custom.Search25kMs.Median, bestSearch) +
            0.15 * RelativeScore(custom.RamDeltaMb.Median, bestRam) +
            0.10 * RelativeScore(custom.BackNavMs.Median, bestNav);

        var winner = customScore >= winScore ? "Nothing OS File Explorer" : "Windows File Explorer";
        var sb = new StringBuilder();
        sb.AppendLine("# Nothing OS File Explorer vs Windows File Explorer — Benchmark Report");
        sb.AppendLine();
        sb.AppendLine($"- **Date:** {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- **Machine:** {Environment.MachineName} ({Environment.ProcessorCount} logical cores, OS {Environment.OSVersion})");
        sb.AppendLine($"- **Methodology:** Windows UI Automation (True TTI), 1 Warm-up + {MeasuredRuns} Measured Runs, Isolated Execution");
        sb.AppendLine();
        sb.AppendLine("## Side-by-Side Comparison (Median & Average)");
        sb.AppendLine();
        sb.AppendLine("| Test Scenario | Windows Explorer (Median / Avg) | Nothing Explorer (Median / Avg) | Speedup / Savings % |");
        sb.AppendLine("| :--- | :---: | :---: | :---: |");
        sb.AppendLine($"| **1. Launch to Interactive** | {win.LaunchMs.Median:F1} ms / {win.LaunchMs.Average:F1} ms | {custom.LaunchMs.Median:F1} ms / {custom.LaunchMs.Average:F1} ms | **{FormatPct(launchDelta)}** |");
        sb.AppendLine($"| **2. Heavy 10,000-File Load** | {win.Heavy10kMs.Median:F1} ms / {win.Heavy10kMs.Average:F1} ms | {custom.Heavy10kMs.Median:F1} ms / {custom.Heavy10kMs.Average:F1} ms | **{FormatPct(heavyDelta)}** |");
        sb.AppendLine($"| **3. Deep Search (25,000 Files)** | {win.Search25kMs.Median:F1} ms / {win.Search25kMs.Average:F1} ms | {custom.Search25kMs.Median:F1} ms / {custom.Search25kMs.Average:F1} ms | **{FormatPct(searchDelta)}** |");
        sb.AppendLine($"| **4. RAM Footprint Delta (3 Tabs/Wins)** | {win.RamDeltaMb.Median:F1} MB / {win.RamDeltaMb.Average:F1} MB | {custom.RamDeltaMb.Median:F1} MB / {custom.RamDeltaMb.Average:F1} MB | **{FormatPct(ramDelta)}** |");
        sb.AppendLine($"| **5. Rapid Back Navigation (Alt+Left ×2)** | {win.BackNavMs.Median:F1} ms / {win.BackNavMs.Average:F1} ms | {custom.BackNavMs.Median:F1} ms / {custom.BackNavMs.Average:F1} ms | **{FormatPct(navDelta)}** |");
        sb.AppendLine();
        sb.AppendLine("## Overall Weighted Performance Score (0–100)");
        sb.AppendLine();
        sb.AppendLine("- **Weights:** 30% Launch · 25% 10K Load · 20% Deep Search · 15% RAM Efficiency · 10% Back Navigation");
        sb.AppendLine($"- **Windows File Explorer:** `{winScore:F1} / 100`");
        sb.AppendLine($"- **Nothing OS File Explorer:** `{customScore:F1} / 100`");
        sb.AppendLine();
        sb.AppendLine("## Final Verdict");
        sb.AppendLine();
        sb.AppendLine($"**Winner: {winner}** ({Math.Abs(customScore - winScore):F1} point lead overall).");
        return sb.ToString();
    }

    private static string FormatPct(double pct) => pct >= 0 ? $"+{pct:F1}% faster/leaner" : $"{pct:F1}%";
}
