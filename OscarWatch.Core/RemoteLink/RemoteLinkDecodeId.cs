using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OscarWatch.Core.Ft4;

namespace OscarWatch.Core.RemoteLink;

public static class RemoteLinkDecodeId
{
    public static string Create(Ft4DecodedMessage message, int occurrence)
    {
        var key = string.Create(
            CultureInfo.InvariantCulture,
            $"{message.SlotUtc.Ticks}|{message.Text}|{message.FreqHz:0.###}|{message.IsOwnEcho}|{message.IsTransmitted}|{occurrence}");
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    public static List<RemoteLinkDecode> Map(IReadOnlyList<Ft4DecodedMessage> newestFirst, string? stationCallsign)
    {
        var occurrences = Occurrences(newestFirst);
        var list = new List<RemoteLinkDecode>(newestFirst.Count);
        var mine = NormalizeCall(stationCallsign);
        for (var i = 0; i < newestFirst.Count; i++)
        {
            var message = newestFirst[i];
            var occurrence = occurrences[i];
            var slot = message.SlotUtc.Kind == DateTimeKind.Local
                ? message.SlotUtc.ToUniversalTime()
                : DateTime.SpecifyKind(message.SlotUtc, DateTimeKind.Utc);
            list.Add(new RemoteLinkDecode
            {
                Id = Create(message, occurrence),
                SlotUtc = RemoteLinkProtocol.FormatUtc(slot),
                Text = message.Text ?? "",
                FreqHz = message.FreqHz,
                TimeSec = message.TimeSec,
                DtSec = message.DisplayDtSec(wsjtxConvention: true),
                SnrDb = message.SnrDb,
                CallTo = message.CallTo,
                CallDe = message.CallDe,
                Extra = message.Extra,
                IsOwnEcho = message.IsOwnEcho,
                IsTransmitted = message.IsTransmitted,
                IsApriori = message.IsApriori,
                IsRejected = message.IsRejected,
                AddressedToMe = mine.Length > 0 && string.Equals(NormalizeCall(message.CallTo), mine, StringComparison.Ordinal)
            });
        }

        return list;
    }

    public static bool TryFind(
        IReadOnlyList<Ft4DecodedMessage> newestFirst,
        string? decodeId,
        out Ft4DecodedMessage message)
    {
        message = null!;
        if (string.IsNullOrWhiteSpace(decodeId))
            return false;

        var occurrences = Occurrences(newestFirst);
        for (var i = 0; i < newestFirst.Count; i++)
        {
            var candidate = newestFirst[i];
            if (string.Equals(Create(candidate, occurrences[i]), decodeId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                message = candidate;
                return true;
            }
        }

        return false;
    }

    /// <summary>Count duplicates from the oldest row so an existing decode keeps its id.</summary>
    private static int[] Occurrences(IReadOnlyList<Ft4DecodedMessage> newestFirst)
    {
        var occurrences = new int[newestFirst.Count];
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = newestFirst.Count - 1; i >= 0; i--)
        {
            var message = newestFirst[i];
            var key = string.Create(
                CultureInfo.InvariantCulture,
                $"{message.SlotUtc.Ticks}|{message.Text}|{message.FreqHz:0.###}|{message.IsOwnEcho}|{message.IsTransmitted}");
            seen.TryGetValue(key, out var occurrence);
            occurrences[i] = occurrence;
            seen[key] = occurrence + 1;
        }

        return occurrences;
    }

    private static string NormalizeCall(string? call)
    {
        var text = (call ?? "").Trim().ToUpperInvariant();
        if (text.Length >= 2 && text[0] == '<' && text[^1] == '>')
            text = text[1..^1];
        return text;
    }
}
