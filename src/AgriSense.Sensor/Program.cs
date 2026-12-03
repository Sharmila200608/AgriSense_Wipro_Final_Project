using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using AgriSense.SensorApi;
using AgriSense.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

var b = WebApplication.CreateBuilder(args); b.AddAgriKeyVault();
b.Services.AddServiceDb<SensorDb>(b.Configuration, "AgriSenseSensorDb"); b.Services.AddAgriJwt(b.Configuration); b.Services.AddHttpClient();
var app = b.Build();
app.UseAgriSecureHeaders(); app.UseAuthentication(); app.UseAuthorization();
using (var s = app.Services.CreateScope()) {
  var db = s.ServiceProvider.GetRequiredService<SensorDb>(); db.InitDb();
  if (!db.Readings.Any() && !string.IsNullOrEmpty(app.Configuration["Seed:DemoPassword"])) {
    // Demo data (clearly labelled). Field ids 1,2,3 match the Field service seed on fresh databases.
    foreach (var (fid, owner, name) in new[] { (1, "u-farmer1", "North Field"), (2, "u-farmer1", "River Plot"), (3, "u-farmer2", "East Plot") })
      for (int i = 0; i < 7; i++) db.Readings.Add(new WeatherReading { FieldId = fid, OwnerId = owner, FieldName = name, RecordedAt = DateTime.UtcNow.Date.AddDays(-i).AddHours(6), TemperatureC = 27 + (i * 7 % 5) + fid % 2, HumidityPct = 60 + i * 3, RainfallMm = i % 3 == 0 ? 4.5 : 0, Source = "Demo data (not live)" });
    db.SaveChanges();
  }
}
app.MapGet("/health", () => Results.Ok(new { service = "sensor", status = "healthy" }));
var api = app.MapGroup("/api/weather").RequireAuthorization();
api.MapGet("", async (ClaimsPrincipal u, SensorDb db, int? fieldId) => {
  var staff = u.IsStaff(); var uid = u.Uid();
  return Results.Ok(await db.Readings.Where(r => (staff || r.OwnerId == uid) && (fieldId == null || r.FieldId == fieldId)).OrderByDescending(r => r.RecordedAt).Take(100).ToListAsync());
});
api.MapGet("/template", () => Results.File(Encoding.UTF8.GetBytes(string.Join(",", WeatherCsv.Header) + "\nNorth Field,2026-10-25 06:00,27.5,72,0\n"), "text/csv", "weather_template.csv"));
api.MapGet("/imports", async (SensorDb db) => Results.Ok(await db.ImportBatches.OrderByDescending(i => i.At).Take(10).ToListAsync())).RequireAuthorization(new AuthorizeAttribute { Roles = Roles.Admin });
// CSV import: parse + validate rows, match field names against the caller's own fields (asked from the Field service with the caller's token), skip duplicates, record history.
api.MapPost("/import", async (IFormFile file, ClaimsPrincipal u, SensorDb db, IHttpClientFactory hf, IConfiguration cfg, HttpContext http) => {
  if (file == null || file.Length == 0) return Results.BadRequest(new { title = "Choose a CSV file." });
  if (file.Length > 1_048_576 || !Path.GetExtension(file.FileName).Equals(".csv", StringComparison.OrdinalIgnoreCase)) return Results.BadRequest(new { title = "Only .csv files up to 1 MB are allowed." });
  string text; using (var sr = new StreamReader(file.OpenReadStream())) text = await sr.ReadToEndAsync();
  var parsed = WeatherCsv.Parse(text);
  var req = new HttpRequestMessage(HttpMethod.Get, cfg["Services:Field"] + "/api/fields"); req.Headers.Authorization = AuthenticationHeaderValue.Parse(http.Request.Headers.Authorization.ToString());
  var resp = await hf.CreateClient().SendAsync(req); if (!resp.IsSuccessStatusCode) return Results.Problem("Field service unavailable.", statusCode: 502);
  var fields = await resp.Content.ReadFromJsonAsync<List<FieldRef>>() ?? new(); var ids = fields.Select(f => f.Id).ToList();
  var existing = (await db.Readings.Where(w => ids.Contains(w.FieldId)).Select(w => new { w.FieldId, w.RecordedAt }).ToListAsync()).Select(x => (x.FieldId, x.RecordedAt)).ToHashSet();
  var errors = new List<string>(parsed.Errors); int imported = 0, dups = 0; var name = Path.GetFileName(file.FileName);
  foreach (var r in parsed.Rows) {
    var f = fields.FirstOrDefault(x => x.Name.Equals(r.FieldName, StringComparison.OrdinalIgnoreCase));
    if (f == null) { errors.Add($"Line {r.Line}: field '{r.FieldName}' not found or not accessible."); continue; }
    if (!existing.Add((f.Id, r.At))) { dups++; continue; } // duplicate policy: same field + timestamp is skipped
    db.Readings.Add(new WeatherReading { FieldId = f.Id, OwnerId = f.OwnerId, FieldName = f.Name, RecordedAt = r.At, TemperatureC = r.Temp, HumidityPct = r.Humidity, RainfallMm = r.Rain, Source = "CSV import: " + name }); imported++;
  }
  var total = parsed.Rows.Count + errors.Count;
  db.ImportBatches.Add(new ImportBatch { FileName = name.Length > 100 ? name[..100] : name, UserId = u.Uid(), TotalRows = total, Imported = imported, Duplicates = dups, Errors = errors.Count });
  await db.SaveChangesAsync(); return Results.Ok(new { total, imported, duplicates = dups, errors });
}).DisableAntiforgery();
// Called by the Azure Function (API key).
app.MapPost("/api/weather/ingest", async (IngestDto d, SensorDb db) => {
  if (await db.Readings.AnyAsync(r => r.FieldId == d.FieldId && r.RecordedAt == d.RecordedAt)) return Results.Ok(new { duplicate = true });
  db.Readings.Add(new WeatherReading { FieldId = d.FieldId, OwnerId = d.OwnerId, FieldName = d.FieldName, RecordedAt = d.RecordedAt, TemperatureC = d.TemperatureC, HumidityPct = d.HumidityPct, RainfallMm = d.RainfallMm, Source = d.Source });
  try { await db.SaveChangesAsync(); } catch (DbUpdateException) { return Results.Ok(new { duplicate = true }); }
  return Results.Created("/api/weather", new { duplicate = false });
}).RequireInternalKey().Validate<IngestDto>();
app.Run();
