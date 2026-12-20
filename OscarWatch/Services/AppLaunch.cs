using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Localization;
using Serilog;

namespace OscarWatch.Services;

/// <summary>Command-line launch, including a second window bound to one settings profile.</summary>
internal static class AppLaunch
{
    private const string ActivateMessage = "activate";

    public static string[] Args { get; private set; } = [];
    public static string? RequestedProfile { get; private set; }
    public static bool AllowMultiple { get; private set; }
    public static bool IsSidecar { get; private set; }
    public static string DataDirectory { get; } = SettingsProfileLaunch.DefaultDataDirectory;
    public static string LiveSettingsPath { get; private set; } = SettingsProfileLaunch.DefaultSettingsPath;
    public static string StartupSettingsPath { get; private set; } = SettingsProfileLaunch.DefaultSettingsPath;
    public static string? BoundProfileId { get; private set; }
    public static string? BoundProfileName { get; private set; }
    public static string? SwitchToProfileAfterStart { get; private set; }

    private static Mutex? _profileMutex;
    private static string? _heldProfileId;
    private static CancellationTokenSource? _profilePipeCts;

    public static void Configure(string[] args)
    {
        Args = args;
        AllowMultiple = args.Any(a => string.Equals(a, "--allow-multiple", StringComparison.OrdinalIgnoreCase));
        RequestedProfile = ReadProfileArgument(args);
        LiveSettingsPath = SettingsProfileLaunch.DefaultSettingsPath;
        StartupSettingsPath = LiveSettingsPath;
        IsSidecar = false;
        BoundProfileId = null;
        BoundProfileName = null;
        SwitchToProfileAfterStart = null;
    }

    public static string? ReadProfileArgument(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.StartsWith("--profile=", StringComparison.OrdinalIgnoreCase))
                return arg["--profile=".Length..].Trim().Trim('"');

            if (string.Equals(arg, "--profile", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                return args[i + 1].Trim().Trim('"');
        }

        return null;
    }

    /// <summary>
    /// Decides whether this process is the main window or a second profile window.
    /// Returns false when the process should exit.
    /// </summary>
    public static bool TryEnter(out IDisposable? primaryHolder)
    {
        primaryHolder = null;

        if (string.IsNullOrWhiteSpace(RequestedProfile))
        {
            if (!AllowMultiple && !AppSingleInstance.TryBecomePrimaryInstance(out primaryHolder))
            {
                if (AppSingleInstance.NotifyPrimaryInstance())
                    Log.Information("Another OscarWatch instance is already running; activated existing window.");
                else
                {
                    Log.Warning("Another OscarWatch instance appears to be running but could not be activated.");
                    var localization = LocalizationService.Instance;
                    SecondInstanceNotifier.Show(
                        localization.Get("App.AlreadyRunningTitle"),
                        localization.Get("App.AlreadyRunningMessage"));
                }

                return false;
            }

            return true;
        }

        if (!SettingsProfileLaunch.TryResolve(DataDirectory, RequestedProfile, out var entry, out var snapshotPath))
        {
            if (!AppSingleInstance.IsPrimaryInstanceRunning())
            {
                // First launch, or profiles not created yet. Start normally and switch after init.
                if (!AllowMultiple && !AppSingleInstance.TryBecomePrimaryInstance(out primaryHolder))
                    return FailAlreadyRunning();

                SwitchToProfileAfterStart = RequestedProfile;
                return true;
            }

            var missing = LocalizationService.Instance;
            SecondInstanceNotifier.Show(
                missing.Get("App.Title"),
                missing.Get("Profiles.Error.LaunchNotFound", RequestedProfile));
            return false;
        }

        if (IsProfileOpen(entry.Id))
        {
            if (NotifyProfileInstance(entry.Id))
                Log.Information("Profile {Profile} is already open; activated that window.", entry.Name);
            else
            {
                var localization = LocalizationService.Instance;
                SecondInstanceNotifier.Show(
                    localization.Get("App.Title"),
                    localization.Get("Profiles.Error.InUse"));
            }

            return false;
        }

        if (!AppSingleInstance.IsPrimaryInstanceRunning())
        {
            if (!AllowMultiple && !AppSingleInstance.TryBecomePrimaryInstance(out primaryHolder))
                return FailAlreadyRunning();

            SwitchToProfileAfterStart = entry.Id;
            StartupSettingsPath = snapshotPath;
            return true;
        }

        IsSidecar = true;
        BoundProfileId = entry.Id;
        BoundProfileName = entry.Name;
        var workingDirectory = Path.Combine(DataDirectory, "instances", entry.Id);
        Directory.CreateDirectory(workingDirectory);
        LiveSettingsPath = Path.Combine(workingDirectory, "settings.json");
        File.Copy(snapshotPath, LiveSettingsPath, overwrite: true);
        StartupSettingsPath = LiveSettingsPath;
        if (!TryHoldProfile(entry.Id))
        {
            NotifyProfileInstance(entry.Id);
            return false;
        }

        Log.Information("Starting a second OscarWatch window for profile {Profile}", entry.Name);
        return true;
    }

    public static void ClaimActiveProfile(string profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId))
            return;

        if (string.Equals(_heldProfileId, profileId, StringComparison.Ordinal))
            return;

        ReleaseHeldProfile();
        TryHoldProfile(profileId);
        StartProfileActivationListener(profileId);
    }

    public static bool IsProfileOpenElsewhere(string profileId) =>
        !string.Equals(_heldProfileId, profileId, StringComparison.Ordinal) && IsProfileOpen(profileId);

    public static bool IsProfileOpen(string profileId)
    {
        try
        {
            if (!Mutex.TryOpenExisting(ProfileMutexName(profileId), out var mutex))
                return false;

            mutex.Dispose();
            return true;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
    }

    public static void OpenProfileWindow(string profileName)
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(exe))
            return;

        Process.Start(new ProcessStartInfo(exe)
        {
            UseShellExecute = true,
            Arguments = "--profile \"" + profileName.Replace("\"", "") + "\""
        });
    }

    public static IEnumerable<string> RestartArguments()
    {
        if (IsSidecar && !string.IsNullOrWhiteSpace(BoundProfileName))
        {
            yield return "--profile";
            yield return BoundProfileName;
            yield break;
        }

        if (!string.IsNullOrWhiteSpace(RequestedProfile))
        {
            yield return "--profile";
            yield return RequestedProfile;
        }

        if (AllowMultiple)
            yield return "--allow-multiple";
    }

    public static void Release()
    {
        ReleaseHeldProfile();
        _profilePipeCts?.Cancel();
        _profilePipeCts?.Dispose();
        _profilePipeCts = null;
    }

    public static SettingsProfileHostOptions CreateHostOptions() =>
        new()
        {
            DataDirectory = DataDirectory,
            Sidecar = IsSidecar,
            BoundProfileId = BoundProfileId,
            IsProfileOpenElsewhere = IsProfileOpenElsewhere
        };

    private static bool FailAlreadyRunning()
    {
        if (AppSingleInstance.NotifyPrimaryInstance())
            Log.Information("Another OscarWatch instance is already running; activated existing window.");
        else
        {
            var localization = LocalizationService.Instance;
            SecondInstanceNotifier.Show(
                localization.Get("App.AlreadyRunningTitle"),
                localization.Get("App.AlreadyRunningMessage"));
        }

        return false;
    }

    private static bool TryHoldProfile(string profileId)
    {
        try
        {
            var mutex = new Mutex(initiallyOwned: true, ProfileMutexName(profileId), out var createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                return false;
            }

            _profileMutex = mutex;
            _heldProfileId = profileId;
            return true;
        }
        catch (AbandonedMutexException ex)
        {
            _profileMutex = ex.Mutex ?? new Mutex(initiallyOwned: true, ProfileMutexName(profileId));
            _heldProfileId = profileId;
            return true;
        }
    }

    private static void ReleaseHeldProfile()
    {
        if (_profileMutex is null)
            return;

        try
        {
            _profileMutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
        }

        _profileMutex.Dispose();
        _profileMutex = null;
        _heldProfileId = null;
    }

    private static void StartProfileActivationListener(string profileId)
    {
        _profilePipeCts?.Cancel();
        _profilePipeCts?.Dispose();
        _profilePipeCts = new CancellationTokenSource();
        var token = _profilePipeCts.Token;
        var pipeName = ProfilePipeName(profileId);
        _ = Task.Run(() => RunProfileActivationServerAsync(pipeName, token));
    }

    private static bool NotifyProfileInstance(string profileId)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", ProfilePipeName(profileId), PipeDirection.Out, PipeOptions.None);
                client.Connect(1500);
                var bytes = Encoding.UTF8.GetBytes(ActivateMessage);
                client.Write(bytes);
                client.Flush();
                return true;
            }
            catch (TimeoutException)
            {
            }
            catch (IOException)
            {
            }

            Thread.Sleep(200);
        }

        return false;
    }

    private static async Task RunProfileActivationServerAsync(string pipeName, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var server = new NamedPipeServerStream(
                pipeName,
                PipeDirection.In,
                maxNumberOfServerInstances: 1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous);

            try
            {
                await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                var buffer = new byte[ActivateMessage.Length];
                var read = 0;
                while (read < buffer.Length && server.CanRead)
                {
                    var chunk = await server.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false);
                    if (chunk == 0)
                        break;
                    read += chunk;
                }

                if (read == buffer.Length
                    && Encoding.UTF8.GetString(buffer).Equals(ActivateMessage, StringComparison.Ordinal))
                {
                    App.ActivateMainWindowFromOtherInstance();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Profile activation pipe error");
            }
        }
    }

    private static string ProfileMutexName(string profileId) => "OscarWatch.Profile." + profileId;
    private static string ProfilePipeName(string profileId) => "OscarWatch.Profile." + profileId + ".Pipe";
}
