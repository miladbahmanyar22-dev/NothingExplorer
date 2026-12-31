using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using NothingExplorer.Core.Interfaces;
using NothingExplorer.Core.Services;
using NothingExplorer.IO;
using NothingExplorer.Native;
using NothingExplorer.ViewModels;

namespace NothingExplorer;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;
    private SingleInstanceService? _singleInstance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        bool startInBackground = e.Args.Any(a => string.Equals(a, "--background", StringComparison.OrdinalIgnoreCase));
        int demoArgIndex = Array.FindIndex(e.Args, a => string.Equals(a, "--demo-capture", StringComparison.OrdinalIgnoreCase));
        string? demoOutputDir = demoArgIndex >= 0 && demoArgIndex + 1 < e.Args.Length ? e.Args[demoArgIndex + 1] : null;
        var initialPath = demoOutputDir is not null
            ? null
            : e.Args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));

        _singleInstance = new SingleInstanceService();
        if (demoOutputDir is null && !_singleInstance.TryAcquirePrimary())
        {
            // Forward requested path to the already-running resident instance in <15ms and exit cleanly.
            SingleInstanceService.TryForwardToPrimary(initialPath ?? FilePaneViewModel.ThisPcPath);
            Shutdown(0);
            return;
        }

        var services = new ServiceCollection();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();

        var themeService = _serviceProvider.GetRequiredService<IThemeService>();
        if (themeService.CurrentTheme == Core.Models.AppTheme.Light)
        {
            themeService.ApplyTheme(Core.Models.AppTheme.Light);
        }
        else
        {
            themeService.ApplyPersonalization();
        }

        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        var vm = _serviceProvider.GetRequiredService<MainWindowViewModel>();
        mainWindow.DataContext = vm;

        // Listen for instant NamedPipe IPC open requests from subsequent launches
        _singleInstance.PathReceived += (_, targetPath) =>
        {
            Dispatcher.InvokeAsync(async () =>
            {
                if (!mainWindow.IsVisible)
                {
                    mainWindow.Show();
                }

                if (mainWindow.WindowState == WindowState.Minimized)
                {
                    mainWindow.WindowState = WindowState.Normal;
                }

                mainWindow.Activate();
                var dest = string.IsNullOrWhiteSpace(targetPath) ? FilePaneViewModel.ThisPcPath : targetPath;
                await vm.OpenNewTabAsync(dest);
            });
        };
        _singleInstance.StartListening();

        // Start directory enumeration on background channel BEFORE window finishes first layout pass!
        var initTask = vm.InitializeAsync(initialPath);

        // Wire global Win+E hook to bring Nothing Explorer to foreground and open a fresh tab
        var defaultManager = _serviceProvider.GetRequiredService<IDefaultFileManagerService>();
        defaultManager.WinEPressed += (_, _) =>
        {
            Dispatcher.InvokeAsync(async () =>
            {
                if (!mainWindow.IsVisible)
                {
                    mainWindow.Show();
                }

                if (mainWindow.WindowState == WindowState.Minimized)
                {
                    mainWindow.WindowState = WindowState.Normal;
                }

                mainWindow.Activate();
                await vm.OpenNewTabAsync(FilePaneViewModel.ThisPcPath);
            });
        };

        if (!startInBackground)
        {
            mainWindow.Show();
        }

        await initTask;
        mainWindow.DismissStartupSplash(instant: startInBackground || demoOutputDir is not null);

        if (demoOutputDir is not null)
        {
            try
            {
                var iconProvider = _serviceProvider.GetRequiredService<IIconProviderService>();
                await Core.Helpers.DemoScreenshotCapture.RunAsync(mainWindow, vm, themeService, iconProvider, demoOutputDir);
            }
            catch (Exception ex)
            {
                System.IO.File.WriteAllText(System.IO.Path.Combine(demoOutputDir, "_demo_error.txt"), ex.ToString());
            }
            finally
            {
                Shutdown(0);
            }
        }
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IThemeService, ThemeService>();
        services.AddSingleton<IIconProviderService, IconProviderService>();
        services.AddSingleton<IFileSystemEnumerator, AsyncFileSystemEnumerator>();
        services.AddSingleton<IFastSearchService, DualEngineSearchService>();
        services.AddSingleton<IIconService, ShellIconService>();
        services.AddSingleton<IShellService, ShellService>();
        services.AddSingleton<IShellContextMenuService, ShellContextMenuService>();
        services.AddSingleton<IFileOperationsService, FileOperationsService>();
        services.AddSingleton<IFolderSizeCalculator, FolderSizeCalculator>();
        services.AddSingleton<TransferQueueService>();
        services.AddSingleton<SystemTelemetryService>();
        services.AddSingleton<IDefaultFileManagerService, DefaultFileManagerService>();

        services.AddSingleton<QuickLookViewModel>();
        services.AddSingleton<BatchRenameViewModel>();
        services.AddSingleton<FolderCustomizeViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        services.AddSingleton<MainWindow>();
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        _serviceProvider?.Dispose();
        base.OnExit(e);
    }
}
