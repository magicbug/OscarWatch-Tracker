namespace OscarWatch.Core.Models;

/// <summary>
/// Pre-sorted, clamped snapshot of a <see cref="HorizonMask"/> for zero-allocation O(log N) lookups.
/// </summary>
public readonly struct CompiledHorizonMask
{
    private readonly (double AzimuthDeg, double ElevationDeg)[]? _points;

    internal CompiledHorizonMask((double AzimuthDeg, double ElevationDeg)[]? points)
    {
        _points = points;
    }

    public bool HasPoints => _points is { Length: > 0 };

    public double ElevationAt(double azimuthDeg)
    {
        var points = _points;
        if (points is null || points.Length == 0)
            return 0;
        if (points.Length == 1)
            return points[0].ElevationDeg;

        var az = HorizonMask.NormalizeAzimuth(azimuthDeg);
        var lastIndex = points.Length - 1;
        var firstAz = points[0].AzimuthDeg;
        var lastAz = points[lastIndex].AzimuthDeg;

        // Wrap across 0°/360° between last point and first point + 360°.
        if (az < firstAz || az > lastAz)
        {
            var a = points[lastIndex];
            var b = points[0];
            var span = (b.AzimuthDeg + 360.0) - a.AzimuthDeg;
            var azAdj = az >= a.AzimuthDeg ? az : az + 360.0;
            var t = span <= 1e-9 ? 0 : Math.Clamp((azAdj - a.AzimuthDeg) / span, 0, 1);
            return a.ElevationDeg + t * (b.ElevationDeg - a.ElevationDeg);
        }

        if (az == lastAz)
            return points[lastIndex].ElevationDeg;

        // Binary search for largest index lo where points[lo].AzimuthDeg <= az.
        var lo = 0;
        var hi = lastIndex;
        while (lo + 1 < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (points[mid].AzimuthDeg <= az)
                lo = mid;
            else
                hi = mid;
        }

        var segA = points[lo];
        var segB = points[lo + 1];
        var segSpan = segB.AzimuthDeg - segA.AzimuthDeg;
        var segT = segSpan <= 1e-9 ? 0 : Math.Clamp((az - segA.AzimuthDeg) / segSpan, 0, 1);
        return segA.ElevationDeg + segT * (segB.ElevationDeg - segA.ElevationDeg);
    }

    public double EffectiveFloor(double azimuthDeg, double minimumElevationDeg) =>
        Math.Max(minimumElevationDeg, ElevationAt(azimuthDeg));
}

/// <summary>
/// Per-station azimuth→elevation skyline. Empty points means unused (scalar min elevation only).
/// </summary>
public sealed class HorizonMask
{
    private volatile CacheSnapshot? _cache;

    public List<HorizonMaskPoint> Points { get; set; } = [];

    public bool HasPoints => Points.Count > 0;

    /// <summary>Returns a thread-safe, zero-allocation compiled lookup snapshot of the current points.</summary>
    public CompiledHorizonMask Compile()
    {
        var points = Points;
        if (points.Count == 0)
            return default;

        var cached = _cache;
        if (cached is not null && cached.Matches(points))
            return cached.Compiled;

        var snapshot = BuildSnapshot(points);
        _cache = snapshot;
        return snapshot.Compiled;
    }

    /// <summary>Obstruction elevation at <paramref name="azimuthDeg"/>; empty mask returns 0.</summary>
    public double ElevationAt(double azimuthDeg)
    {
        if (Points.Count == 0)
            return 0;

        return Compile().ElevationAt(azimuthDeg);
    }

    public double EffectiveFloor(double azimuthDeg, double minimumElevationDeg) =>
        Math.Max(minimumElevationDeg, ElevationAt(azimuthDeg));

    /// <summary>Sort by azimuth, clamp ranges, merge duplicate azimuths (keep last).</summary>
    public void Normalize()
    {
        var compiled = BuildSortedClampedArray(Points);
        var normalized = new List<HorizonMaskPoint>(compiled.Length);
        for (var i = 0; i < compiled.Length; i++)
            normalized.Add(new HorizonMaskPoint(compiled[i].AzimuthDeg, compiled[i].ElevationDeg));

        Points = normalized;
        _cache = BuildSnapshot(normalized, compiled);
    }

    public HorizonMask Clone()
    {
        var copy = new HorizonMask();
        foreach (var p in Points)
            copy.Points.Add(new HorizonMaskPoint(p.AzimuthDeg, p.ElevationDeg));
        return copy;
    }

    internal static double NormalizeAzimuth(double azimuthDeg)
    {
        var az = azimuthDeg % 360.0;
        if (az < 0)
            az += 360.0;
        // Treat 360 as 0 for stable keys.
        if (az >= 360.0 - 1e-9)
            az = 0;
        return az;
    }

    private static CacheSnapshot BuildSnapshot(
        List<HorizonMaskPoint> points,
        (double AzimuthDeg, double ElevationDeg)[]? precompiled = null)
    {
        var count = points.Count;
        var refs = new HorizonMaskPoint[count];
        var versions = new int[count];
        for (var i = 0; i < count; i++)
        {
            var p = points[i];
            refs[i] = p;
            versions[i] = p.Version;
        }

        var compiled = precompiled ?? BuildSortedClampedArray(points);
        return new CacheSnapshot(points, refs, versions, new CompiledHorizonMask(compiled));
    }

    private static (double AzimuthDeg, double ElevationDeg)[] BuildSortedClampedArray(List<HorizonMaskPoint> points)
    {
        var count = points.Count;
        if (count == 0)
            return [];

        if (count == 1)
        {
            var p = points[0];
            return [(NormalizeAzimuth(p.AzimuthDeg), Math.Clamp(p.ElevationDeg, 0, 90))];
        }

        var entries = new (double Az, double El, int Order)[count];
        for (var i = 0; i < count; i++)
        {
            var p = points[i];
            entries[i] = (NormalizeAzimuth(p.AzimuthDeg), Math.Clamp(p.ElevationDeg, 0, 90), i);
        }

        Array.Sort(entries, static (a, b) =>
        {
            var cmp = a.Az.CompareTo(b.Az);
            return cmp != 0 ? cmp : a.Order.CompareTo(b.Order);
        });

        // Collapse duplicate azimuths preserving last-wins semantics (matching SortedDictionary).
        var uniqueCount = 0;
        for (var i = 0; i < count; i++)
        {
            var az = entries[i].Az;
            var el = entries[i].El;
            if (uniqueCount > 0 && entries[uniqueCount - 1].Az == az)
            {
                entries[uniqueCount - 1] = (az, el, entries[i].Order);
            }
            else
            {
                entries[uniqueCount++] = (az, el, entries[i].Order);
            }
        }

        var result = new (double AzimuthDeg, double ElevationDeg)[uniqueCount];
        for (var i = 0; i < uniqueCount; i++)
            result[i] = (entries[i].Az, entries[i].El);

        return result;
    }

    private sealed class CacheSnapshot
    {
        private readonly List<HorizonMaskPoint> _sourceList;
        private readonly HorizonMaskPoint[] _sourceRefs;
        private readonly int[] _sourceVersions;

        public CompiledHorizonMask Compiled { get; }

        public CacheSnapshot(
            List<HorizonMaskPoint> sourceList,
            HorizonMaskPoint[] sourceRefs,
            int[] sourceVersions,
            CompiledHorizonMask compiled)
        {
            _sourceList = sourceList;
            _sourceRefs = sourceRefs;
            _sourceVersions = sourceVersions;
            Compiled = compiled;
        }

        public bool Matches(List<HorizonMaskPoint> points)
        {
            if (!ReferenceEquals(_sourceList, points) || _sourceRefs.Length != points.Count)
                return false;

            for (var i = 0; i < _sourceRefs.Length; i++)
            {
                var p = points[i];
                if (!ReferenceEquals(p, _sourceRefs[i]) || p.Version != _sourceVersions[i])
                    return false;
            }

            return true;
        }
    }
}
