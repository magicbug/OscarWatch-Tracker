using Avalonia;
using OscarWatch.Diagnostics;
using OscarWatch.Localization;
using OscarWatch.Services;
using Serilog;

namespace OscarWatch;

internal class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        AppLaunch.Configure(args);
        LocalizationCulture.Apply(LocalizationCulture.ReadUiLanguageFromFile(AppLaunch.StartupSettingsPath));
        AppLogging.Configure();
        AppLogging.RegisterGlobalHandlers();
        Log.Information("OscarWatch process started; PID={ProcessId}", Environment.ProcessId);

        IDisposable? singleInstance = null;
        if (!AppLaunch.TryEnter(out singleInstance))
        {
            AppLogging.Shutdown();
            return;
        }

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Application terminated unexpectedly");
            AppLogging.FlushFatal();
            throw;
        }
        finally
        {
            singleInstance?.Dispose();
            AppLaunch.Release();
            AppLogging.Shutdown();
            AppRestart.StartRequestedProcess();
        }
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
    {
        var uiLanguage = LocalizationCulture.ReadUiLanguageFromFile(AppLaunch.StartupSettingsPath);
        return AppFontConfiguration.Configure(
                AppBuilder.Configure<App>()
                    .UsePlatformDetect()
                    .WithInterFont(),
                uiLanguage)
            .LogToTrace();
    }
}
