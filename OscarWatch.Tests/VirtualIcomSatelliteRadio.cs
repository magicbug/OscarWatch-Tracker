using OscarWatch.Core.Models;
using OscarWatch.Core.Radio;
using OscarWatch.Rig;

namespace OscarWatch.Tests;

/// <summary>
/// In-process CI-V stand-in for IC-9700, IC-910, and IC-9100 satellite-layout radios.
/// Keeps normal and satellite memories, and NAKs commands the real radio would reject.
/// </summary>
internal sealed class VirtualIcomSatelliteRadio : IIcomCivTransport
{
    private enum SelectedSlot
    {
        VfoA,
        VfoB,
        Main,
        Sub
    }

    private readonly RigType _rigType;
    private SelectedSlot _selected = SelectedSlot.Main;
    private SelectedSlot _mainVfo = SelectedSlot.VfoA;

    private VirtualIcomSatelliteRadio(RigType rigType, byte civAddress)
    {
        _rigType = rigType;
        CivAddress = civAddress;
    }

    public static VirtualIcomSatelliteRadio Ic9700() => new(RigType.IcomIc9700, 0xA2);

    public static VirtualIcomSatelliteRadio Ic910() => new(RigType.IcomIc910, 0x7C);

    public static VirtualIcomSatelliteRadio Ic9100() => new(RigType.IcomIc9100, 0x7C);

    public static VirtualIcomSatelliteRadio For(RigType rigType) => rigType switch
    {
        RigType.IcomIc9700 => Ic9700(),
        RigType.IcomIc9100 => Ic9100(),
        RigType.IcomIc910 => Ic910(),
        _ => throw new ArgumentOutOfRangeException(nameof(rigType), rigType, "Not a satellite-layout Icom.")
    };

    public RigType RigType => _rigType;
    public byte CivAddress { get; }
    public bool IsOpen { get; private set; }

    /// <summary>IC-910 23 cm needs the UX-910 option. Other models always cover 23 cm.</summary>
    public bool Ux910Installed { get; set; } = true;

    public long NormalMainHz
    {
        get => VfoAHz;
        set => VfoAHz = value;
    }

    public long NormalSubHz
    {
        get => SubHz;
        set => SubHz = value;
    }

    public long VfoAHz { get; set; } = 145_500_000;
    public long VfoBHz { get; set; } = 145_500_000;
    public long SubHz { get; set; } = 435_500_000;
    public long SatMainHz { get; set; } = 145_900_000;
    public long SatSubHz { get; set; } = 435_700_000;

    public byte VfoAMode { get; set; } = 0x05;
    public byte VfoBMode { get; set; } = 0x05;
    public byte SubMode { get; set; } = 0x05;
    public byte SatMainMode { get; set; } = 0x05;
    public byte SatSubMode { get; set; } = 0x05;
    public byte VfoAFilter { get; set; } = 0x01;
    public byte VfoBFilter { get; set; } = 0x01;
    public byte SubFilter { get; set; } = 0x01;
    public byte SatMainFilter { get; set; } = 0x01;
    public byte SatSubFilter { get; set; } = 0x01;

    public bool VfoADataOn { get; set; }
    public bool VfoBDataOn { get; set; }
    public bool SubDataOn { get; set; }
    public bool SatMainDataOn { get; set; }
    public bool SatSubDataOn { get; set; }

    public bool SatelliteMode { get; private set; }
    public bool SplitOn { get; private set; }
    public bool Transmitting { get; private set; }
    public int RfPowerLevel { get; set; } = 64;
    public int CwSpeedLevel { get; private set; }
    public string LastCwText { get; private set; } = "";
    public int ExchangeCount { get; private set; }

    public bool VfoAToneOn { get; set; }
    public bool VfoBToneOn { get; set; }
    public bool SubToneOn { get; set; }
    public bool SatMainToneOn { get; set; }
    public bool SatSubToneOn { get; set; }
    public bool VfoAToneSquelchOn { get; set; }
    public bool VfoBToneSquelchOn { get; set; }
    public bool SubToneSquelchOn { get; set; }
    public bool SatMainToneSquelchOn { get; set; }
    public bool SatSubToneSquelchOn { get; set; }
    public double VfoAToneHz { get; set; }
    public double VfoBToneHz { get; set; }
    public double SubToneHz { get; set; }
    public double SatMainToneHz { get; set; }
    public double SatSubToneHz { get; set; }
    public double VfoAToneSquelchHz { get; set; }
    public double VfoBToneSquelchHz { get; set; }
    public double SubToneSquelchHz { get; set; }
    public double SatMainToneSquelchHz { get; set; }
    public double SatSubToneSquelchHz { get; set; }

    public TimeSpan UtcOffset { get; set; } = TimeSpan.Zero;
    public DateTime? ClockDate { get; private set; }
    public TimeSpan? ClockTime { get; private set; }

    public int StaleNormalReadsAfterSatEntry { get; set; }
    public int SuppressSatMainReadsCount { get; set; }
    public bool IgnoreFirstSatModeOn { get; set; }

    public List<string> SentCommandBodies { get; } = [];

    public void Open() => IsOpen = true;

    public void Dispose() => IsOpen = false;

    public void SetHandshakeLine(bool useRts, bool assert)
    {
        SentCommandBodies.Add(useRts ? $"rts={(assert ? 1 : 0)}" : $"dtr={(assert ? 1 : 0)}");
    }

    public byte[] WriteCommand(ReadOnlySpan<byte> body, int postDelayMs = 50)
    {
        if (body.Length == 0)
            return [];

        SentCommandBodies.Add(Convert.ToHexString(body).ToLowerInvariant());

        return body[0] switch
        {
            0x03 => HandleReadFrequency(),
            0x05 => HandleSetFrequency(body),
            0x06 => HandleSetMode(body),
            0x07 => HandleVfo(body),
            0x0F => HandleSplit(body),
            0x14 => HandleLevel(body),
            0x16 => HandleFunction(body),
            0x17 => HandleCw(body),
            0x1A => HandleExtended(body),
            0x1B => HandleToneHz(body),
            0x1C => HandlePtt(body),
            _ => Nak()
        };
    }

    private byte[] HandleReadFrequency()
    {
        if (SatelliteMode && IsMainSelected() && SuppressSatMainReadsCount > 0)
        {
            SuppressSatMainReadsCount--;
            return [];
        }

        long hz;
        if (SatelliteMode && IsMainSelected() && StaleNormalReadsAfterSatEntry > 0)
        {
            StaleNormalReadsAfterSatEntry--;
            hz = VfoAHz;
        }
        else
        {
            hz = CurrentHz();
        }

        return FrequencyReply(hz);
    }

    private byte[] HandleSetFrequency(ReadOnlySpan<byte> body)
    {
        if (!TryDecodeFrequency(body, out var targetHz) || !IsFrequencyAllowed(targetHz))
            return Nak();

        var currentHz = CurrentHz();
        if (currentHz > 0 && RigSatModeHelper.NeedsMainSubBandSwap(currentHz, targetHz / 1000.0))
            return Nak();

        if (WouldShareBandWithPeer(targetHz))
            return Nak();

        SetCurrentHz(targetHz);
        return Ack();
    }

    private byte[] HandleSetMode(ReadOnlySpan<byte> body)
    {
        if (body.Length < 2)
            return Nak();

        var mode = body[1];
        if (mode == 0x17 && !SupportsDigitalVoice)
            return Nak();

        SetCurrentMode(mode);
        if (body.Length >= 3)
            SetCurrentFilter(body[2]);
        else if (mode == 0x05)
            SetCurrentFilter(0x01);

        return Ack();
    }

    private byte[] HandleVfo(ReadOnlySpan<byte> body)
    {
        if (body.Length < 2)
            return Nak();

        return body[1] switch
        {
            0x00 => Select(SelectedSlot.VfoA),
            0x01 => Select(SelectedSlot.VfoB),
            0xD0 => Select(SelectedSlot.Main),
            0xD1 => Select(SelectedSlot.Sub),
            0xB0 => Exchange(),
            _ => Nak()
        };
    }

    private byte[] Select(SelectedSlot slot)
    {
        var already = IsSameReceiver(slot);

        if (slot is SelectedSlot.VfoA or SelectedSlot.VfoB)
            _mainVfo = slot;

        _selected = slot;

        // ICOM often omits FB when satellite-mode VFO select does not change the selected receiver.
        if (SatelliteMode && already)
            return [];

        return Ack();
    }

    private bool IsSameReceiver(SelectedSlot slot)
    {
        if (SatelliteMode)
        {
            var wantSub = slot is SelectedSlot.Sub or SelectedSlot.VfoB;
            var haveSub = _selected is SelectedSlot.Sub or SelectedSlot.VfoB;
            return wantSub == haveSub;
        }

        if (slot is SelectedSlot.Sub)
            return _selected == SelectedSlot.Sub;
        if (slot is SelectedSlot.VfoB)
            return _selected == SelectedSlot.VfoB;
        return _selected is SelectedSlot.VfoA or SelectedSlot.Main && _mainVfo == SelectedSlot.VfoA
            || _selected == SelectedSlot.VfoA;
    }

    private byte[] Exchange()
    {
        if (SplitOn)
            return Nak();

        ExchangeCount++;
        if (SatelliteMode)
        {
            (SatMainHz, SatSubHz) = (SatSubHz, SatMainHz);
            (SatMainMode, SatSubMode) = (SatSubMode, SatMainMode);
            (SatMainFilter, SatSubFilter) = (SatSubFilter, SatMainFilter);
            (SatMainDataOn, SatSubDataOn) = (SatSubDataOn, SatMainDataOn);
            (SatMainToneOn, SatSubToneOn) = (SatSubToneOn, SatMainToneOn);
            (SatMainToneSquelchOn, SatSubToneSquelchOn) = (SatSubToneSquelchOn, SatMainToneSquelchOn);
            (SatMainToneHz, SatSubToneHz) = (SatSubToneHz, SatMainToneHz);
            (SatMainToneSquelchHz, SatSubToneSquelchHz) = (SatSubToneSquelchHz, SatMainToneSquelchHz);
        }
        else
        {
            (VfoAHz, SubHz) = (SubHz, VfoAHz);
            VfoBHz = VfoAHz;
            (VfoAMode, SubMode) = (SubMode, VfoAMode);
            VfoBMode = VfoAMode;
            (VfoAFilter, SubFilter) = (SubFilter, VfoAFilter);
            VfoBFilter = VfoAFilter;
            (VfoADataOn, SubDataOn) = (SubDataOn, VfoADataOn);
            VfoBDataOn = VfoADataOn;
            (VfoAToneOn, SubToneOn) = (SubToneOn, VfoAToneOn);
            VfoBToneOn = VfoAToneOn;
            (VfoAToneSquelchOn, SubToneSquelchOn) = (SubToneSquelchOn, VfoAToneSquelchOn);
            VfoBToneSquelchOn = VfoAToneSquelchOn;
            (VfoAToneHz, SubToneHz) = (SubToneHz, VfoAToneHz);
            VfoBToneHz = VfoAToneHz;
            (VfoAToneSquelchHz, SubToneSquelchHz) = (SubToneSquelchHz, VfoAToneSquelchHz);
            VfoBToneSquelchHz = VfoAToneSquelchHz;
        }

        return Ack();
    }

    private byte[] HandleSplit(ReadOnlySpan<byte> body)
    {
        if (body.Length < 2)
            return Nak();
        if (SatelliteMode)
            return Nak();

        SplitOn = body[1] == 0x01;
        return Ack();
    }

    private byte[] HandleLevel(ReadOnlySpan<byte> body)
    {
        if (body.Length < 2)
            return Nak();

        if (body[1] == 0x0A)
        {
            if (body.Length >= 4)
            {
                var written = DecodeLevel(body[2], body[3]);
                if (written is null)
                    return Nak();
                RfPowerLevel = written.Value;
                return Ack();
            }

            return LevelReply(0x0A, RfPowerLevel);
        }

        if (body[1] == 0x0C && SupportsCwText)
        {
            if (body.Length < 4)
                return Nak();
            var written = DecodeLevel(body[2], body[3]);
            if (written is null)
                return Nak();
            CwSpeedLevel = written.Value;
            return Ack();
        }

        return Nak();
    }

    private byte[] HandleFunction(ReadOnlySpan<byte> body)
    {
        if (body.Length < 2)
            return Nak();

        if (body[1] == 0x5A)
            return HandleSatelliteMode(body, command: 0x16, subCommand: 0x5A, supported: Uses165ASatelliteMode);

        if (body[1] is 0x42 or 0x43)
        {
            if (body.Length == 2)
                return ToggleReply(0x16, body[1], body[1] == 0x42 ? CurrentToneOn() : CurrentToneSquelchOn());
            if (body.Length < 3)
                return Nak();

            var on = body[2] == 0x01;
            if (body[1] == 0x42)
                SetCurrentToneOn(on);
            else
                SetCurrentToneSquelchOn(on);
            return Ack();
        }

        return Nak();
    }

    private byte[] HandleExtended(ReadOnlySpan<byte> body)
    {
        if (body.Length < 2)
            return Nak();

        if (body[1] == 0x07)
            return HandleSatelliteMode(body, command: 0x1A, subCommand: 0x07, supported: Uses1A07SatelliteMode);

        if (body[1] == 0x06)
        {
            if (!SupportsDataMode)
                return Nak();
            if (body.Length == 2)
                return DataReply(CurrentDataOn());
            if (body.Length < 4)
                return Nak();
            SetCurrentDataOn(body[2] == 0x01);
            return Ack();
        }

        if (body[1] == 0x05)
            return HandleClock(body);

        return Nak();
    }

    private byte[] HandleSatelliteMode(ReadOnlySpan<byte> body, byte command, byte subCommand, bool supported)
    {
        if (!supported)
            return Nak();

        if (body.Length == 2)
            return ToggleReply(command, subCommand, SatelliteMode);

        if (body.Length < 3)
            return Nak();

        var turnOn = body[2] == 0x01;
        if (turnOn && SplitOn)
        {
            // Satellite mode is ignored while split is still on.
            return Ack();
        }

        if (turnOn && IgnoreFirstSatModeOn)
        {
            IgnoreFirstSatModeOn = false;
            return Ack();
        }

        SatelliteMode = turnOn;
        if (turnOn)
            SplitOn = false;
        return Ack();
    }

    private byte[] HandleClock(ReadOnlySpan<byte> body)
    {
        if (!SupportsClock || body.Length < 4)
            return Nak();

        if (!IcomCivCodec.TryGetClockCommands(_rigType, out var commands))
            return Nak();

        var high = body[2];
        var low = body[3];
        if (body.Length == 4)
        {
            if (high == commands.OffsetHigh && low == commands.OffsetLow)
                return OffsetReply(high, low, UtcOffset);
            return Nak();
        }

        if (high == commands.DateHigh && low == commands.DateLow && body.Length >= 8)
        {
            if (!TryDecodeBcd(body[4], out var century)
                || !TryDecodeBcd(body[5], out var year)
                || !TryDecodeBcd(body[6], out var month)
                || !TryDecodeBcd(body[7], out var day))
                return Nak();

            ClockDate = new DateTime(century * 100 + year, month, day);
            return Ack();
        }

        if (high == commands.TimeHigh && low == commands.TimeLow && body.Length >= 6)
        {
            if (!TryDecodeBcd(body[4], out var hour) || !TryDecodeBcd(body[5], out var minute))
                return Nak();

            ClockTime = new TimeSpan(hour, minute, 0);
            return Ack();
        }

        return Nak();
    }

    private byte[] HandleToneHz(ReadOnlySpan<byte> body)
    {
        if (body.Length < 4)
            return Nak();

        var hz = DecodeToneHz(body[2], body[3]);
        if (hz is null)
            return Nak();

        if (body[1] == 0x01)
            SetCurrentToneSquelchHz(hz.Value);
        else
            SetCurrentToneHz(hz.Value);
        return Ack();
    }

    private byte[] HandlePtt(ReadOnlySpan<byte> body)
    {
        if (body.Length < 3 || body[1] != 0x00)
            return Nak();

        Transmitting = body[2] == 0x01;
        return Ack();
    }

    private byte[] HandleCw(ReadOnlySpan<byte> body)
    {
        if (!SupportsCwText)
            return Nak();

        if (body.Length >= 2 && body[1] == 0xFF)
        {
            LastCwText = "";
            return Ack();
        }

        LastCwText = System.Text.Encoding.ASCII.GetString(body[1..]);
        return Ack();
    }

    private bool Uses165ASatelliteMode => _rigType is RigType.IcomIc9700 or RigType.IcomIc9100;
    private bool Uses1A07SatelliteMode => _rigType == RigType.IcomIc910;
    private bool SupportsDataMode => _rigType is RigType.IcomIc9700 or RigType.IcomIc9100;
    private bool SupportsDigitalVoice => _rigType is RigType.IcomIc9700 or RigType.IcomIc9100;
    private bool SupportsClock => _rigType == RigType.IcomIc9700;
    private bool SupportsCwText => _rigType == RigType.IcomIc9700;

    private bool IsMainSelected() =>
        SatelliteMode
            ? _selected is not SelectedSlot.Sub and not SelectedSlot.VfoB
            : _selected is not SelectedSlot.Sub;

    private long CurrentHz()
    {
        if (SatelliteMode)
            return _selected is SelectedSlot.Sub or SelectedSlot.VfoB ? SatSubHz : SatMainHz;

        return _selected switch
        {
            SelectedSlot.Sub => SubHz,
            SelectedSlot.VfoB => VfoBHz,
            _ => VfoAHz
        };
    }

    private void SetCurrentHz(long hz)
    {
        if (SatelliteMode)
        {
            if (_selected is SelectedSlot.Sub or SelectedSlot.VfoB)
                SatSubHz = hz;
            else
                SatMainHz = hz;
            return;
        }

        switch (_selected)
        {
            case SelectedSlot.Sub:
                SubHz = hz;
                break;
            case SelectedSlot.VfoB:
                VfoBHz = hz;
                break;
            default:
                VfoAHz = hz;
                break;
        }
    }

    private bool WouldShareBandWithPeer(long targetHz)
    {
        var targetKHz = targetHz / 1000.0;
        if (SatelliteMode)
        {
            var peerHz = _selected is SelectedSlot.Sub or SelectedSlot.VfoB ? SatMainHz : SatSubHz;
            return peerHz > 0 && !RigSatModeHelper.AreDifferentMainSubBands(peerHz / 1000.0, targetKHz);
        }

        if (_selected == SelectedSlot.Sub)
            return VfoAHz > 0 && !RigSatModeHelper.AreDifferentMainSubBands(VfoAHz / 1000.0, targetKHz);

        return SubHz > 0 && !RigSatModeHelper.AreDifferentMainSubBands(SubHz / 1000.0, targetKHz);
    }

    private bool IsFrequencyAllowed(long hz)
    {
        if (_rigType == RigType.IcomIc9100 && hz is >= 1_800_000 and <= 54_000_000)
            return true;
        if (hz is >= 144_000_000 and <= 148_000_000)
            return true;
        if (hz is >= 430_000_000 and <= 450_000_000)
            return true;
        if (hz is >= 1_240_000_000 and <= 1_300_000_000)
            return _rigType != RigType.IcomIc910 || Ux910Installed;

        return false;
    }

    private SelectedSlot CurrentToneSlot()
    {
        if (SatelliteMode)
            return _selected is SelectedSlot.Sub or SelectedSlot.VfoB ? SelectedSlot.Sub : SelectedSlot.Main;

        return _selected switch
        {
            SelectedSlot.Sub => SelectedSlot.Sub,
            SelectedSlot.VfoB => SelectedSlot.VfoB,
            _ => SelectedSlot.VfoA
        };
    }

    private void SetCurrentMode(byte mode)
    {
        switch (CurrentToneSlot())
        {
            case SelectedSlot.Sub:
                if (SatelliteMode) SatSubMode = mode; else SubMode = mode;
                break;
            case SelectedSlot.VfoB:
                VfoBMode = mode;
                break;
            case SelectedSlot.Main:
                SatMainMode = mode;
                break;
            default:
                VfoAMode = mode;
                break;
        }
    }

    private void SetCurrentFilter(byte filter)
    {
        switch (CurrentToneSlot())
        {
            case SelectedSlot.Sub:
                if (SatelliteMode) SatSubFilter = filter; else SubFilter = filter;
                break;
            case SelectedSlot.VfoB:
                VfoBFilter = filter;
                break;
            case SelectedSlot.Main:
                SatMainFilter = filter;
                break;
            default:
                VfoAFilter = filter;
                break;
        }
    }

    private bool CurrentDataOn() => CurrentToneSlot() switch
    {
        SelectedSlot.Sub => SatelliteMode ? SatSubDataOn : SubDataOn,
        SelectedSlot.VfoB => VfoBDataOn,
        SelectedSlot.Main => SatMainDataOn,
        _ => VfoADataOn
    };

    private void SetCurrentDataOn(bool on)
    {
        switch (CurrentToneSlot())
        {
            case SelectedSlot.Sub:
                if (SatelliteMode) SatSubDataOn = on; else SubDataOn = on;
                break;
            case SelectedSlot.VfoB:
                VfoBDataOn = on;
                break;
            case SelectedSlot.Main:
                SatMainDataOn = on;
                break;
            default:
                VfoADataOn = on;
                break;
        }
    }

    private bool CurrentToneOn() => CurrentToneSlot() switch
    {
        SelectedSlot.Sub => SatelliteMode ? SatSubToneOn : SubToneOn,
        SelectedSlot.VfoB => VfoBToneOn,
        SelectedSlot.Main => SatMainToneOn,
        _ => VfoAToneOn
    };

    private void SetCurrentToneOn(bool on)
    {
        switch (CurrentToneSlot())
        {
            case SelectedSlot.Sub:
                if (SatelliteMode) SatSubToneOn = on; else SubToneOn = on;
                break;
            case SelectedSlot.VfoB:
                VfoBToneOn = on;
                break;
            case SelectedSlot.Main:
                SatMainToneOn = on;
                break;
            default:
                VfoAToneOn = on;
                break;
        }
    }

    private bool CurrentToneSquelchOn() => CurrentToneSlot() switch
    {
        SelectedSlot.Sub => SatelliteMode ? SatSubToneSquelchOn : SubToneSquelchOn,
        SelectedSlot.VfoB => VfoBToneSquelchOn,
        SelectedSlot.Main => SatMainToneSquelchOn,
        _ => VfoAToneSquelchOn
    };

    private void SetCurrentToneSquelchOn(bool on)
    {
        switch (CurrentToneSlot())
        {
            case SelectedSlot.Sub:
                if (SatelliteMode) SatSubToneSquelchOn = on; else SubToneSquelchOn = on;
                break;
            case SelectedSlot.VfoB:
                VfoBToneSquelchOn = on;
                break;
            case SelectedSlot.Main:
                SatMainToneSquelchOn = on;
                break;
            default:
                VfoAToneSquelchOn = on;
                break;
        }
    }

    private void SetCurrentToneHz(double hz)
    {
        switch (CurrentToneSlot())
        {
            case SelectedSlot.Sub:
                if (SatelliteMode) SatSubToneHz = hz; else SubToneHz = hz;
                break;
            case SelectedSlot.VfoB:
                VfoBToneHz = hz;
                break;
            case SelectedSlot.Main:
                SatMainToneHz = hz;
                break;
            default:
                VfoAToneHz = hz;
                break;
        }
    }

    private void SetCurrentToneSquelchHz(double hz)
    {
        switch (CurrentToneSlot())
        {
            case SelectedSlot.Sub:
                if (SatelliteMode) SatSubToneSquelchHz = hz; else SubToneSquelchHz = hz;
                break;
            case SelectedSlot.VfoB:
                VfoBToneSquelchHz = hz;
                break;
            case SelectedSlot.Main:
                SatMainToneSquelchHz = hz;
                break;
            default:
                VfoAToneSquelchHz = hz;
                break;
        }
    }

    private byte[] Ack() => [0xFE, 0xFE, 0xE0, CivAddress, 0xFB, 0xFD];

    private byte[] Nak() => [0xFE, 0xFE, 0xE0, CivAddress, 0xFA, 0xFD];

    private byte[] FrequencyReply(long hz)
    {
        var encoded = IcomCivCodec.EncodeSetFrequencyHz(hz);
        return [0xFE, 0xFE, 0xE0, CivAddress, 0x03, encoded[1], encoded[2], encoded[3], encoded[4], encoded[5], 0xFD];
    }

    private byte[] ToggleReply(byte command, byte subCommand, bool on) =>
        [0xFE, 0xFE, 0xE0, CivAddress, command, subCommand, (byte)(on ? 0x01 : 0x00), 0xFD];

    private byte[] DataReply(bool on) =>
        [0xFE, 0xFE, 0xE0, CivAddress, 0x1A, 0x06, (byte)(on ? 0x01 : 0x00), 0x01, 0xFD];

    private byte[] LevelReply(byte sub, int level)
    {
        var (high, low) = IcomCivCodec.EncodeLevel255(level);
        return [0xFE, 0xFE, 0xE0, CivAddress, 0x14, sub, high, low, 0xFD];
    }

    private byte[] OffsetReply(byte high, byte low, TimeSpan offset)
    {
        var absolute = offset.Duration();
        return
        [
            0xFE, 0xFE, 0xE0, CivAddress,
            0x1A, 0x05, high, low,
            IcomCivCodec.EncodeBcdByte(absolute.Hours),
            IcomCivCodec.EncodeBcdByte(absolute.Minutes),
            (byte)(offset < TimeSpan.Zero ? 0x01 : 0x00),
            0xFD
        ];
    }

    private static bool TryDecodeFrequency(ReadOnlySpan<byte> body, out long hz)
    {
        hz = 0;
        if (body.Length < 6)
            return false;

        var frame = new byte[5 + body.Length];
        frame[0] = 0xFE;
        frame[1] = 0xFE;
        frame[2] = 0xE0;
        frame[3] = 0x00;
        body.CopyTo(frame.AsSpan(4));
        frame[^1] = 0xFD;
        frame[4] = 0x03;
        var decoded = IcomCivCodec.DecodeFrequencyFromResponse(frame);
        if (decoded is null)
            return false;
        hz = decoded.Value;
        return true;
    }

    private static int? DecodeLevel(byte high, byte low) =>
        IcomCivCodec.DecodeLevel255FromResponse(
            [0xFE, 0xFE, 0xE0, 0xA2, 0x14, 0x0A, high, low, 0xFD]);

    private static double? DecodeToneHz(byte high, byte low)
    {
        var d0 = (high >> 4) & 0xF;
        var d1 = high & 0xF;
        var d2 = (low >> 4) & 0xF;
        var d3 = low & 0xF;
        if (d0 > 9 || d1 > 9 || d2 > 9 || d3 > 9)
            return null;

        return (d0 * 1000 + d1 * 100 + d2 * 10 + d3) / 10.0;
    }

    private static bool TryDecodeBcd(byte packed, out int value)
    {
        var hi = (packed >> 4) & 0xF;
        var lo = packed & 0xF;
        if (hi > 9 || lo > 9)
        {
            value = 0;
            return false;
        }

        value = hi * 10 + lo;
        return true;
    }
}
