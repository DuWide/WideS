using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace DevCockpit;

public sealed class HubLiveSnapshot
{
    public double? TemperatureC { get; set; }
    public int? WeatherCode { get; set; }
    public double? WindKmh { get; set; }
    public DateTime? WeatherUpdatedUtc { get; set; }

    public double? UsdToKzt { get; set; }
    public DateTime? RateUpdatedUtc { get; set; }

    public string WeatherLabel()
    {
        if (TemperatureC is null) return "Атырау · нет сети";
        var temp = Math.Round(TemperatureC.Value);
        var sign = temp > 0 ? "+" : "";
        return $"Атырау {sign}{temp:0}°C · {DescribeWeatherCode(WeatherCode ?? 0)}";
    }

    public string RateLabel() =>
        UsdToKzt is > 0 ? $"$1 = {UsdToKzt.Value:0.0} ₸" : "USD/KZT · —";

    private static string DescribeWeatherCode(int code) => code switch
    {
        0 => "Ясно",
        1 or 2 => "Малооблачно",
        3 => "Пасмурно",
        45 or 48 => "Туман",
        51 or 53 or 55 or 56 or 57 => "Морось",
        61 or 63 or 65 or 66 or 67 or 80 or 81 or 82 => "Дождь",
        71 or 73 or 75 or 77 or 85 or 86 => "Снег",
        95 or 96 or 99 => "Гроза",
        _ => "Переменно"
    };
}

/// <summary>
/// 3.0: лёгкий фоновый загрузчик погоды в Атырау (Open-Meteo) и курса USD→KZT с локальным кэшем и fallback.
/// </summary>
public static class HubDataService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };
    private static readonly TimeSpan WeatherTtl = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan RateTtl = TimeSpan.FromMinutes(60);
    private static HubLiveSnapshot? _cached;

    public static HubLiveSnapshot LoadCached()
    {
        if (_cached is not null) return _cached;
        try
        {
            if (File.Exists(AppPaths.HubCacheJson))
            {
                var json = File.ReadAllText(AppPaths.HubCacheJson);
                _cached = JsonSerializer.Deserialize<HubLiveSnapshot>(json) ?? new HubLiveSnapshot();
                return _cached;
            }
        }
        catch { }

        _cached = new HubLiveSnapshot();
        return _cached;
    }

    public static async Task<HubLiveSnapshot> RefreshAsync(bool force = false)
    {
        var snap = LoadCached();
        var now = DateTime.UtcNow;
        var changed = false;

        var needWeather = force || snap.WeatherUpdatedUtc is null || (now - snap.WeatherUpdatedUtc.Value) > WeatherTtl;
        var needRate = force || snap.RateUpdatedUtc is null || (now - snap.RateUpdatedUtc.Value) > RateTtl;

        var weatherTask = needWeather ? FetchAtyrauWeatherAsync() : Task.FromResult<(double, int, double)?>(null);
        var rateTask = needRate ? FetchUsdKztAsync() : Task.FromResult<double?>(null);

        await Task.WhenAll(weatherTask, rateTask);

        if (weatherTask.Result is { } w)
        {
            snap.TemperatureC = w.Item1;
            snap.WeatherCode = w.Item2;
            snap.WindKmh = w.Item3;
            snap.WeatherUpdatedUtc = now;
            changed = true;
        }

        if (rateTask.Result is { } r and > 0)
        {
            snap.UsdToKzt = r;
            snap.RateUpdatedUtc = now;
            changed = true;
        }

        if (changed)
        {
            SaveCache(snap);
        }

        return snap;
    }

    private static async Task<(double Temp, int Code, double Wind)?> FetchAtyrauWeatherAsync()
    {
        try
        {
            const string url = "https://api.open-meteo.com/v1/forecast?latitude=47.1167&longitude=51.8833&current=temperature_2m,weather_code,wind_speed_10m&timezone=Asia%2FAtyrau";
            using var resp = await Http.GetAsync(url);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("current", out var cur)) return null;
            var temp = cur.TryGetProperty("temperature_2m", out var t) ? t.GetDouble() : 0;
            var code = cur.TryGetProperty("weather_code", out var c) ? c.GetInt32() : 0;
            var wind = cur.TryGetProperty("wind_speed_10m", out var ws) ? ws.GetDouble() : 0;
            return (temp, code, wind);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<double?> FetchUsdKztAsync()
    {
        try
        {
            using var resp = await Http.GetAsync("https://open.er-api.com/v6/latest/USD");
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (doc.RootElement.TryGetProperty("rates", out var rates) &&
                rates.TryGetProperty("KZT", out var kzt))
            {
                return kzt.GetDouble();
            }
        }
        catch { }

        return null;
    }

    private static void SaveCache(HubLiveSnapshot snap)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            File.WriteAllText(AppPaths.HubCacheJson, JsonSerializer.Serialize(snap));
        }
        catch { }
    }
}
