using System.IO;

namespace ExplorerBenchmark;

public sealed class BenchmarkSandbox : IDisposable
{
    public string RootPath { get; }
    public string StandardFolder { get; }
    public string Heavy10kFolder { get; }
    public string DeepSearchFolder { get; }
    public string NavLevel0 { get; }
    public string NavLevel1 { get; }
    public string NavLevel2 { get; }
    public string NavLevel3 { get; }
    public string SearchNeedleName => "NOTHING_BENCH_NEEDLE_7749.txt";

    private BenchmarkSandbox(string root)
    {
        RootPath = root;
        StandardFolder = Path.Combine(root, "01_Standard_40");
        Heavy10kFolder = Path.Combine(root, "02_Heavy_10000");
        DeepSearchFolder = Path.Combine(root, "03_DeepSearch_25000");
        NavLevel0 = Path.Combine(root, "04_Nav_Root");
        NavLevel1 = Path.Combine(NavLevel0, "Level_1_Alpha");
        NavLevel2 = Path.Combine(NavLevel1, "Level_2_Beta");
        NavLevel3 = Path.Combine(NavLevel2, "Level_3_Gamma");
    }

    public static BenchmarkSandbox Create()
    {
        var root = Path.Combine(Path.GetTempPath(), "FileExplorer_BenchSandbox");
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        Directory.CreateDirectory(root);
        var sandbox = new BenchmarkSandbox(root);

        Console.WriteLine($"[Sandbox] Generating test datasets in {root}...");

        // 1. Standard folder (40 mixed files)
        Directory.CreateDirectory(sandbox.StandardFolder);
        GenerateMixedFiles(sandbox.StandardFolder, 40, "std_doc");

        // 2. Heavy 10,000-file folder
        Console.WriteLine("[Sandbox] Creating 10,000 mixed files...");
        Directory.CreateDirectory(sandbox.Heavy10kFolder);
        GenerateMixedFiles(sandbox.Heavy10kFolder, 10_000, "heavy_item");

        // 3. Deep Search Tree: 250 nested folders containing 25,000 files total + 1 unique needle buried deep
        Console.WriteLine("[Sandbox] Creating 250 nested folders with 25,000 files...");
        Directory.CreateDirectory(sandbox.DeepSearchFolder);
        var subDirs = new string[250];
        for (int i = 0; i < 250; i++)
        {
            var branch = Path.Combine(sandbox.DeepSearchFolder, $"Sector_{i / 25:D2}", $"Node_{i:D3}");
            Directory.CreateDirectory(branch);
            subDirs[i] = branch;
        }

        Parallel.For(0, 250, i =>
        {
            GenerateMixedFiles(subDirs[i], 100, $"n{i:D3}_f");
        });

        var needlePath = Path.Combine(subDirs[187], sandbox.SearchNeedleName);
        File.WriteAllText(needlePath, "Nothing OS Benchmark Target Payload 7749");

        // 4. Rapid Navigation 4-level tree
        foreach (var (dir, prefix) in new[]
        {
            (sandbox.NavLevel0, "nav0_item"),
            (sandbox.NavLevel1, "nav1_item"),
            (sandbox.NavLevel2, "nav2_item"),
            (sandbox.NavLevel3, "nav3_item")
        })
        {
            Directory.CreateDirectory(dir);
            GenerateMixedFiles(dir, 25, prefix);
        }

        Console.WriteLine("[Sandbox] Dataset generation complete.\n");
        return sandbox;
    }

    private static void GenerateMixedFiles(string folder, int count, string prefix)
    {
        string[] exts = [".txt", ".json", ".cs", ".jpg", ".pdf"];
        byte[] samplePayload = "Benchmark sample content."u8.ToArray();

        for (int i = 0; i < count; i++)
        {
            var ext = exts[i % exts.Length];
            var path = Path.Combine(folder, $"{prefix}_{i:D5}{ext}");
            using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 64);
            fs.Write(samplePayload);
        }
    }

    public void Dispose()
    {
        Console.WriteLine($"[Sandbox] Cleaning up {RootPath}...");
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(RootPath))
                {
                    Directory.Delete(RootPath, recursive: true);
                }
                return;
            }
            catch
            {
                Thread.Sleep(400);
            }
        }
    }
}
