using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Rig;

namespace OscarWatch.Tests;

/// <summary>One FT-991A on one COM port: downlink on VFO-A, uplink on VFO-B in split.</summary>
public sealed class YaesuFt991SingleRadioSplitTests
{
    [Fact]
    public void Linear_pass_keeps_each_mode_and_frequency_on_its_own_vfo()
    {
        var radio = new SimulatedFt991();
        using var controller = Controller(radio);

        controller.Update(Settings(), Context(Linear()));

        Assert.Equal((435_640_000, '2'), (radio.A.Hz, radio.A.Mode));
        Assert.Equal((145_965_000, '1'), (radio.B.Hz, radio.B.Mode));
        Assert.True(radio.TxOnB);
    }

    [Fact]
    public void Fm_pass_puts_encode_tone_on_uplink_only_with_simplex_shift()
    {
        var radio = new SimulatedFt991();
        radio.A.Shift = '2';
        using var controller = Controller(radio);

        controller.Update(Settings(), Context(Fm(), tone: 67.0));

        Assert.Equal((436_795_000, '4', '0'), (radio.A.Hz, radio.A.Mode, radio.A.Ctcss));
        Assert.Equal((145_850_000, '4', '2', 0), (radio.B.Hz, radio.B.Mode, radio.B.Ctcss, radio.B.Tone));
        Assert.Equal('0', radio.B.Shift);
        Assert.True(radio.Locked);
    }

    [Fact]
    public void Usa_region_does_not_turn_on_tone_squelch()
    {
        var radio = new SimulatedFt991();
        using var controller = Controller(radio);
        var settings = Settings();
        settings.Region = RigRegion.USA;

        controller.Update(settings, Context(Fm(), tone: 67.0));

        Assert.Equal('2', radio.B.Ctcss);
        Assert.Equal('0', radio.A.Ctcss);
    }

    [Fact]
    public void Doppler_moves_both_vfos_without_copying_a_over_b()
    {
        var radio = new SimulatedFt991();
        using var controller = Controller(radio);
        var settings = Settings();
        controller.Update(settings, Context(Fm(), tone: 67.0));
        radio.Commands.Clear();

        controller.Update(settings, Context(Fm(), tone: 67.0, rangeRate: -6));

        Assert.True(radio.A.Hz > 436_795_000 + 5_000, $"A={radio.A.Hz}");
        Assert.True(radio.B.Hz < 145_850_000 - 1_000, $"B={radio.B.Hz}");
        Assert.DoesNotContain("AB;", radio.Commands);
        Assert.DoesNotContain(radio.Commands, c => c.StartsWith("MD", StringComparison.Ordinal));
    }

    [Fact]
    public void Tone_change_waits_for_receive_then_updates_uplink()
    {
        var radio = new SimulatedFt991();
        using var controller = Controller(radio);
        var settings = Settings();
        controller.Update(settings, Context(Fm(), tone: 67.0));

        radio.Transmitting = true;
        radio.Commands.Clear();
        controller.Update(settings, Context(Fm(), tone: 74.4));
        Assert.Equal(0, radio.B.Tone);
        Assert.DoesNotContain("AB;", radio.Commands);

        radio.Transmitting = false;
        controller.Update(settings, Context(Fm(), tone: 74.4));
        Assert.Equal(3, radio.B.Tone);
        Assert.Equal((436_795_000, '0'), (radio.A.Hz, radio.A.Ctcss));
        Assert.Equal(145_850_000, radio.B.Hz);
    }

    [Fact]
    public void Beacon_pass_leaves_split_off_and_vfo_b_alone()
    {
        var radio = new SimulatedFt991();
        using var controller = Controller(radio);
        var before = radio.B.Hz;

        controller.Update(Settings(), Context(new SatelliteTransponderMode
        {
            Type = "Beacon", DownlinkKHz = 435_640, UplinkKHz = 0, DownlinkMode = "USB", Doppler = "NOR"
        }));

        Assert.Equal((435_640_000, '2'), (radio.A.Hz, radio.A.Mode));
        Assert.Equal(before, radio.B.Hz);
        Assert.False(radio.TxOnB);
    }

    [Fact]
    public void Saved_dummy_uplink_leg_is_ignored_when_dual_radio_is_off()
    {
        var radio = new SimulatedFt991();
        using var controller = Controller(radio);
        var settings = Settings();
        settings.Uplink = new RigEndpointSettings { Type = RigType.Dummy };
        controller.Update(settings, Context(Fm()));

        controller.Update(settings, Context(Fm(), rangeRate: -6));

        Assert.True(radio.B.Hz < 145_850_000 - 1_000, $"B={radio.B.Hz}");
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Disconnect_turns_split_off_unless_exit_on_close_is_off(bool exitOnClose, bool expectedTxOnB)
    {
        var radio = new SimulatedFt991();
        using var controller = Controller(radio);
        var settings = Settings();
        settings.ExitSatelliteModeOnClose = exitOnClose;
        controller.Update(settings, Context(Fm()));

        controller.DisconnectAndWait();

        Assert.Equal(expectedTxOnB, radio.TxOnB);
    }

    private static RigController Controller(SimulatedFt991 radio) =>
        new(_ => new YaesuFt991aDriver(radio, catDelayMs: 0));

    private static RigSettings Settings() => new()
    {
        Enabled = true,
        Type = RigType.YaesuFt991a,
        Port = "COM_991",
        BaudRate = 38400,
        CatDelayMs = 0,
        DopplerCatLeadEnabled = false
    };

    private static SatelliteTransponderMode Linear() => new()
    {
        Type = "Linear", DownlinkKHz = 435_640, UplinkKHz = 145_965,
        DownlinkMode = "USB", UplinkMode = "LSB", Doppler = "REV"
    };

    private static SatelliteTransponderMode Fm() => new()
    {
        Type = "FM", DownlinkKHz = 436_795, UplinkKHz = 145_850,
        DownlinkMode = "FM", UplinkMode = "FM", Doppler = "NOR", CtcssHz = 67.0
    };

    private static RigTrackingContext Context(SatelliteTransponderMode mode, double? tone = null, double rangeRate = 0) => new()
    {
        TrackState = new SatelliteTrackState
        {
            Name = "TEST",
            NoradId = "99991",
            Subpoint = new GeoCoordinate(0, 0),
            LookAngles = new LookAngles(180, 30, 800, rangeRate)
        },
        Mode = mode,
        Corrected = DopplerFrequencyCalculator.Compute(mode, rangeRate, 0),
        SelectedCtcssHz = tone
    };

    /// <summary>
    /// Models the documented CAT behaviour: MD, CN, CT and OS act on VFO-A only, and AB copies A to B.
    /// </summary>
    private sealed class SimulatedFt991 : IYaesuNewCatTransport
    {
        public sealed class Vfo
        {
            public long Hz;
            public char Mode = '2';
            public char Ctcss = '0';
            public int Tone = 12;
            public char Shift = '0';
            public Vfo Copy() => (Vfo)MemberwiseClone();
        }

        public Vfo A { get; private set; } = new() { Hz = 14_074_000 };
        public Vfo B { get; private set; } = new() { Hz = 7_074_000 };
        public bool TxOnB { get; private set; }
        public bool Transmitting { get; set; }
        public bool Locked { get; private set; }
        public List<string> Commands { get; } = [];
        public bool IsOpen { get; private set; }

        public void Open() => IsOpen = true;
        public void Dispose() => IsOpen = false;
        public bool TrySetDtr(bool assert) => false;

        public bool SendCommand(string command, int postDelayMs = 50)
        {
            foreach (var part in command.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                Commands.Add(part + ";");
                Apply(part);
            }

            return true;
        }

        public string? Transact(string command, int postDelayMs = 50) => command switch
        {
            "FA;" => $"FA{A.Hz:D9};",
            "FB;" => $"FB{B.Hz:D9};",
            "TX;" => Transmitting ? "TX2;" : "TX0;",
            _ => null
        };

        private void Apply(string cmd)
        {
            switch (cmd[..2])
            {
                case "FA": A.Hz = long.Parse(cmd[2..]); break;
                case "FB": B.Hz = long.Parse(cmd[2..]); break;
                case "MD": A.Mode = cmd[3]; break;
                case "CT": A.Ctcss = cmd[3]; break;
                case "CN": A.Tone = int.Parse(cmd[4..]); break;
                case "OS": A.Shift = cmd[3]; break;
                case "AB": B = A.Copy(); break;
                case "FT": TxOnB = cmd[2] == '3'; break;
                case "LK": Locked = cmd[2] == '1'; break;
            }
        }
    }
}
