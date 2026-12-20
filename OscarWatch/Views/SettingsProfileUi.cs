using Avalonia.Controls;
using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Localization;

namespace OscarWatch.Views;

internal static class SettingsProfileUi
{
    public static string LocalizeError(SettingsProfileException ex, ILocalizationService l) =>
        ex.Error switch
        {
            SettingsProfileError.NameRequired => l.Get("Profiles.Error.NameRequired"),
            SettingsProfileError.NameDuplicate => l.Get("Profiles.Error.NameDuplicate"),
            SettingsProfileError.NotFound => l.Get("Profiles.Error.NotFound"),
            SettingsProfileError.Unreadable => l.Get("Profiles.Error.Unreadable"),
            SettingsProfileError.LastProfile => l.Get("Profiles.Error.LastProfile"),
            SettingsProfileError.PersistBlocked => l.Get("Profiles.Error.PersistBlocked"),
            SettingsProfileError.InUse => l.Get("Profiles.Error.InUse"),
            _ => ex.Message
        };

    public static string RadioLabel(SettingsProfileSummary summary, ILocalizationService l) =>
        summary.RadioLabel == "none" ? l.Get("Profiles.Radio.None") : summary.RadioLabel;

    public static string BuildSwitchMessage(
        SettingsProfileSummary from,
        SettingsProfileSummary to,
        ILocalizationService l,
        bool recordingActive,
        bool catConnected)
    {
        var lines = new List<string>
        {
            l.Get("Profiles.Confirm.Intro", to.Name),
            "",
            l.Get("Profiles.Confirm.Station", from.DisplayName, from.GridSquare, to.DisplayName, to.GridSquare),
            l.Get("Profiles.Confirm.Callsign", EmptyDash(from.Callsign), EmptyDash(to.Callsign)),
            l.Get("Profiles.Confirm.Radio", RadioLabel(from, l), RadioLabel(to, l)),
            l.Get("Profiles.Confirm.Rotator", OnOff(from.RotatorEnabled, l), OnOff(to.RotatorEnabled, l)),
            l.Get("Profiles.Confirm.Cloudlog", OnOff(from.CloudlogEnabled, l), OnOff(to.CloudlogEnabled, l)),
            "",
            l.Get("Profiles.Confirm.Reload")
        };

        if (recordingActive)
            lines.Add(l.Get("Profiles.Confirm.Recording"));
        if (catConnected)
            lines.Add(l.Get("Profiles.Confirm.Cat"));

        return string.Join(Environment.NewLine, lines);
    }

    public static async Task<bool> ConfirmSwitchAsync(
        Window owner,
        ISettingsProfileService profiles,
        ILocalizationService l,
        string targetProfileId,
        bool recordingActive,
        bool catConnected,
        bool discardUnsavedSettings)
    {
        if (targetProfileId == profiles.ActiveProfileId)
            return false;

        SettingsProfileSummary target;
        try
        {
            target = profiles.GetSummary(targetProfileId);
        }
        catch (SettingsProfileException ex)
        {
            await SimpleConfirmDialog.ShowAsync(owner, l.Get("Profiles.Confirm.Title"), LocalizeError(ex, l));
            return false;
        }

        var message = BuildSwitchMessage(
            profiles.GetActiveSummary(),
            target,
            l,
            recordingActive,
            catConnected);
        if (discardUnsavedSettings)
            message += Environment.NewLine + l.Get("Profiles.Confirm.DiscardSettings");

        return await SimpleConfirmDialog.ShowAsync(
            owner,
            l.Get("Profiles.Confirm.Title", target.Name),
            message,
            l.Get("Profiles.Confirm.Switch"));
    }

    public static async Task<ManageSettingsProfilesResult?> PromptSwitchTargetAsync(
        Window owner,
        ISettingsProfileService profiles,
        ILocalizationService l)
    {
        while (true)
        {
            var choice = await new SwitchSettingsProfileWindow(profiles, l)
                .ShowDialog<SwitchSettingsProfileResult?>(owner);
            if (choice is null)
                return null;

            if (choice.OpenNew)
            {
                var created = await new NewSettingsProfileWindow(profiles, l, profiles.ActiveProfileId, clonePreferred: true)
                    .ShowDialog<NewSettingsProfileResult?>(owner);
                if (created is { SwitchAfterCreate: true })
                    return new ManageSettingsProfilesResult(created.ProfileId);
                continue;
            }

            if (choice.OpenManage)
            {
                var managed = await new ManageSettingsProfilesWindow(profiles, l)
                    .ShowDialog<ManageSettingsProfilesResult?>(owner);
                if (!string.IsNullOrWhiteSpace(managed?.SwitchToProfileId))
                    return managed;
                continue;
            }

            return string.IsNullOrWhiteSpace(choice.ProfileId)
                ? null
                : new ManageSettingsProfilesResult(choice.ProfileId);
        }
    }

    private static string EmptyDash(string value) => string.IsNullOrWhiteSpace(value) ? "-" : value;

    private static string OnOff(bool enabled, ILocalizationService l) =>
        enabled ? l.Get("Profiles.Confirm.On") : l.Get("Profiles.Confirm.Off");
}
