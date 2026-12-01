namespace OscarWatch.Controls;

/// <summary>Pixel pose for a chevron on a sky-plot pass path (unit direction <see cref="Dx"/>/<see cref="Dy"/>).</summary>
internal readonly record struct SkyPlotPathArrowPose(double X, double Y, double Dx, double Dy);

/// <summary>
/// Places AOS-to-LOS direction chevrons along projected sky-plot path samples.
/// Null entries in the projected list break the polyline into separate segments.
/// </summary>
internal static class SkyPlotPathArrows
{
    public const double EndInsetPx = 14;
    public const double MinUsableLengthPx = 22;
    public const double SpacingPx = 56;
    public const int MaxArrows = 4;
    public const double MarkerClearancePx = 14;

    private const double ClearanceSearchStepPx = 4;
    private const double ClearanceSearchRadiusPx = 28;

    public static IReadOnlyList<SkyPlotPathArrowPose> Place(
        IReadOnlyList<(double X, double Y)?> projected,
        IReadOnlyList<(double X, double Y)>? avoidMarkers = null)
    {
        if (projected is not { Count: >= 2 })
            return [];

        var poses = new List<SkyPlotPathArrowPose>();
        var runStart = -1;

        for (var i = 0; i <= projected.Count; i++)
        {
            var isPoint = i < projected.Count && projected[i] is not null;
            if (isPoint)
            {
                if (runStart < 0)
                    runStart = i;
                continue;
            }

            if (runStart >= 0 && i - runStart >= 2)
                PlaceOnSegment(projected, runStart, i - 1, avoidMarkers, poses);

            runStart = -1;
        }

        return poses;
    }

    private static void PlaceOnSegment(
        IReadOnlyList<(double X, double Y)?> projected,
        int startIndex,
        int endIndex,
        IReadOnlyList<(double X, double Y)>? avoidMarkers,
        List<SkyPlotPathArrowPose> poses)
    {
        var points = new List<(double X, double Y)>(endIndex - startIndex + 1);
        for (var i = startIndex; i <= endIndex; i++)
            points.Add(projected[i]!.Value);

        var lengths = new double[points.Count];
        var total = 0.0;
        for (var i = 1; i < points.Count; i++)
        {
            var dx = points[i].X - points[i - 1].X;
            var dy = points[i].Y - points[i - 1].Y;
            total += Math.Sqrt(dx * dx + dy * dy);
            lengths[i] = total;
        }

        var usableStart = EndInsetPx;
        var usableEnd = total - EndInsetPx;
        var usableLength = usableEnd - usableStart;
        if (usableLength < MinUsableLengthPx)
            return;

        var count = Math.Clamp((int)Math.Floor(usableLength / SpacingPx), 1, MaxArrows);
        var candidates = new List<SkyPlotPathArrowPose>(count);

        for (var i = 0; i < count; i++)
        {
            var distance = usableStart + usableLength * (i + 0.5) / count;
            if (!TryPoseAt(points, lengths, distance, out var pose))
                continue;

            if (TryClearMarkers(points, lengths, usableStart, usableEnd, pose, avoidMarkers, out var cleared))
                candidates.Add(cleared);
        }

        if (candidates.Count == 0
            && usableLength >= MinUsableLengthPx
            && TryFindAnyClearPose(points, lengths, usableStart, usableEnd, avoidMarkers, out var fallback))
        {
            candidates.Add(fallback);
        }

        poses.AddRange(candidates);
    }

    private static bool TryClearMarkers(
        IReadOnlyList<(double X, double Y)> points,
        IReadOnlyList<double> lengths,
        double usableStart,
        double usableEnd,
        SkyPlotPathArrowPose pose,
        IReadOnlyList<(double X, double Y)>? avoidMarkers,
        out SkyPlotPathArrowPose cleared)
    {
        if (IsClear(pose.X, pose.Y, avoidMarkers))
        {
            cleared = pose;
            return true;
        }

        // Walk outward from the ideal distance along the usable span.
        if (!TryDistanceOf(points, lengths, pose.X, pose.Y, out var centreDistance))
            centreDistance = (usableStart + usableEnd) * 0.5;

        for (var offset = ClearanceSearchStepPx; offset <= ClearanceSearchRadiusPx; offset += ClearanceSearchStepPx)
        {
            foreach (var distance in new[] { centreDistance - offset, centreDistance + offset })
            {
                if (distance < usableStart || distance > usableEnd)
                    continue;

                if (!TryPoseAt(points, lengths, distance, out var candidate))
                    continue;

                if (!IsClear(candidate.X, candidate.Y, avoidMarkers))
                    continue;

                cleared = candidate;
                return true;
            }
        }

        cleared = default;
        return false;
    }

    private static bool TryFindAnyClearPose(
        IReadOnlyList<(double X, double Y)> points,
        IReadOnlyList<double> lengths,
        double usableStart,
        double usableEnd,
        IReadOnlyList<(double X, double Y)>? avoidMarkers,
        out SkyPlotPathArrowPose pose)
    {
        for (var distance = usableStart; distance <= usableEnd; distance += ClearanceSearchStepPx)
        {
            if (!TryPoseAt(points, lengths, distance, out var candidate))
                continue;

            if (!IsClear(candidate.X, candidate.Y, avoidMarkers))
                continue;

            pose = candidate;
            return true;
        }

        pose = default;
        return false;
    }

    private static bool IsClear(double x, double y, IReadOnlyList<(double X, double Y)>? avoidMarkers)
    {
        if (avoidMarkers is not { Count: > 0 })
            return true;

        var clearanceSq = MarkerClearancePx * MarkerClearancePx;
        for (var i = 0; i < avoidMarkers.Count; i++)
        {
            var dx = x - avoidMarkers[i].X;
            var dy = y - avoidMarkers[i].Y;
            if (dx * dx + dy * dy < clearanceSq)
                return false;
        }

        return true;
    }

    private static bool TryPoseAt(
        IReadOnlyList<(double X, double Y)> points,
        IReadOnlyList<double> lengths,
        double distance,
        out SkyPlotPathArrowPose pose)
    {
        for (var i = 1; i < points.Count; i++)
        {
            if (lengths[i] + 1e-9 < distance)
                continue;

            var segmentStart = lengths[i - 1];
            var segmentLength = lengths[i] - segmentStart;
            if (segmentLength < 1e-6)
            {
                pose = default;
                return false;
            }

            var t = (distance - segmentStart) / segmentLength;
            var ax = points[i - 1].X;
            var ay = points[i - 1].Y;
            var bx = points[i].X;
            var by = points[i].Y;
            var dx = bx - ax;
            var dy = by - ay;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-6)
            {
                pose = default;
                return false;
            }

            pose = new SkyPlotPathArrowPose(ax + dx * t, ay + dy * t, dx / len, dy / len);
            return true;
        }

        pose = default;
        return false;
    }

    private static bool TryDistanceOf(
        IReadOnlyList<(double X, double Y)> points,
        IReadOnlyList<double> lengths,
        double x,
        double y,
        out double distance)
    {
        var bestDistSq = double.MaxValue;
        distance = 0;

        for (var i = 1; i < points.Count; i++)
        {
            var ax = points[i - 1].X;
            var ay = points[i - 1].Y;
            var bx = points[i].X;
            var by = points[i].Y;
            var abx = bx - ax;
            var aby = by - ay;
            var abLenSq = abx * abx + aby * aby;
            if (abLenSq < 1e-12)
                continue;

            var t = Math.Clamp(((x - ax) * abx + (y - ay) * aby) / abLenSq, 0, 1);
            var px = ax + abx * t;
            var py = ay + aby * t;
            var dx = x - px;
            var dy = y - py;
            var distSq = dx * dx + dy * dy;
            if (distSq >= bestDistSq)
                continue;

            bestDistSq = distSq;
            distance = lengths[i - 1] + Math.Sqrt(abLenSq) * t;
        }

        return bestDistSq < double.MaxValue;
    }
}
