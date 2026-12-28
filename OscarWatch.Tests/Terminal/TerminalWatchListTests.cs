using OscarWatch.Core.Terminal;

namespace OscarWatch.Tests.Terminal;

public sealed class TerminalWatchListTests
{
    private static readonly TerminalWatchEntry[] List =
    [
        new() { Callsign = "G0ABC", Note = "friend" },
        new() { Callsign = "VK*", Note = "VK" },
        new() { Callsign = "MM9SQL", Note = "me" },
    ];

    [Theory]
    [InlineData("G0ABC", "G0ABC")]
    [InlineData("g0abc-7", "G0ABC")]
    [InlineData("G0ABC/P", "G0ABC")]
    [InlineData("MM/G0ABC", "G0ABC")]
    [InlineData("G0ABC*", "G0ABC")]
    [InlineData("VK2XYZ-9", "VK2XYZ")]
    public void Normalise_heard_call_strips_ssid_and_portable(string heard, string expected)
    {
        Assert.Equal(expected, TerminalWatchList.NormaliseHeardCall(heard));
        Assert.Equal("G0ABC/P", TerminalText.BaseCallsign("G0ABC/P"));
    }

    [Theory]
    [InlineData("G0ABC", "friend")]
    [InlineData("g0abc-7", "friend")]
    [InlineData("G0ABC/P", "friend")]
    [InlineData("MM/G0ABC", "friend")]
    [InlineData("VK2ABC", "VK")]
    [InlineData("vk3xyz-1", "VK")]
    [InlineData("MM9SQL-1", "me")]
    public void Match_finds_exact_and_wildcard(string heard, string note)
    {
        var match = TerminalWatchList.Match(heard, List);
        Assert.NotNull(match);
        Assert.Equal(note, match!.Note);
    }

    [Theory]
    [InlineData("M0ABC")]
    [InlineData("G0AB")]
    [InlineData("ZL1ABC")]
    [InlineData("")]
    public void Match_rejects_non_matches(string heard)
    {
        Assert.Null(TerminalWatchList.Match(heard, List));
    }

    [Fact]
    public void Exact_match_wins_over_a_wildcard()
    {
        TerminalWatchEntry[] entries =
        [
            new() { Callsign = "VK*", Note = "prefix" },
            new() { Callsign = "VK2ABC", Note = "exact" },
        ];
        Assert.Equal("exact", TerminalWatchList.Match("VK2ABC-7", entries)!.Note);
    }

    [Theory]
    [InlineData(TerminalMessageKind.Cq, true, true)]
    [InlineData(TerminalMessageKind.Normal, true, true)]
    [InlineData(TerminalMessageKind.Telemetry, true, true)]
    [InlineData(TerminalMessageKind.Beacon, true, true)]
    [InlineData(TerminalMessageKind.ToMe, true, false)]
    [InlineData(TerminalMessageKind.MyTx, true, false)]
    [InlineData(TerminalMessageKind.MyDigipeated, true, false)]
    [InlineData(TerminalMessageKind.Cq, false, false)]
    public void Watch_tag_yields_to_to_me_and_own_traffic(TerminalMessageKind kind, bool watched, bool show)
    {
        Assert.Equal(show, TerminalWatchList.ShowsWatchTag(kind, watched));
    }

    [Fact]
    public void Settings_normalise_trims_deduplicates_and_drops_blanks()
    {
        var settings = new TerminalSettings
        {
            WatchColour = "  ",
            WatchList =
            [
                new() { Callsign = " g0abc-7 ", Note = " friend " },
                new() { Callsign = "", Note = "skip" },
                new() { Callsign = "vk*", Note = "VK" },
                new() { Callsign = "G0ABC", Note = "later" },
            ]
        };

        settings.Normalise();

        Assert.Equal("#B3E5FC", settings.WatchColour);
        Assert.Equal(2, settings.WatchList.Count);
        Assert.Equal("G0ABC", settings.WatchList[0].Callsign);
        Assert.Equal("later", settings.WatchList[0].Note);
        Assert.Equal("VK*", settings.WatchList[1].Callsign);
        Assert.False(settings.WatchAlertSound);
    }

    [Fact]
    public void First_heard_in_a_pass_alerts_once()
    {
        var alerts = new TerminalWatchPassAlerts();
        var first = new DateTime(2026, 12, 28, 12, 0, 0, DateTimeKind.Utc);
        var next = first.AddHours(2);

        Assert.True(alerts.TryAlert("G0ABC", first));
        Assert.False(alerts.TryAlert("G0ABC", first));
        Assert.True(alerts.TryAlert("VK2ABC", first));
        Assert.True(alerts.TryAlert("G0ABC", next));
        Assert.False(alerts.TryAlert("G0ABC", next));
        Assert.True(alerts.TryAlert("G0ABC", null));
        Assert.False(alerts.TryAlert("G0ABC", null));
    }

    [Fact]
    public void Connection_fingerprint_ignores_the_watch_list()
    {
        var settings = new TerminalSettings();
        settings.Normalise();
        var before = settings.ConnectionFingerprint();
        settings.WatchList.Add(new TerminalWatchEntry { Callsign = "G0ABC", Note = "friend" });
        settings.WatchColour = "#FFFFFF";
        settings.WatchAlertSound = true;
        Assert.Equal(before, settings.ConnectionFingerprint());
        settings.Callsign = "MM9SQL";
        Assert.NotEqual(before, settings.ConnectionFingerprint());
    }
}
