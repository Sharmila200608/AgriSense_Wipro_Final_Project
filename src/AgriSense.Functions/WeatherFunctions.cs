using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Azure.Functions.Worker;
using Microsoft.DurableTask;
using Microsoft.DurableTask.Client;
using Microsoft.Extensions.Logging;
namespace AgriSense.Functions;

public record FieldInfo(int Id, string Name, string OwnerId, double? Latitude, double? Longitude);

public class WeatherFunctions {
  private readonly IHttpClientFactory _f; private readonly ILogger<WeatherFunctions> _log; private readonly WeatherKeyProvider _keys;
  public WeatherFunctions(IHttpClientFactory f, ILogger<WeatherFunctions> log, WeatherKeyProvider keys) { _f = f; _log = log; _keys = keys; }
  static string Env(string k) => Environment.GetEnvironmentVariable(k);

  /// <summary>TIMER trigger: every day 06:00 UTC starts the durable weather refresh.</summary>
  [Function("WeatherTimer")]
  public async Task Timer([TimerTrigger("0 0 6 * * *")] TimerInfo timer, [DurableClient] DurableTaskClient client) {
    var id = await client.ScheduleNewOrchestrationInstanceAsync("WeatherOrchestrator"); _log.LogInformation("Daily weather refresh started: {Id}", id);
  }
  /// <summary>Manual trigger for demos: POST /api/refresh-weather</summary>
  [Function("WeatherRefreshNow")]
  public async Task<IActionResult> Now([HttpTrigger(AuthorizationLevel.Function, "post", Route = "refresh-weather")] HttpRequest req, [DurableClient] DurableTaskClient client) {
    var id = await client.ScheduleNewOrchestrationInstanceAsync("WeatherOrchestrator"); return new OkObjectResult(new { instanceId = id });
  }
  /// <summary>DURABLE orchestrator: fan-out one activity per field, then fan-in the count of readings stored.</summary>
  [Function("WeatherOrchestrator")]
  public static async Task<int> Orchestrate([OrchestrationTrigger] TaskOrchestrationContext ctx) {
    var fields = await ctx.CallActivityAsync<List<FieldInfo>>("GetFields", "");
    var results = await Task.WhenAll(fields.Select(f => ctx.CallActivityAsync<bool>("PullWeather", f)));
    return results.Count(x => x);
  }
  [Function("GetFields")]
  public async Task<List<FieldInfo>> GetFields([ActivityTrigger] string _) {
    var http = _f.CreateClient(); http.Timeout = TimeSpan.FromSeconds(20);
    var req = new HttpRequestMessage(HttpMethod.Get, Env("FIELD_SERVICE_URL") + "/api/internal/fields"); req.Headers.Add("X-Api-Key", Env("INTERNAL_API_KEY"));
    var r = await http.SendAsync(req); r.EnsureSuccessStatusCode(); return await r.Content.ReadFromJsonAsync<List<FieldInfo>>() ?? new();
  }
  [Function("PullWeather")]
  public async Task<bool> Pull([ActivityTrigger] FieldInfo f) {
    try {
      var http = _f.CreateClient(); http.Timeout = TimeSpan.FromSeconds(20);
      double t, h, rain; DateTime at; string source;
      var provider = Env("WEATHER_PROVIDER") ?? "Demo";
      if ((provider != "OpenMeteo" && provider != "OpenWeatherMap") || f.Latitude == null || f.Longitude == null) {
        // Explicit DEMO provider: deterministic sample values, clearly labelled, never presented as live weather.
        var seed = f.Id * 31 + DateTime.UtcNow.DayOfYear; t = 26 + seed % 7; h = 60 + seed % 25; rain = seed % 5 == 0 ? 4.5 : 0; at = DateTime.UtcNow.Date.AddHours(6); source = "Demo data (not live)";
      } else if (provider == "OpenWeatherMap") {
        // M3: API key comes from Azure Key Vault (WeatherKeyProvider), never from code or appsettings.
        var key = await _keys.GetAsync(); if (key == null) { _log.LogWarning("No weather API key available; skipping field {Id}", f.Id); return false; }
        var url = string.Format(CultureInfo.InvariantCulture, "https://api.openweathermap.org/data/2.5/weather?lat={0}&lon={1}&units=metric&appid={2}", f.Latitude, f.Longitude, Uri.EscapeDataString(key));
        using var resp = await http.GetAsync(url);
        if (!resp.IsSuccessStatusCode) { _log.LogWarning("OpenWeatherMap returned {Code} for field {Id}", (int)resp.StatusCode, f.Id); return false; }
        var root = await resp.Content.ReadFromJsonAsync<JsonElement>(); var main = root.GetProperty("main");
        t = main.GetProperty("temp").GetDouble(); h = main.GetProperty("humidity").GetDouble();
        rain = root.TryGetProperty("rain", out var rn) && rn.TryGetProperty("1h", out var r1) ? r1.GetDouble() : 0;
        at = DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("dt").GetInt64()).UtcDateTime; source = "OpenWeatherMap (live)";
      } else {
        var url = string.Format(CultureInfo.InvariantCulture, "https://api.open-meteo.com/v1/forecast?latitude={0}&longitude={1}&current=temperature_2m,relative_humidity_2m,precipitation&timezone=UTC", f.Latitude, f.Longitude);
        using var resp = await http.GetAsync(url);
        if (!resp.IsSuccessStatusCode) { _log.LogWarning("Weather API returned {Code} for field {Id}", (int)resp.StatusCode, f.Id); return false; }
        var cur = (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("current");
        t = cur.GetProperty("temperature_2m").GetDouble(); h = cur.GetProperty("relative_humidity_2m").GetDouble(); rain = cur.GetProperty("precipitation").GetDouble();
        at = DateTime.Parse(cur.GetProperty("time").GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal); source = "Open-Meteo (live)";
      }
      var post = new HttpRequestMessage(HttpMethod.Post, Env("SENSOR_SERVICE_URL") + "/api/weather/ingest") { Content = JsonContent.Create(new { FieldId = f.Id, OwnerId = f.OwnerId, FieldName = f.Name, RecordedAt = at, TemperatureC = t, HumidityPct = h, RainfallMm = rain, Source = source }) };
      post.Headers.Add("X-Api-Key", Env("INTERNAL_API_KEY"));
      return (await http.SendAsync(post)).IsSuccessStatusCode;
    } catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException) { _log.LogError(ex, "Weather pull failed for field {Id}", f.Id); return false; }
  }
}
