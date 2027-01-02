using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using OscarWatch.Core.Dxcc;
using OscarWatch.Core.Logbook;
using OscarWatch.Core.Net;
using OscarWatch.Core.Orbit;
using OscarWatch.Core.Services;
using OscarWatch.Core.Sstv;
using OscarWatch.Orbit;
using OscarWatch.Core.Models;
using OscarWatch.ViewModels;
using OscarWatch.Cloudlog;
using OscarWatch.Core.Recording;
using OscarWatch.Recording;
using OscarWatch.Gps;
using OscarWatch.Rig;
using OscarWatch.Rotator;
using OscarWatch.SatelliteLink;
using OscarWatch.DxKeeper;
using OscarWatch.N3fjp;
using OscarWatch.Wsjtx;
using OscarWatch.Services;
using OscarWatch.Speech;
using OscarWatch.Theme;
using OscarWatch.Diagnostics;
using OscarWatch.Localization;
using OscarWatch.Ft4;
using OscarWatch.Views;
using Serilog;

namespace OscarWatch;

public partial class App : Application
{
    public static Window? MainWindow { get; private set; }
    public static IServiceProvider Services { get; private set; } = null!;

    private static int _desktopShutdownHandlersRan;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISettingsService>(_ => new SettingsService(AppLaunch.LiveSettingsPath));
        services.AddSingleton<ISettingsProfileService>(sp =>
            new SettingsProfileService(
                sp.GetRequiredService<ISettingsService>(),
                AppLaunch.CreateHostOptions()));
        services.AddSingleton<ITleService>(sp =>
            new TleService(sp.GetRequiredService<ISettingsService>()));
        services.AddSingleton<ISpeechService, PlatformSpeechService>();
        services.AddSingleton<IAlertSoundService>(sp =>
            new PlatformAlertSoundService(sp.GetRequiredService<FfmpegLocator>()));
        services.AddSingleton<ScheduledPassReminder>();
        services.AddSingleton<FfmpegLocator>();
        services.AddSingleton(sp => new FfmpegMp3Converter(locator: sp.GetRequiredService<FfmpegLocator>()));
        services.AddSingleton(sp => new PortAudioRecordingService(
            sp.GetRequiredService<FfmpegLocator>(),
            sp.GetRequiredService<FfmpegMp3Converter>()));
        services.AddSingleton<IAudioRecordingService>(sp => sp.GetRequiredService<PortAudioRecordingService>());
        services.AddSingleton<IRecordingTaskScheduler, LoggingRecordingTaskScheduler>();
        services.AddSingleton<RisingPassAnnouncer>();
        services.AddSingleton<PassRecordingCoordinator>();
        services.AddSingleton<IRotatorController, RotatorController>();
        services.AddSingleton<IDopplerPassLogger, DopplerPassLogger>();
        services.AddSingleton<IRigController>(sp => new RigController(
            propagator: sp.GetRequiredService<IOrbitPropagator>(),
            settingsService: sp.GetRequiredService<ISettingsService>(),
            dopplerPassLogger: sp.GetRequiredService<IDopplerPassLogger>()));
        services.AddSingleton<IGpsService, GpsService>();
        services.AddSingleton<ICloudlogRadioSyncService, CloudlogRadioSyncService>();
        services.AddSingleton<ISatelliteLinkBroadcastService, SatelliteLinkBroadcastService>();
        services.AddSingleton<IRemoteVoiceService>(sp =>
        {
            var settings = sp.GetRequiredService<ISettingsService>();
            return new OscarWatch.RemoteLink.RemoteVoiceService(
                settings,
                sp.GetRequiredService<IRigController>(),
                OscarWatch.Hardware.PttSessionMarker.ForRemoteVoice(settings.SettingsPath));
        });
        services.AddSingleton<IRemoteLinkService>(sp =>
        {
            OscarWatch.RemoteLink.RemoteLinkService? remote = null;
            remote = new OscarWatch.RemoteLink.RemoteLinkService(
                () => new OscarWatch.RemoteLink.RemoteFt4Console(
                    sp.GetRequiredService<Ft4ViewModel>(),
                    sp.GetRequiredService<LiveTrackerSnapshotProvider>(),
                    sp.GetRequiredService<ILiveTrackingService>(),
                    sp.GetRequiredService<FrequencyOverlayViewModel>(),
                    () => remote?.StationSelector),
                sp.GetRequiredService<ISettingsService>(),
                () => new OscarWatch.RemoteLink.RemoteTerminalConsole(
                    sp.GetRequiredService<ISettingsService>(),
                    sp.GetRequiredService<ILiveTrackerSnapshotProvider>(),
                    sp.GetRequiredService<FrequencyOverlayViewModel>(),
                    sp.GetRequiredService<OscarWatch.Terminal.TerminalService>()),
                cwFactory: () => new OscarWatch.RemoteLink.RemoteCwConsole(
                    sp.GetRequiredService<CwViewModel>(),
                    sp.GetRequiredService<CwKeyerPanelViewModel>(),
                    sp.GetRequiredService<OscarWatch.Cw.CwReceiverService>(),
                    sp.GetRequiredService<OscarWatch.Services.QsoLogbookEntryBridge>()),
                voiceFactory: () => (OscarWatch.RemoteLink.IRemoteVoiceConsole)sp.GetRequiredService<IRemoteVoiceService>());
            return remote;
        });
        services.AddSingleton<IWsjtxUdpSender, UdpWsjtxSender>();
        services.AddSingleton<IWsjtxUdpBroadcastService, WsjtxUdpBroadcastService>();
        services.AddSingleton<IDxKeeperTcpClient, DxKeeperTcpClient>();
        services.AddSingleton<IDxKeeperForwardService, DxKeeperForwardService>();
        services.AddSingleton<IN3fjpTcpClient, N3fjpTcpClient>();
        services.AddSingleton<IN3fjpForwardService, N3fjpForwardService>();
        services.AddSingleton<ICloudlogLookupService, CloudlogLookupService>();
        services.AddSingleton<IQrzCallbookService, QrzCallbookService>();
        services.AddSingleton<IHamQthCallbookService, HamQthCallbookService>();
        services.AddSingleton<CloudlogQsoClient>();
        services.AddSingleton<ICloudlogQsoUploadService, CloudlogQsoUploadService>();
        var bundledDb = Path.Combine(AppContext.BaseDirectory, "Assets", "satellite_database.json");
        services.AddSingleton<ISatelliteDatabaseService>(_ =>
            new SatelliteDatabaseService(bundledDb));
        services.AddSingleton<ISatelliteDatabaseEditor>(sp =>
            new SatelliteDatabaseEditor(
                sp.GetRequiredService<ISatelliteDatabaseService>(),
                bundledDb));
        services.AddSingleton<ISatelliteDatabaseSyncService, SatelliteDatabaseSyncService>();
        services.AddSingleton<IGitHubReleaseService, GitHubReleaseService>();
        services.AddSingleton<IHamsAtRovesService, HamsAtRovesService>();
        services.AddSingleton<ISatelliteStatusReportService, SatelliteStatusReportService>();
        services.AddSingleton<ISatelliteSpotService, SatelliteSpotService>();
        services.AddSingleton<ILocalizationService>(LocalizationService.Instance);
        services.AddSingleton<LiveTrackerSnapshotProvider>();
        services.AddSingleton<ILiveTrackerSnapshotProvider>(sp => sp.GetRequiredService<LiveTrackerSnapshotProvider>());
        services.AddSingleton<IQsoLogbookRepository, QsoLogbookRepository>();
        services.AddSingleton<IActiveLogbookService, ActiveLogbookService>();
        services.AddSingleton<ActivationDirectoryService>();
        services.AddSingleton<IDxccLookupService, DxccLookupService>();
        services.AddSingleton<DxStationOverlayViewModel>();
        services.AddSingleton<ITrackingDiagnostics, SerilogTrackingDiagnostics>();
        services.AddSingleton<TrackingOrchestrator>();
        services.AddSingleton<LiveTrackingService>(sp => new LiveTrackingService(
            sp.GetRequiredService<TrackingOrchestrator>(),
            sp.GetRequiredService<IGpsService>()));
        services.AddSingleton<ILiveTrackingService>(sp => sp.GetRequiredService<LiveTrackingService>());
        services.AddOscarWatchOrbit();
        services.AddSingleton<ISolarFluxService>(sp =>
            new NoaaSolarFluxService(sp.GetRequiredService<ISettingsService>()));
        services.AddSingleton(sp => new MoonPanelViewModel(
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<ILiveTrackingService>(),
            LocalizationService.Instance,
            sp.GetRequiredService<ISolarFluxService>()));
        services.AddSingleton(sp => new FrequencyOverlayViewModel(
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<ISatelliteDatabaseService>(),
            LocalizationService.Instance,
            sp.GetRequiredService<OscarWatch.Core.Orbit.IOrbitPropagator>(),
            sp.GetRequiredService<MoonPanelViewModel>()));
        services.AddSingleton<OscarWatch.Services.DualRadioLegSwapState>();
        services.AddSingleton<MainViewModel>();
        services.AddTransient<SettingsViewModel>();
        services.AddTransient(sp => new SetupWizardViewModel(
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<SettingsViewModel>(),
            sp.GetRequiredService<ILocalizationService>()));
        services.AddTransient<SatellitePickerViewModel>();
        services.AddTransient<PassPlanningViewModel>();
        services.AddTransient<EmePlannerViewModel>();
        services.AddTransient<MutualPassViewModel>();
        services.AddTransient<MutualPassVisualizerViewModel>();
        services.AddTransient<PassVisualizerViewModel>();
        services.AddTransient<PassRadarGalleryViewModel>();
        services.AddTransient<DopplerPassInsightsViewModel>();
        services.AddTransient<SunlightPredictionViewModel>();
        services.AddTransient<SatelliteDatabaseEditorViewModel>();
        services.AddTransient<RotatorManualViewModel>();
        services.AddSingleton(OscarWatch.Hardware.HandshakePortPool.Shared);
        services.AddSingleton<OscarWatch.Hardware.CwKeyerService>();
        services.AddSingleton<CwKeyerPanelViewModel>();
        services.AddTransient<QsoLogbookViewModel>();
        services.AddTransient<CreateLogbookViewModel>();
        services.AddTransient<LogbookSettingsViewModel>();
        services.AddTransient<OscarWatch.Recording.PassRecordingPlaybackService>();
        services.AddTransient<PassRecordingPlayerViewModel>();
        services.AddSingleton<LiveQsoLogger>();
        services.AddSingleton<Ft4ModemService>();
        services.AddSingleton(sp =>
        {
            var settingsPath = sp.GetRequiredService<ISettingsService>().SettingsPath;
            return new OscarWatch.Hardware.PttCrashRecovery(
                sp.GetRequiredService<IRigController>(),
                OscarWatch.Hardware.PttSessionMarker.ForTerminal(settingsPath),
                OscarWatch.Hardware.PttSessionMarker.ForFrequencyPanel(settingsPath),
                OscarWatch.Hardware.PttSessionMarker.ForSstv(settingsPath),
                OscarWatch.Hardware.PttSessionMarker.ForRemoteVoice(settingsPath));
        });
        services.AddSingleton(sp => new OscarWatch.Terminal.TerminalService(
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<LiveQsoLogger>(),
            sp.GetRequiredService<IOrbitPropagator>(),
            sp.GetRequiredService<ILiveTrackingService>(),
            gps: sp.GetRequiredService<IGpsService>(),
            rig: sp.GetRequiredService<IRigController>()));
        services.AddSingleton<Ft4ViewModel>();
        services.AddSingleton<ISstvPictureShareService, SstvPictureShareService>();
        services.AddSingleton(CreateSstvPictureUploader);
        services.AddSingleton<OscarWatch.Sstv.SstvAudioService>();
        services.AddSingleton<OscarWatch.Sstv.SstvReceiverService>();
        services.AddSingleton<OscarWatch.Ssdv.SsdvAudioService>();
        services.AddSingleton<OscarWatch.Ssdv.SsdvReceiverService>();
        services.AddSingleton<IKeepAwake, KeepAwakeService>();
        services.AddSingleton<OscarWatch.Sstv.SstvTxEnvironment>();
        services.AddSingleton<SstvViewModel>();
        services.AddSingleton<SsdvViewModel>();
        services.AddSingleton<OscarWatch.Services.QsoLogbookEntryBridge>();
        services.AddSingleton<OscarWatch.Cw.CwAudioService>();
        services.AddSingleton<OscarWatch.Cw.CwReceiverService>();
        services.AddSingleton<OscarWatch.Cw.ICwProbeReceiver>(sp => sp.GetRequiredService<OscarWatch.Cw.CwReceiverService>());
        services.AddSingleton<OscarWatch.Cw.CwUplinkAlignService>();
        services.AddSingleton<CwViewModel>();
        services.AddSingleton<TerminalViewModel>();
        services.AddTransient<TerminalSettingsViewModel>();

        Services = services.BuildServiceProvider();

        var settingsService = Services.GetRequiredService<ISettingsService>();
        settingsService.Load();
        var profiles = Services.GetRequiredService<ISettingsProfileService>();
        profiles.EnsureInitialized();
        if (!string.IsNullOrWhiteSpace(AppLaunch.SwitchToProfileAfterStart))
        {
            var requested = AppLaunch.SwitchToProfileAfterStart;
            var match = profiles.Profiles.FirstOrDefault(p =>
                    string.Equals(p.Id, requested, StringComparison.OrdinalIgnoreCase))
                ?? profiles.Profiles.FirstOrDefault(p =>
                    string.Equals(p.Name, requested, StringComparison.OrdinalIgnoreCase));
            if (match is not null && match.Id != profiles.ActiveProfileId)
                Task.Run(() => profiles.SwitchAsync(match.Id)).GetAwaiter().GetResult();
            else if (match is null)
            {
                SecondInstanceNotifier.Show(
                    LocalizationService.Instance.Get("App.Title"),
                    LocalizationService.Instance.Get("Profiles.Error.LaunchNotFound", requested));
            }
        }

        AppLaunch.ClaimActiveProfile(profiles.ActiveProfileId);

        Services.GetRequiredService<SstvPictureUploader>().Start();
        Services.GetRequiredService<OscarWatch.Hardware.PttCrashRecovery>().Start();

        LocalizationCulture.ApplyFromSettings(settingsService);
        AppThemeManager.Apply(AppThemeManager.ReadPreferenceFromDisk());
        UiScaleManager.Install();
        AccessibilityThemeResources.Install();

        AppLogging.RegisterAvaloniaHandlers();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Log.Information("OscarWatch {Version} starting", AppVersionHelper.GetDisplayVersionText());

            var startupStopwatch = Stopwatch.StartNew();
            var mainVm = Services.GetRequiredService<MainViewModel>();
            Services.GetRequiredService<OscarWatch.Services.QsoLogbookEntryBridge>().OpenLogbookRequested +=
                (_, _) => mainVm.OpenQsoLogbookCommand.Execute(null);
            MainWindow = new MainWindow { DataContext = mainVm };
            MainWindowBounds.Apply(MainWindow, settingsService.Current);
            UiScaleManager.ApplyToWindow(MainWindow);
            desktop.MainWindow = MainWindow;
            desktop.ShutdownRequested += OnDesktopShutdownRequested;
            Log.Information("Main window created in {ElapsedMs} ms", startupStopwatch.ElapsedMilliseconds);

            if (!AppLaunch.IsSidecar)
                AppSingleInstance.StartActivationListener(ActivateMainWindow);

            desktop.Exit += OnDesktopExit;
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static SstvPictureUploader CreateSstvPictureUploader(IServiceProvider sp)
    {
        var settings = sp.GetRequiredService<ISettingsService>();
        var live = sp.GetRequiredService<ILiveTrackingService>();
        var uploader = new SstvPictureUploader(
            sp.GetRequiredService<ISstvPictureShareService>(),
            () => settings.Current.SatelliteStatus,
            () => settings.Current.Sstv.SharePicturesWithOscarWatch,
            norad => live.GetLiveNowSnapshot()
                .FirstOrDefault(s => string.Equals(s.NoradId, norad, StringComparison.Ordinal))?
                .LookAngles?.ElevationDeg,
            $"OscarWatch-Tracker/{OscarWatchHttpClients.GetProductVersion()}");
        uploader.Diagnostic += (message, ex) =>
        {
            if (ex is null)
                Log.Information("{Message}", message);
            else
                Log.Warning(ex, "{Message}", message);
        };
        return uploader;
    }

    private void OnMacAboutClick(object? sender, EventArgs e)
    {
        if (MainWindow?.DataContext is MainViewModel vm && vm.OpenAboutCommand.CanExecute(null))
            vm.OpenAboutCommand.Execute(null);
    }

    private void OnMacSettingsClick(object? sender, EventArgs e)
    {
        if (MainWindow?.DataContext is MainViewModel vm && vm.OpenSettingsCommand.CanExecute(null))
            vm.OpenSettingsCommand.Execute(null);
    }

    private static void OnDesktopExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        try
        {
            SstvViewModel.ReleaseActiveBitmapsOnUiThread();
            SsdvViewModel.ReleaseActiveBitmapsOnUiThread();
            OscarWatchHttpClients.DisposeSharedHandler();
            DisposeServices();
        }
        finally
        {
            AppShutdownWatchdog.Cancel();
        }
    }

    /// <summary>
    /// TerminalService only supports async dispose. The synchronous container dispose throws on it
    /// and then skips every service registered after it.
    /// </summary>
    private static void DisposeServices()
    {
        if (Services is not IAsyncDisposable asyncServices)
        {
            (Services as IDisposable)?.Dispose();
            return;
        }

        try
        {
            // Off the UI thread: DisposeAsync must not resume on the dispatcher this call is blocking.
            Task.Run(() => asyncServices.DisposeAsync().AsTask()).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Shutdown dispose failed");
        }
    }

    internal static void ActivateMainWindowFromOtherInstance() => ActivateMainWindow();

    private static void ActivateMainWindow()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (MainWindow is null)
                return;

            if (MainWindow.WindowState == WindowState.Minimized)
                MainWindow.WindowState = WindowState.Normal;

            MainWindow.Show();
            MainWindow.Activate();
        });
    }

    private static void OnDesktopShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        AppShutdownWatchdog.Start();
        if (Interlocked.CompareExchange(ref _desktopShutdownHandlersRan, 1, 0) != 0)
            return;

        try
        {
            Services.GetService<MainViewModel>()?.DisconnectHardwareForShutdown();
            WaitForShutdownTask(
                Services.GetService<ISatelliteLinkBroadcastService>()?.StopAsync(),
                "Satellite Link");
            WaitForShutdownTask(
                Services.GetService<IRemoteLinkService>()?.StopAsync(),
                "Remote Link");
            try { Services.GetService<IRemoteVoiceService>()?.Halt(); }
            catch (Exception ex) { Log.Debug(ex, "Remote voice halt during shutdown failed"); }
            WaitForShutdownTask(
                Services.GetService<IWsjtxUdpBroadcastService>()?.StopAsync(),
                "WSJT-X UDP");
            WaitForShutdownTask(
                Services.GetService<IDxKeeperForwardService>()?.StopAsync(),
                "DXKeeper");
            WaitForShutdownTask(
                Services.GetService<IN3fjpForwardService>()?.StopAsync(),
                "N3FJP");

            // Flush pending settings save on shutdown
            var settings = Services.GetService<ISettingsService>();
            WaitForShutdownTask(settings?.FlushAsync(), "settings");
        }
        catch (ObjectDisposedException ex)
        {
            Log.Warning(ex, "Desktop shutdown skipped; service provider already disposed");
        }
    }

    private static void WaitForShutdownTask(Task? task, string operation)
    {
        if (task is null)
            return;

        try
        {
            if (!task.Wait(TimeSpan.FromSeconds(5)))
                Log.Warning("{Operation} shutdown timed out after 5 seconds; continuing application exit", operation);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "{Operation} shutdown failed; continuing application exit", operation);
        }
    }
}
