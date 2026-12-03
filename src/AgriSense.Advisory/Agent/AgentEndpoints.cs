using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
namespace AgriSense.AdvisoryApi;

public record AgentRequest(int FieldId, string Question);

public static class AgentEndpoints {
  public static IServiceCollection AddAgent(this IServiceCollection s) {
    s.AddSingleton(_ => GuideIndex.FromDirectory(Path.Combine(AppContext.BaseDirectory, "CropGuides"))); s.AddHttpClient("agent"); return s;
  }

  public static void MapAgent(this WebApplication app) {
    var g = app.MapGroup("/api/agent").RequireAuthorization();
    g.MapGet("/guides", (GuideIndex idx) => Results.Ok(new { chunks = idx.Count, sources = idx.Sources }));
    g.MapPost("/recommend", async (AgentRequest req, HttpContext http, GuideIndex idx, IHttpClientFactory hf, IConfiguration cfg, ILogger<AgentRequest> log) => {
      if (req == null || req.FieldId <= 0) return Results.BadRequest(new { title = "fieldId is required." });
      if (req.Question is { Length: > 300 }) return Results.BadRequest(new { title = "Question is too long (max 300 characters)." });
      var facts = await GatherAsync(req.FieldId, http, hf, cfg);   // services enforce ownership: another farmer's field is simply not found
      if (facts == null) return Results.NotFound(new { title = "Field not found, or you do not have access to it." });
      var plan = AgentRules.Plan(facts, idx);
      string narrative = null; var engine = "rules+rag";
      var key = cfg["Agent:AnthropicApiKey"];
      if (!string.IsNullOrWhiteSpace(key)) { narrative = await SummariseAsync(key, facts, plan, req.Question, hf, log); if (narrative != null) engine = "llm+rag"; }
      var lines = new List<string> { $"Crop: {(string.IsNullOrWhiteSpace(facts.Crop) ? "not registered" : facts.Crop)}",
        facts.SampleDate is null ? "No soil test recorded" : $"Latest soil test {facts.SampleDate:yyyy-MM-dd}: pH {facts.PH}, N {facts.N?.ToString() ?? "-"}, P {facts.P?.ToString() ?? "-"}, K {facts.K?.ToString() ?? "-"} kg/ha, moisture {facts.Moisture?.ToString() ?? "-"}%",
        facts.Readings == 0 ? "No recent weather readings" : $"{facts.Readings} recent weather readings: avg {facts.AvgTemp:0.#} C, rain {facts.Rain7d:0.#} mm" };
      return Results.Ok(new { fieldId = facts.FieldId, fieldName = facts.Name, crop = facts.Crop, facts = lines, irrigation = plan.Irrigation, fertiliser = plan.Fertiliser, narrative, engine,
        citations = plan.Used.Select(c => new { source = c.Source, heading = c.Heading, excerpt = c.Text.Length > 220 ? c.Text[..220] + "..." : c.Text }),
        disclaimer = "Decision support only, based on sample crop guides. Have an agronomist confirm doses and timing." });
    });
  }

  static string Str(JsonElement e, string n) { foreach (var p in e.EnumerateObject()) if (string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase)) return p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.ToString(); return null; }
  static double? Num(JsonElement e, string n) { var s = Str(e, n); return double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null; }

  /// <summary>Agent "tools": read the field, its latest soil test and recent weather from the Field and Sensor services using the caller's own JWT.</summary>
  static async Task<FieldFacts> GatherAsync(int fieldId, HttpContext http, IHttpClientFactory hf, IConfiguration cfg) {
    var fieldUrl = (cfg["Services:Field"] ?? "http://localhost:5102").TrimEnd('/'); var sensorUrl = (cfg["Services:Sensor"] ?? "http://localhost:5103").TrimEnd('/');
    var client = hf.CreateClient("agent"); client.Timeout = TimeSpan.FromSeconds(10);
    var auth = http.Request.Headers.Authorization.ToString();
    async Task<JsonElement?> Get(string url) {
      using var m = new HttpRequestMessage(HttpMethod.Get, url); if (!string.IsNullOrEmpty(auth)) m.Headers.Authorization = AuthenticationHeaderValue.Parse(auth);
      try { using var r = await client.SendAsync(m); if (!r.IsSuccessStatusCode) return null; return (await r.Content.ReadFromJsonAsync<JsonElement>()).Clone(); } catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException) { return null; }
    }
    var fields = await Get($"{fieldUrl}/api/fields"); if (fields is not { ValueKind: JsonValueKind.Array }) return null;
    var field = fields.Value.EnumerateArray().FirstOrDefault(x => Num(x, "id") == fieldId); if (field.ValueKind != JsonValueKind.Object) return null;
    var tests = await Get($"{fieldUrl}/api/soiltests?fieldId={fieldId}"); JsonElement? latest = null; DateTime? when = null;
    if (tests is { ValueKind: JsonValueKind.Array }) foreach (var t in tests.Value.EnumerateArray()) { if (DateTime.TryParse(Str(t, "sampleDate"), out var d) && (when == null || d > when)) { when = d; latest = t; } }
    var weather = await Get($"{sensorUrl}/api/weather?fieldId={fieldId}"); var recent = new List<JsonElement>();
    if (weather is { ValueKind: JsonValueKind.Array }) recent = weather.Value.EnumerateArray().Where(x => DateTime.TryParse(Str(x, "recordedAt"), out var d) && d >= DateTime.UtcNow.AddDays(-7)).ToList();
    return new FieldFacts(fieldId, Str(field, "name"), Str(field, "cropName"), when, latest is { } l ? Num(l, "ph") : null, latest is { } n ? Num(n, "nitrogenKgHa") : null, latest is { } p ? Num(p, "phosphorusKgHa") : null,
      latest is { } k ? Num(k, "potassiumKgHa") : null, latest is { } m2 ? Num(m2, "moisturePercent") : null, recent.Count,
      recent.Count == 0 ? null : recent.Sum(x => Num(x, "rainfallMm") ?? 0), recent.Count == 0 ? null : recent.Average(x => Num(x, "temperatureC") ?? 0));
  }

  /// <summary>Optional LLM step: Claude only rewrites the retrieved guide passages + computed plan into a short summary. It is told to add no new numbers. Key comes from config / Key Vault (Agent--AnthropicApiKey).</summary>
  static async Task<string> SummariseAsync(string key, FieldFacts f, AgentPlan plan, string question, IHttpClientFactory hf, ILogger log) {
    try {
      var ctx = string.Join("\n", plan.Used.Select(c => $"[{c.Source} / {c.Heading}] {c.Text}"));
      var prompt = $"Field: {f.Name}, crop: {f.Crop}.\nGuide passages:\n{ctx}\n\nComputed plan:\nIrrigation: {string.Join(" ", plan.Irrigation)}\nFertiliser: {string.Join(" ", plan.Fertiliser)}\n\nFarmer question: {question ?? "(none)"}\n\nWrite a short, plain-language summary (max 120 words) for a farmer. Use only the facts above, add no new numbers or doses, and mention that an agronomist should confirm.";
      using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages") { Content = new StringContent(JsonSerializer.Serialize(new { model = "claude-sonnet-4-6", max_tokens = 400, system = "You are a careful agricultural assistant. Answer only from the supplied guide passages and plan.", messages = new[] { new { role = "user", content = prompt } } }), Encoding.UTF8, "application/json") };
      req.Headers.Add("x-api-key", key); req.Headers.Add("anthropic-version", "2023-06-01");
      using var resp = await hf.CreateClient("agent").SendAsync(req); if (!resp.IsSuccessStatusCode) { log.LogWarning("LLM call returned {Code}; using rules only", (int)resp.StatusCode); return null; }
      var doc = await resp.Content.ReadFromJsonAsync<JsonElement>(); return doc.GetProperty("content")[0].GetProperty("text").GetString();
    } catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) { log.LogWarning("LLM call failed ({Type}); using rules only", ex.GetType().Name); return null; }
  }
}
