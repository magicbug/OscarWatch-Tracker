using OscarWatch.Core.Ft4;

namespace OscarWatch.Tests.Ft4;

public sealed class Ft4DecodeHighlightTests
{
    private static Ft4DecodedMessage Line(
        string text,
        string? callTo,
        string? callDe,
        string? extra = null,
        bool echo = false,
        bool transmitted = false) =>
        new(DateTime.UtcNow, text, 1500, 0.2f, -8, callTo, callDe, extra, echo, transmitted);

    private static HashSet<string> Calls(params string[] calls) =>
        new(calls, StringComparer.Ordinal);

    private static HashSet<string> Grids(params string[] grids) =>
        new(grids, StringComparer.Ordinal);

    [Fact]
    public void Directed_decode_is_calling_me_until_they_are_the_qso_partner()
    {
        var msg = Line("MM9SQL G4ABC IO91", "MM9SQL", "G4ABC", "IO91");
        Assert.Equal(Ft4DecodeHighlightKind.CallingMe, Ft4DecodeHighlight.Classify(msg, "MM9SQL", null));
        Assert.Equal(Ft4DecodeHighlightKind.Replying, Ft4DecodeHighlight.Classify(msg, "mm9sql", "G4ABC"));
    }

    [Fact]
    public void Compound_partner_home_call_report_is_replying()
    {
        var msg = Line("<DA125RH> R1CR +09", "DA125RH", "R1CR", "+09");
        Assert.Equal(Ft4DecodeHighlightKind.CallingMe, Ft4DecodeHighlight.Classify(msg, "DA125RH", null));
        Assert.Equal(Ft4DecodeHighlightKind.Replying, Ft4DecodeHighlight.Classify(msg, "DA125RH", "SM/R1CR"));
        Assert.Equal(
            Ft4DecodeHighlightKind.Replying,
            Ft4DecodeHighlight.Classify(
                msg,
                "DA125RH",
                null,
                finishedPartners: Calls("SM/R1CR")));
    }

    [Fact]
    public void Other_callers_stay_calling_me_during_a_qso()
    {
        var msg = Line("MM9SQL M0ABC +05", "MM9SQL", "M0ABC", "+05");
        Assert.Equal(Ft4DecodeHighlightKind.CallingMe, Ft4DecodeHighlight.Classify(msg, "MM9SQL", "G4ABC"));
    }

    [Fact]
    public void Tx_and_echo_are_not_highlighted()
    {
        Assert.Equal(
            Ft4DecodeHighlightKind.None,
            Ft4DecodeHighlight.Classify(
                Line("CQ MM9SQL IO87", "CQ", "MM9SQL", "IO87", transmitted: true),
                "MM9SQL",
                null));
        Assert.Equal(
            Ft4DecodeHighlightKind.None,
            Ft4DecodeHighlight.Classify(
                Line("G4ABC MM9SQL +10", "G4ABC", "MM9SQL", "+10", echo: true),
                "MM9SQL",
                "G4ABC"));
    }

    [Fact]
    public void Unworked_callsign_is_new_call()
    {
        var msg = Line("K2MO G4ABC JO01", "K2MO", "G4ABC", "JO01");
        Assert.Equal(
            Ft4DecodeHighlightKind.NewCall,
            Ft4DecodeHighlight.Classify(msg, "MM9SQL", null, Calls(), Grids()));
        Assert.Equal(
            Ft4DecodeHighlightKind.None,
            Ft4DecodeHighlight.Classify(msg, "MM9SQL", null, Calls("G4ABC"), Grids("JO01")));
    }

    [Fact]
    public void Free_text_call_then_73_is_not_a_new_call_named_73()
    {
        Assert.True(Ft4MessageCodec.TryParse("LY1R 73", out var to, out var de, out var extra));
        var msg = Line("LY1R 73", to, de, extra);
        Assert.Equal("LY1R", de);
        Assert.Equal("73", extra);
        Assert.Equal(
            Ft4DecodeHighlightKind.NewCall,
            Ft4DecodeHighlight.Classify(msg, "MM9SQL", null, Calls(), Grids()));
        Assert.Equal(
            Ft4DecodeHighlightKind.None,
            Ft4DecodeHighlight.Classify(msg, "MM9SQL", null, Calls("LY1R"), Grids()));

        // Even if CallDe were still the sign-off, do not paint New Call for "73".
        Assert.Equal(
            Ft4DecodeHighlightKind.None,
            Ft4DecodeHighlight.Classify(
                Line("LY1R 73", "LY1R", "73"),
                "MM9SQL",
                null,
                Calls(),
                Grids()));
    }

    [Fact]
    public void Worked_call_with_new_grid_is_new_grid()
    {
        var msg = Line("M0XYZ G4ABC JO01", "M0XYZ", "G4ABC", "JO01");
        Assert.Equal(
            Ft4DecodeHighlightKind.NewGrid,
            Ft4DecodeHighlight.Classify(msg, "MM9SQL", null, Calls("G4ABC"), Grids("IO91")));
    }

    [Fact]
    public void Logged_call_not_worked_on_this_satellite_is_new_on_satellite()
    {
        var msg = Line("M0XYZ G4ABC JO01", "M0XYZ", "G4ABC", "JO01");
        Assert.Equal(
            Ft4DecodeHighlightKind.NewOnSatellite,
            Ft4DecodeHighlight.Classify(
                msg,
                "MM9SQL",
                null,
                Calls("G4ABC"),
                Grids("JO01"),
                workedOnThisSatellite: Calls()));
        Assert.Equal(
            Ft4DecodeHighlightKind.None,
            Ft4DecodeHighlight.Classify(
                msg,
                "MM9SQL",
                null,
                Calls("G4ABC"),
                Grids("JO01"),
                workedOnThisSatellite: Calls("G4ABC")));
        Assert.Equal(
            Ft4DecodeHighlightKind.None,
            Ft4DecodeHighlight.Classify(msg, "MM9SQL", null, Calls("G4ABC"), Grids("JO01")));
    }

    [Fact]
    public void New_on_this_satellite_outranks_cq_and_new_call_outranks_it()
    {
        var cq = Line("CQ G4ABC JO01", "CQ", "G4ABC", "JO01");
        Assert.Equal(
            Ft4DecodeHighlightKind.NewOnSatellite,
            Ft4DecodeHighlight.Classify(
                cq,
                "MM9SQL",
                null,
                Calls("G4ABC"),
                Grids("JO01"),
                workedOnThisSatellite: Calls()));
        Assert.Equal(
            Ft4DecodeHighlightKind.NewCall,
            Ft4DecodeHighlight.Classify(
                cq,
                "MM9SQL",
                null,
                Calls(),
                Grids(),
                workedOnThisSatellite: Calls()));
        Assert.Equal(
            Ft4DecodeHighlightKind.Cq,
            Ft4DecodeHighlight.Classify(
                cq,
                "MM9SQL",
                null,
                Calls("G4ABC"),
                Grids("JO01"),
                workedOnThisSatellite: Calls("G4ABC")));
    }

    [Fact]
    public void Pounce_target_outranks_new_on_this_satellite()
    {
        Assert.True(Ft4PounceTarget.TryParse("G4ABC", out var target));
        var cq = Line("CQ G4ABC IO91", "CQ", "G4ABC", "IO91");
        Assert.Equal(
            Ft4DecodeHighlightKind.PounceTarget,
            Ft4DecodeHighlight.Classify(
                cq,
                "MM9SQL",
                null,
                Calls("G4ABC"),
                Grids("IO91"),
                pounceTarget: target,
                workedOnThisSatellite: Calls()));
    }

    [Fact]
    public void Cq_from_an_unlogged_call_is_a_new_call()
    {
        var msg = Line("CQ KC1WAY FN42", "CQ", "KC1WAY", "FN42");
        Assert.Equal(
            Ft4DecodeHighlightKind.NewCall,
            Ft4DecodeHighlight.Classify(msg, "MM9SQL", null, Calls(), Grids()));
        Assert.Equal(
            Ft4DecodeHighlightKind.Cq,
            Ft4DecodeHighlight.Classify(msg, "MM9SQL", null, Calls("KC1WAY"), Grids("FN42")));
    }

    [Fact]
    public void Finished_partner_stays_replying_when_the_contact_ends()
    {
        var msg = Line("MM9SQL VE6HQ DO32", "MM9SQL", "VE6HQ", "DO32");
        var finished = new HashSet<string>(StringComparer.Ordinal) { "VE6HQ" };
        Assert.Equal(
            Ft4DecodeHighlightKind.Replying,
            Ft4DecodeHighlight.Classify(msg, "MM9SQL", null, Calls(), Grids(), finished));
        Assert.Equal(
            Ft4DecodeHighlightKind.CallingMe,
            Ft4DecodeHighlight.Classify(
                Line("MM9SQL KC1WAY FN42", "MM9SQL", "KC1WAY", "FN42"),
                "MM9SQL",
                null,
                Calls(),
                Grids(),
                finished));
    }

    [Fact]
    public void Calling_me_outranks_new_call()
    {
        var msg = Line("MM9SQL G4ABC IO91", "MM9SQL", "G4ABC", "IO91");
        Assert.Equal(
            Ft4DecodeHighlightKind.CallingMe,
            Ft4DecodeHighlight.Classify(msg, "MM9SQL", null, Calls(), Grids()));
    }

    [Fact]
    public void Pounce_target_outranks_new_call_and_cq()
    {
        Assert.True(Ft4PounceTarget.TryParse("G4ABC", out var target));
        var cq = Line("CQ G4ABC IO91", "CQ", "G4ABC", "IO91");
        var working = Line("K2MO G4ABC -05", "K2MO", "G4ABC", "-05");
        Assert.Equal(
            Ft4DecodeHighlightKind.PounceTarget,
            Ft4DecodeHighlight.Classify(cq, "MM9SQL", null, Calls(), Grids(), pounceTarget: target));
        Assert.Equal(
            Ft4DecodeHighlightKind.PounceTarget,
            Ft4DecodeHighlight.Classify(working, "MM9SQL", null, Calls("G4ABC"), Grids("IO91"), pounceTarget: target));
    }

    [Fact]
    public void Calling_me_outranks_pounce_target()
    {
        Assert.True(Ft4PounceTarget.TryParse("G4ABC", out var target));
        var msg = Line("MM9SQL G4ABC IO91", "MM9SQL", "G4ABC", "IO91");
        Assert.Equal(
            Ft4DecodeHighlightKind.CallingMe,
            Ft4DecodeHighlight.Classify(msg, "MM9SQL", null, Calls(), Grids(), pounceTarget: target));
    }

    [Fact]
    public void Colour_text_normalises_to_eight_digits()
    {
        Assert.Equal("#FFE6B15A", Ft4DecodeHighlight.NormalizeColour("#e6b15a"));
        Assert.Equal("#66E6B15A", Ft4DecodeHighlight.NormalizeColour("66e6b15a"));
        Assert.Equal("#FFFF8800", Ft4DecodeHighlight.NormalizeColour("#f80"));
        Assert.Null(Ft4DecodeHighlight.NormalizeColour("orange"));
        Assert.Null(Ft4DecodeHighlight.NormalizeColour("#12"));
    }

    [Fact]
    public void Grid_field_uses_four_characters()
    {
        Assert.Equal("JO01", Ft4DecodeHighlight.GridField("JO01"));
        Assert.Equal("IO91", Ft4DecodeHighlight.GridField("IO91WM"));
        Assert.Null(Ft4DecodeHighlight.GridField("+10"));
        Assert.Null(Ft4DecodeHighlight.GridField("RR73"));
    }
}
