using System.Globalization;
using System.Text.Json;
using eWeb.Core;

namespace eWeb.Network;

/// <summary>Reads the free interface of Open-Meteo. It receives the name of the place or its coordinates, and the address of this PC.</summary>
public sealed class WeatherClient(HttpClient http) : IWeatherClient
{
    private const int MaxResponseBytes = 256 * 1024;

    public async Task<WeatherPlace?> FindAsync(string name, CancellationToken cancellationToken)
    {
        using var document = await GetJsonAsync($"https://geocoding-api.open-meteo.com/v1/search?count=1&language=en&format=json&name={Uri.EscapeDataString(name)}", cancellationToken);
        return Read(() => ParsePlace(document.RootElement));
    }

    public async Task<Weather> GetAsync(WeatherPlace place, bool isFahrenheit, CancellationToken cancellationToken)
    {
        // Two decimals are about one kilometre, which is all that a forecast needs.
        var address = string.Create(CultureInfo.InvariantCulture, $"https://api.open-meteo.com/v1/forecast?latitude={place.Latitude:0.00}&longitude={place.Longitude:0.00}&current=temperature_2m,apparent_temperature,relative_humidity_2m,wind_speed_10m,weather_code,is_day&daily=weather_code,temperature_2m_max,temperature_2m_min&forecast_days=4&timezone=auto{(isFahrenheit ? "&temperature_unit=fahrenheit&wind_speed_unit=mph" : "")}");
        using var document = await GetJsonAsync(address, cancellationToken);
        return Read(() => ParseWeather(document.RootElement));
    }

    internal static WeatherPlace? ParsePlace(JsonElement root)
    {
        if (!root.TryGetProperty("results", out var results) || results.GetArrayLength() == 0) return null;
        var first = results[0];
        var country = first.TryGetProperty("country", out var c) ? c.GetString() : null;
        var name = first.GetProperty("name").GetString()!;
        return new WeatherPlace(string.IsNullOrEmpty(country) ? name : $"{name}, {country}", first.GetProperty("latitude").GetDouble(), first.GetProperty("longitude").GetDouble());
    }

    internal static Weather ParseWeather(JsonElement root)
    {
        var now = root.GetProperty("current");
        var daily = root.GetProperty("daily");
        var days = daily.GetProperty("time").EnumerateArray().Select((day, i) => new WeatherDay(DateOnly.ParseExact(day.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
            daily.GetProperty("weather_code")[i].GetInt32(), daily.GetProperty("temperature_2m_max")[i].GetDouble(), daily.GetProperty("temperature_2m_min")[i].GetDouble())).ToList();
        return new Weather(now.GetProperty("temperature_2m").GetDouble(), now.GetProperty("apparent_temperature").GetDouble(), (int)now.GetProperty("relative_humidity_2m").GetDouble(), now.GetProperty("wind_speed_10m").GetDouble(),
            now.GetProperty("weather_code").GetInt32(), now.GetProperty("is_day").GetInt32() == 1, days);
    }

    private async Task<JsonDocument> GetJsonAsync(string address, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(MaxResponseBytes, cancellationToken);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        }
        catch (JsonException ex) { throw new HttpRequestException("The weather service gave an answer that eWeb does not understand.", ex); }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested) { throw new HttpRequestException("The weather service took too long to answer.", ex); }
    }

    private static T Read<T>(Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException) { throw new HttpRequestException("The weather service gave an answer that eWeb does not understand.", ex); }
    }
}