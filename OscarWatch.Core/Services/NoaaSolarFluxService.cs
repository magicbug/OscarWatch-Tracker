using System.Globalization;
using System.Text.Json;
using OscarWatch.Core.Eme;
using OscarWatch.Core.Net;

namespace OscarWatch.Core.Services;

/// <summary>
/// Downloads daily 10.7 cm solar flux from NOAA SWPC, caches it in <see cref="Models.EmeSettings"/>, and falls
/// back to the last cached value (or 120 SFU) when offline.
/// </summary>
public sealed class NoaaSolarFluxService : ISolarFluxService
{
    public const string DefaultUrl = "https://services.swpc.noaa.gov/products/summary/10cm-flux.json";
    public static readonly TimeSpan RefreshInterval = TimeSpan.FromHours(24);

    private readonly ISettingsService _settings;
    private readonly HttpClient _httpClient;
    private readonly Func<DateTime> _utcNow;
    private readonly string _endpointUrl;
    private readonly object _gate = new();
    private Task<SolarFluxFetchResult>? _inFlight;

    public NoaaSolarFluxService(
        ISettingsService settings,
        HttpClient? httpClient = null,
        Func<DateTime>? utcNow = null,
        string endpointUrl = DefaultUrl)
    {
        _settings = settings;
        _httpClient = httpClient ?? OscarWatchHttpClients.Create(TimeSpan.FromSeconds(15));
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _endpointUrl = endpointUrl;
    }

    public SolarFluxInfo Current => _settings.Current.Eme.EffectiveSolarFlux();

    public event EventHandler? Updated;

    public Task<SolarFluxFetchResult> EnsureFreshAsync(CancellationToken cancellationToken = default)
    {
        var eme = _settings.Current.Eme;
        if (eme.UseManualSolarFlux)
            return Task.FromResult(new SolarFluxFetchResult(true, eme.EffectiveSolarFlux()));

        var now = _utcNow();
        if (eme.CachedSolarFluxSfu is { } cached
            && double.IsFinite(cached)
            && eme.CachedSolarFluxFetchedUtc is { } fetchedUtc
            && now >= fetchedUtc
            && now - fetchedUtc < RefreshInterval)
        {
            return Task.FromResult(new SolarFluxFetchResult(true, eme.EffectiveSolarFlux()));
        }

        return RefreshAsync(cancellationToken);
    }

    public Task<SolarFluxFetchResult> RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (cancellationToken.CanBeCanceled)
            return FetchCoreAsync(cancellationToken);

        lock (_gate)
        {
            if (_inFlight is { IsCompleted: false } running)
                return running;

            var task = FetchCoreAsync(CancellationToken.None);
            _inFlight = task;
            return task;
        }
    }

    private async Task<SolarFluxFetchResult> FetchCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient
                .GetAsync(_endpointUrl, HttpCompletionOption.ResponseContentRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!TryParseJson(json, out var fluxSfu, out var observedUtc))
                return new SolarFluxFetchResult(false, Current, "Unexpected response from NOAA SWPC.");

            var now = _utcNow();
            var clamped = SolarFluxInfo.Clamp(fluxSfu);
            var eme = _settings.Current.Eme;
            eme.CachedSolarFluxSfu = clamped;
            eme.CachedSolarFluxObservedUtc = observedUtc;
            eme.CachedSolarFluxFetchedUtc = now;
            _settings.RequestSave();

            Updated?.Invoke(this, EventArgs.Empty);
            return new SolarFluxFetchResult(true, eme.EffectiveSolarFlux());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SolarFluxFetchResult(false, Current, ex.Message);
        }
    }

    /// <summary>
    /// Parses NOAA SWPC 10.7 cm flux JSON, supporting both array and single-object payloads and numeric or string values.
    /// </summary>
    public static bool TryParseJson(string? json, out double fluxSfu, out DateTime? observedUtc)
    {
        fluxSfu = 0.0;
        observedUtc = null;
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
                return TryReadEntry(root, out fluxSfu, out observedUtc);

            if (root.ValueKind == JsonValueKind.Array)
            {
                for (var i = root.GetArrayLength() - 1; i >= 0; i--)
                {
                    if (TryReadEntry(root[i], out fluxSfu, out observedUtc))
                        return true;
                }
            }

            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryReadEntry(JsonElement element, out double fluxSfu, out DateTime? observedUtc)
    {
        fluxSfu = 0.0;
        observedUtc = null;
        if (element.ValueKind != JsonValueKind.Object)
            return false;

        if (!TryGetPropertyCaseInsensitive(element, "flux", out var fluxProp))
            return false;

        double parsed;
        if (fluxProp.ValueKind == JsonValueKind.Number)
        {
            if (!fluxProp.TryGetDouble(out parsed))
                return false;
        }
        else if (fluxProp.ValueKind == JsonValueKind.String)
        {
            if (!double.TryParse(fluxProp.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out parsed))
                return false;
        }
        else
        {
            return false;
        }

        if (!double.IsFinite(parsed) || parsed <= 0.0)
            return false;

        fluxSfu = parsed;

        if ((TryGetPropertyCaseInsensitive(element, "time_tag", out var timeProp)
                || TryGetPropertyCaseInsensitive(element, "TimeStamp", out timeProp))
            && timeProp.ValueKind == JsonValueKind.String
            && DateTime.TryParse(
                timeProp.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsedTime))
        {
            observedUtc = DateTime.SpecifyKind(parsedTime, DateTimeKind.Utc);
        }

        return true;
    }

    private static bool TryGetPropertyCaseInsensitive(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value))
            return true;

        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
