using System.Globalization;
using OscarWatch.Core.Models;

namespace OscarWatch.Core.Services;

public static class SatelliteDatabaseMerger
{
    public static string ModeKey(string satelliteName, string modeType) =>
        $"{satelliteName.Trim()}|{modeType.Trim()}";

    public static SatelliteDatabaseMergePlan BuildPlan(
        IReadOnlyList<SatelliteRadioEntry> localEntries,
        IReadOnlyList<SatelliteRadioEntry> remoteEntries)
    {
        var localByName = IndexByNameAndAliases(localEntries);
        var localByNoradId = IndexByNoradId(localEntries);
        var newSatellites = new List<SatelliteDatabaseNewSatellite>();
        var newModes = new List<SatelliteDatabaseNewMode>();
        var conflicts = new List<SatelliteDatabaseMergeConflict>();
        var noradIdBackfills = new List<SatelliteDatabaseNoradIdBackfill>();
        var preferredNameUpdates = new List<SatelliteDatabasePreferredNameUpdate>();
        var noticeUpdates = new List<SatelliteDatabaseNoticeUpdate>();

        foreach (var remoteEntry in remoteEntries)
        {
            if (string.IsNullOrWhiteSpace(remoteEntry.Name))
                continue;

            var normalizedRemote = CloneEntry(SatelliteDatabaseFile.NormalizeEntry(remoteEntry));
            var localEntry = FindLocalMatch(normalizedRemote, localByNoradId, localByName);
            if (localEntry is null)
            {
                newSatellites.Add(new SatelliteDatabaseNewSatellite { Entry = normalizedRemote });
                continue;
            }

            // Prefer the local preferred name so Apply updates the renamed row,
            // unless the published entry is an official rename (local name listed as an alternative).
            var localName = localEntry.Name.Trim();
            var remoteName = normalizedRemote.Name.Trim();

            if (IsOfficialPreferredNameRename(localName, remoteName, normalizedRemote.AlternativeNames))
            {
                preferredNameUpdates.Add(new SatelliteDatabasePreferredNameUpdate
                {
                    CurrentName = localName,
                    NewPreferredName = remoteName
                });
            }

            if (ShouldUpdateNoradId(localEntry.NoradId, normalizedRemote.NoradId))
            {
                noradIdBackfills.Add(new SatelliteDatabaseNoradIdBackfill
                {
                    SatelliteName = localName,
                    NoradId = normalizedRemote.NoradId!.Trim()
                });
            }

            var localNotices = SatelliteDatabaseFile.NormalizeNotices(localEntry.Notices);
            if (!SatelliteNoticeEvaluator.NoticesEqual(localNotices, normalizedRemote.Notices))
            {
                noticeUpdates.Add(new SatelliteDatabaseNoticeUpdate
                {
                    SatelliteName = localName,
                    Notices = CloneNotices(normalizedRemote.Notices)
                });
            }

            var localModesByType = IndexModesByType(localEntry);
            foreach (var remoteMode in normalizedRemote.Modes)
            {
                if (string.IsNullOrWhiteSpace(remoteMode.Type))
                    continue;

                var typeKey = remoteMode.Type.Trim();
                if (!localModesByType.TryGetValue(typeKey, out var localMode))
                {
                    newModes.Add(new SatelliteDatabaseNewMode
                    {
                        SatelliteName = localName,
                        Mode = CloneMode(remoteMode)
                    });
                    continue;
                }

                if (!ModesEqual(localMode, remoteMode))
                {
                    conflicts.Add(new SatelliteDatabaseMergeConflict
                    {
                        SatelliteName = localName,
                        ModeType = typeKey,
                        LocalMode = CloneMode(localMode),
                        RemoteMode = CloneMode(remoteMode)
                    });
                }
            }
        }

        return new SatelliteDatabaseMergePlan
        {
            NewSatellites = newSatellites,
            NewModes = newModes,
            Conflicts = conflicts,
            NoradIdBackfills = noradIdBackfills,
            PreferredNameUpdates = preferredNameUpdates,
            NoticeUpdates = noticeUpdates
        };
    }

    public static string ModeFingerprint(SatelliteTransponderMode mode) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{mode.DownlinkKHz:F4}|{mode.UplinkKHz:F4}|{mode.DownlinkMode.Trim()}|{mode.UplinkMode.Trim()}|{mode.Doppler.Trim()}|{FingerprintNullable(mode.CtcssHz)}|{FingerprintNullable(mode.CtcssArmHz)}|{FingerprintNullable(mode.DownlinkMinKHz)}|{FingerprintNullable(mode.DownlinkMaxKHz)}|{FingerprintNullable(mode.UplinkMinKHz)}|{FingerprintNullable(mode.UplinkMaxKHz)}");

    public static SatelliteDatabaseMergePlan WithoutAcknowledgedConflicts(
        SatelliteDatabaseMergePlan plan,
        IReadOnlyList<TransponderConflictAcknowledgment> acknowledgments)
    {
        if (acknowledgments.Count == 0 || plan.Conflicts.Count == 0)
            return plan;

        var ackByKey = acknowledgments
            .GroupBy(a => a.Key.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.OrdinalIgnoreCase);

        var conflicts = plan.Conflicts
            .Where(conflict => !IsAcknowledgedConflict(conflict, ackByKey))
            .ToList();

        if (conflicts.Count == plan.Conflicts.Count)
            return plan;

        return new SatelliteDatabaseMergePlan
        {
            NewSatellites = plan.NewSatellites,
            NewModes = plan.NewModes,
            Conflicts = conflicts,
            NoradIdBackfills = plan.NoradIdBackfills,
            PreferredNameUpdates = plan.PreferredNameUpdates,
            NoticeUpdates = plan.NoticeUpdates
        };
    }

    public static List<TransponderConflictAcknowledgment> BuildLocalAcknowledgments(
        SatelliteDatabaseMergePlan plan,
        SatelliteDatabaseMergeSelection selection)
    {
        var acknowledgments = new List<TransponderConflictAcknowledgment>();
        foreach (var conflict in plan.Conflicts)
        {
            if (!selection.AcceptLocalConflictKeys.Contains(conflict.Key))
                continue;

            acknowledgments.Add(new TransponderConflictAcknowledgment
            {
                Key = conflict.Key,
                LocalFingerprint = ModeFingerprint(conflict.LocalMode),
                RemoteFingerprint = ModeFingerprint(conflict.RemoteMode)
            });
        }

        return acknowledgments;
    }

    public static void UpsertLocalAcknowledgments(
        List<TransponderConflictAcknowledgment> existing,
        IEnumerable<TransponderConflictAcknowledgment> additions)
    {
        foreach (var addition in additions)
        {
            var index = existing.FindIndex(a =>
                string.Equals(a.Key, addition.Key, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                existing[index] = addition;
            else
                existing.Add(addition);
        }
    }

    public static void RemoveAcknowledgments(
        List<TransponderConflictAcknowledgment> existing,
        IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            existing.RemoveAll(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static List<SatelliteRadioEntry> Apply(
        IReadOnlyList<SatelliteRadioEntry> localEntries,
        SatelliteDatabaseMergePlan plan,
        SatelliteDatabaseMergeSelection selection)
    {
        var result = localEntries.Select(CloneEntry).ToList();
        var byName = IndexByPrimaryName(result);

        foreach (var addition in plan.NewSatellites)
        {
            if (!selection.AcceptedNewSatelliteKeys.Contains(addition.Key))
                continue;

            if (byName.ContainsKey(addition.Key))
                continue;

            var clone = CloneEntry(addition.Entry);
            result.Add(clone);
            byName[addition.Key] = clone;
        }

        foreach (var addition in plan.NewModes)
        {
            if (!selection.AcceptedNewModeKeys.Contains(addition.Key))
                continue;

            if (!byName.TryGetValue(addition.SatelliteName.Trim(), out var entry))
                continue;

            var modesByType = IndexModesByType(entry);
            if (modesByType.ContainsKey(addition.Mode.Type.Trim()))
                continue;

            entry.Modes.Add(CloneMode(addition.Mode));
        }

        foreach (var conflict in plan.Conflicts)
        {
            if (!selection.AcceptRemoteConflictKeys.Contains(conflict.Key))
                continue;

            if (!byName.TryGetValue(conflict.SatelliteName.Trim(), out var entry))
                continue;

            for (var i = 0; i < entry.Modes.Count; i++)
            {
                if (!string.Equals(entry.Modes[i].Type.Trim(), conflict.ModeType.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;

                entry.Modes[i] = CloneMode(conflict.RemoteMode);
                break;
            }
        }

        foreach (var backfill in plan.NoradIdBackfills)
        {
            if (!byName.TryGetValue(backfill.SatelliteName.Trim(), out var entry))
                continue;

            if (ShouldUpdateNoradId(entry.NoradId, backfill.NoradId))
                entry.NoradId = backfill.NoradId.Trim();
        }

        foreach (var rename in plan.PreferredNameUpdates)
        {
            var currentName = rename.CurrentName.Trim();
            var newName = rename.NewPreferredName.Trim();
            if (!byName.TryGetValue(currentName, out var entry))
                continue;

            if (byName.ContainsKey(newName) && !string.Equals(currentName, newName, StringComparison.OrdinalIgnoreCase))
                continue;

            entry.Name = newName;
            entry.AlternativeNames = SatelliteDatabaseFile.NormalizeAlternativeNames(
                newName,
                ConcatDistinctAliases(entry.AlternativeNames, currentName));
            byName.Remove(currentName);
            byName[newName] = entry;
        }

        foreach (var noticeUpdate in plan.NoticeUpdates)
        {
            if (!byName.TryGetValue(noticeUpdate.SatelliteName.Trim(), out var entry))
                continue;

            entry.Notices = CloneNotices(noticeUpdate.Notices);
            if (entry.Notices is { Count: 0 })
                entry.Notices = null;
        }

        return result
            .Select(SatelliteDatabaseFile.NormalizeEntry)
            .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static bool ModesEqual(SatelliteTransponderMode left, SatelliteTransponderMode right) =>
        NearlyEqual(left.DownlinkKHz, right.DownlinkKHz)
        && NearlyEqual(left.UplinkKHz, right.UplinkKHz)
        && NearlyEqual(left.DownlinkMinKHz, right.DownlinkMinKHz)
        && NearlyEqual(left.DownlinkMaxKHz, right.DownlinkMaxKHz)
        && NearlyEqual(left.UplinkMinKHz, right.UplinkMinKHz)
        && NearlyEqual(left.UplinkMaxKHz, right.UplinkMaxKHz)
        && string.Equals(left.DownlinkMode.Trim(), right.DownlinkMode.Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.UplinkMode.Trim(), right.UplinkMode.Trim(), StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.Doppler.Trim(), right.Doppler.Trim(), StringComparison.OrdinalIgnoreCase)
        && NearlyEqual(left.CtcssHz, right.CtcssHz)
        && NearlyEqual(left.CtcssArmHz, right.CtcssArmHz);

    public static string DescribeMode(SatelliteTransponderMode mode)
    {
        var rx = mode.DownlinkKHz;
        var tx = mode.UplinkKHz;
        var tone = mode.CtcssHz is > 0 ? $", CTCSS {mode.CtcssHz:0.#}" : "";
        var passband = DescribePassband(mode);
        return tx <= 0
            ? $"RX {rx:0.###} kHz · {mode.DownlinkMode}{tone}{passband}"
            : $"TX {tx:0.###} ↑ · RX {rx:0.###} ↓ · {mode.UplinkMode}/{mode.DownlinkMode} · {mode.Doppler}{tone}{passband}";
    }

    private static string DescribePassband(SatelliteTransponderMode mode)
    {
        var parts = new List<string>();
        if (mode.HasDownlinkPassband)
            parts.Add($"RX {mode.DownlinkMinKHz:0.###}–{mode.DownlinkMaxKHz:0.###}");
        if (mode.HasUplinkPassband)
            parts.Add($"TX {mode.UplinkMinKHz:0.###}–{mode.UplinkMaxKHz:0.###}");

        return parts.Count == 0 ? "" : " · " + string.Join(" · ", parts);
    }

    private static SatelliteRadioEntry? FindLocalMatch(
        SatelliteRadioEntry remoteEntry,
        IReadOnlyDictionary<string, SatelliteRadioEntry> localByNoradId,
        IReadOnlyDictionary<string, SatelliteRadioEntry> localByName)
    {
        var remoteNorad = CanonicalNoradId(remoteEntry.NoradId);
        if (remoteNorad is not null && localByNoradId.TryGetValue(remoteNorad, out var byNorad))
            return byNorad;

        if (localByName.TryGetValue(remoteEntry.Name.Trim(), out var byName))
            return byName;

        foreach (var alias in remoteEntry.AlternativeNames ?? [])
        {
            if (string.IsNullOrWhiteSpace(alias))
                continue;

            if (localByName.TryGetValue(alias.Trim(), out var byAlias))
                return byAlias;
        }

        return null;
    }

    private static Dictionary<string, SatelliteRadioEntry> IndexByPrimaryName(IReadOnlyList<SatelliteRadioEntry> entries)
    {
        var map = new Dictionary<string, SatelliteRadioEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Name))
                continue;

            map[entry.Name.Trim()] = entry;
        }

        return map;
    }

    private static Dictionary<string, SatelliteRadioEntry> IndexByNameAndAliases(IReadOnlyList<SatelliteRadioEntry> entries)
    {
        var map = new Dictionary<string, SatelliteRadioEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Name))
                continue;

            map.TryAdd(entry.Name.Trim(), entry);
            foreach (var alias in entry.AlternativeNames ?? [])
            {
                if (string.IsNullOrWhiteSpace(alias))
                    continue;

                map.TryAdd(alias.Trim(), entry);
            }
        }

        return map;
    }

    private static Dictionary<string, SatelliteRadioEntry> IndexByNoradId(IReadOnlyList<SatelliteRadioEntry> entries)
    {
        var map = new Dictionary<string, SatelliteRadioEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var noradId = CanonicalNoradId(entry.NoradId);
            if (noradId is null)
                continue;

            map.TryAdd(noradId, entry);
        }

        return map;
    }

    private static string? CanonicalNoradId(string? noradId) =>
        SatelliteDatabaseFile.NormalizeNoradId(noradId) is { } normalized
        && SatelliteDatabaseFile.IsValidNoradId(normalized)
            ? normalized
            : null;

    private static Dictionary<string, SatelliteTransponderMode> IndexModesByType(SatelliteRadioEntry entry)
    {
        var map = new Dictionary<string, SatelliteTransponderMode>(StringComparer.OrdinalIgnoreCase);
        foreach (var mode in entry.Modes)
        {
            if (string.IsNullOrWhiteSpace(mode.Type))
                continue;

            map[mode.Type.Trim()] = mode;
        }

        return map;
    }

    private static bool NearlyEqual(double? left, double? right)
    {
        if (left is null && right is null)
            return true;

        if (left is null || right is null)
            return false;

        return Math.Abs(left.Value - right.Value) < 0.0001;
    }

    private static bool NearlyEqual(double left, double right) =>
        Math.Abs(left - right) < 0.0001;

    private static string FingerprintNullable(double? value) =>
        value.HasValue ? value.Value.ToString("F4", CultureInfo.InvariantCulture) : "";

    private static bool IsAcknowledgedConflict(
        SatelliteDatabaseMergeConflict conflict,
        IReadOnlyDictionary<string, TransponderConflictAcknowledgment> acknowledgments)
    {
        if (!acknowledgments.TryGetValue(conflict.Key, out var acknowledgment))
            return false;

        return string.Equals(acknowledgment.LocalFingerprint, ModeFingerprint(conflict.LocalMode), StringComparison.Ordinal)
            && string.Equals(acknowledgment.RemoteFingerprint, ModeFingerprint(conflict.RemoteMode), StringComparison.Ordinal);
    }

    /// <summary>
    /// Fill a missing local NORAD ID, or replace a stale one when the published catalogue ID changed
    /// (for example UNNE-1B 100948 → SO-131 101101).
    /// </summary>
    private static bool ShouldUpdateNoradId(string? localNoradId, string? remoteNoradId)
    {
        if (string.IsNullOrWhiteSpace(remoteNoradId))
            return false;

        if (string.IsNullOrWhiteSpace(localNoradId))
            return true;

        var localCanonical = CanonicalNoradId(localNoradId);
        var remoteCanonical = CanonicalNoradId(remoteNoradId);
        if (localCanonical is null || remoteCanonical is null)
            return !string.Equals(localNoradId.Trim(), remoteNoradId.Trim(), StringComparison.OrdinalIgnoreCase);

        return !string.Equals(localCanonical, remoteCanonical, StringComparison.Ordinal);
    }

    /// <summary>
    /// True when the published entry renamed the spacecraft and kept the local preferred name as an alias.
    /// </summary>
    private static bool IsOfficialPreferredNameRename(
        string localName,
        string remoteName,
        IReadOnlyList<string>? remoteAlternativeNames)
    {
        if (string.Equals(localName, remoteName, StringComparison.OrdinalIgnoreCase))
            return false;

        foreach (var alias in remoteAlternativeNames ?? [])
        {
            if (string.Equals(alias?.Trim(), localName, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static IEnumerable<string> ConcatDistinctAliases(
        IEnumerable<string>? existing,
        string additional)
    {
        if (existing is not null)
        {
            foreach (var alias in existing)
                yield return alias;
        }

        yield return additional;
    }

    private static SatelliteRadioEntry CloneEntry(SatelliteRadioEntry source) =>
        new()
        {
            Name = source.Name,
            NoradId = source.NoradId,
            DownlinkMinKHz = source.DownlinkMinKHz,
            DownlinkMaxKHz = source.DownlinkMaxKHz,
            UplinkMinKHz = source.UplinkMinKHz,
            UplinkMaxKHz = source.UplinkMaxKHz,
            AlternativeNames = source.AlternativeNames?.ToList() ?? [],
            Notices = CloneNotices(source.Notices),
            Modes = source.Modes.Select(CloneMode).ToList()
        };

    private static SatelliteTransponderMode CloneMode(SatelliteTransponderMode source) =>
        new()
        {
            Type = source.Type,
            DownlinkKHz = source.DownlinkKHz,
            UplinkKHz = source.UplinkKHz,
            DownlinkMinKHz = source.DownlinkMinKHz,
            DownlinkMaxKHz = source.DownlinkMaxKHz,
            UplinkMinKHz = source.UplinkMinKHz,
            UplinkMaxKHz = source.UplinkMaxKHz,
            DownlinkMode = source.DownlinkMode,
            UplinkMode = source.UplinkMode,
            Doppler = source.Doppler,
            CtcssHz = source.CtcssHz,
            CtcssArmHz = source.CtcssArmHz,
            SstvModes = source.SstvModes?.ToList()
        };

    private static List<SatelliteOperatingNotice> CloneNotices(
        IReadOnlyList<SatelliteOperatingNotice>? notices)
    {
        if (notices is null || notices.Count == 0)
            return [];

        return notices.Select(CloneNotice).ToList();
    }

    private static SatelliteOperatingNotice CloneNotice(SatelliteOperatingNotice source) =>
        new()
        {
            Message = source.Message,
            DaysOfWeekUtc = source.DaysOfWeekUtc?.ToList(),
            ModeTypes = source.ModeTypes?.ToList(),
            WeeksOfMonth = source.WeeksOfMonth?.ToList()
        };
}
