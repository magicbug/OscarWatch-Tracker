using OscarWatch.Core.Models;
using OscarWatch.Core.Services;
using OscarWatch.Localization;
using OscarWatch.ViewModels;

namespace OscarWatch.Tests;

public sealed class SatelliteDatabaseMergeViewModelTests
{
    [Fact]
    public void Notice_only_update_uses_Apply_because_there_is_nothing_to_tick()
    {
        using var _ = TestUiCulture.Apply(LocalizationCulture.DefaultLanguage);
        var vm = new SatelliteDatabaseMergeViewModel(NoticePlan(), LocalizationService.Instance);

        Assert.Equal("Apply", vm.ApplyButtonText);
        Assert.Contains("Click Apply to update.", vm.IntroHintText, StringComparison.Ordinal);
        Assert.True(vm.HasSelectedChanges());
    }

    [Fact]
    public void New_satellites_keep_Apply_selected()
    {
        using var _ = TestUiCulture.Apply(LocalizationCulture.DefaultLanguage);
        var plan = EmptyPlan();
        plan.NewSatellites.Add(new SatelliteDatabaseNewSatellite
        {
            Entry = new SatelliteRadioEntry { Name = "SO-131" }
        });
        var vm = new SatelliteDatabaseMergeViewModel(plan, LocalizationService.Instance);

        Assert.Equal("Apply selected", vm.ApplyButtonText);
    }

    private static SatelliteDatabaseMergePlan NoticePlan()
    {
        var plan = EmptyPlan();
        plan.NoticeUpdates.Add(new SatelliteDatabaseNoticeUpdate
        {
            SatelliteName = "SO-131",
            Notices =
            [
                new SatelliteOperatingNotice
                {
                    Message = "SO-131 repeater is dedicated to FSK digital modes (AMSAT-EA).",
                    DaysOfWeekUtc = ["Wednesday"]
                }
            ]
        });
        return plan;
    }

    private static SatelliteDatabaseMergePlan EmptyPlan() => new()
    {
        NewSatellites = [],
        NewModes = [],
        Conflicts = [],
        NoradIdBackfills = [],
        PreferredNameUpdates = [],
        NoticeUpdates = []
    };
}
