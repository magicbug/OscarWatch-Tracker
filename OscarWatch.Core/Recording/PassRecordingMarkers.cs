using OscarWatch.Core.Models;

namespace OscarWatch.Core.Recording;

public enum PassRecordingMarkerKind
{
    PredictedAos,
    PredictedLos,
    Qso,
    Transmitter
}

public sealed record PassRecordingMarker(
    PassRecordingMarkerKind Kind,
    DateTime Utc,
    double? SecondsFromStart,
    bool BeforeRecording,
    string Title,
    string Detail);

public static class PassRecordingMarkerBuilder
{
    public static IReadOnlyList<PassRecordingMarker> Build(
        PassRecordingTimeWindow window,
        PassRecordingSidecar? sidecar,
        IEnumerable<QsoRecord> qsos,
        string satelliteDisplayName)
    {
        var markers = new List<PassRecordingMarker>();

        if (sidecar is not null)
        {
            if (sidecar.PredictedAosUtc is { } aos)
            {
                var seconds = PassRecordingTimeAlignment.SecondsFromStart(window, aos, allowBeforeStart: true);
                markers.Add(new PassRecordingMarker(
                    PassRecordingMarkerKind.PredictedAos,
                    aos.ToUniversalTime(),
                    seconds is >= 0 ? seconds : seconds,
                    BeforeRecording: seconds is < 0,
                    Title: "Predicted AOS",
                    Detail: ""));
            }

            if (sidecar.PredictedLosUtc is { } los)
            {
                var seconds = PassRecordingTimeAlignment.SecondsFromStart(window, los);
                if (seconds is not null)
                {
                    markers.Add(new PassRecordingMarker(
                        PassRecordingMarkerKind.PredictedLos,
                        los.ToUniversalTime(),
                        seconds,
                        BeforeRecording: false,
                        Title: "Predicted LOS",
                        Detail: ""));
                }
            }

            foreach (var evt in sidecar.Events)
            {
                var seconds = PassRecordingTimeAlignment.SecondsFromStart(window, evt.Utc);
                if (seconds is null)
                    continue;

                var label = string.IsNullOrWhiteSpace(evt.ModeType)
                    ? $"{evt.UplinkMode}/{evt.DownlinkMode}".Trim('/')
                    : evt.ModeType;
                if (string.IsNullOrWhiteSpace(label))
                    label = "Transmitter";

                var detail = FormatFrequencyDetail(evt);
                markers.Add(new PassRecordingMarker(
                    PassRecordingMarkerKind.Transmitter,
                    evt.Utc.ToUniversalTime(),
                    seconds,
                    BeforeRecording: false,
                    Title: label,
                    Detail: detail));
            }
        }

        foreach (var qso in qsos)
        {
            if (!PassRecordingFileNameParser.SatelliteNamesMatch(qso.SatName, satelliteDisplayName)
                && !PassRecordingFileNameParser.SatelliteNamesMatch(qso.SatName, sidecar?.SatelliteName))
            {
                // Also accept exact display match when the file stem could not be parsed.
                if (!string.Equals(qso.SatName, satelliteDisplayName, StringComparison.OrdinalIgnoreCase))
                    continue;
            }

            var seconds = PassRecordingTimeAlignment.SecondsFromStart(window, qso.QsoUtc);
            if (seconds is null)
                continue;

            var mode = string.IsNullOrWhiteSpace(qso.Mode) ? qso.ModeRx : qso.Mode;
            var freq = qso.FreqRxHz > 0 ? qso.FreqRxHz : qso.FreqHz;
            var detail = string.IsNullOrWhiteSpace(mode)
                ? FormatHz(freq)
                : $"{mode}  {FormatHz(freq)}".Trim();

            markers.Add(new PassRecordingMarker(
                PassRecordingMarkerKind.Qso,
                qso.QsoUtc.ToUniversalTime(),
                seconds,
                BeforeRecording: false,
                Title: qso.Call,
                Detail: detail));
        }

        return markers
            .OrderBy(m => m.Utc)
            .ToList();
    }

    private static string FormatFrequencyDetail(PassRecordingTransmitterEvent evt)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(evt.UplinkMode) || !string.IsNullOrWhiteSpace(evt.DownlinkMode))
            parts.Add($"{evt.UplinkMode}/{evt.DownlinkMode}".Trim('/'));
        if (evt.DownlinkKHz > 0)
            parts.Add($"{evt.DownlinkKHz / 1000.0:0.###} MHz");
        return string.Join("  ", parts);
    }

    private static string FormatHz(long hz)
    {
        if (hz <= 0)
            return "";
        return $"{hz / 1_000_000.0:0.000} MHz";
    }
}
