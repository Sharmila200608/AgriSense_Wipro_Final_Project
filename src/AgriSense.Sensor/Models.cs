using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
namespace AgriSense.SensorApi;

public class WeatherReading { public int Id { get; set; } public int FieldId { get; set; } [MaxLength(64)] public string OwnerId { get; set; } public string FieldName { get; set; } public DateTime RecordedAt { get; set; }
  public double TemperatureC { get; set; } public double HumidityPct { get; set; } public double RainfallMm { get; set; } public string Source { get; set; } }
public class ImportBatch { public int Id { get; set; } public string FileName { get; set; } public string UserId { get; set; } public int TotalRows { get; set; } public int Imported { get; set; } public int Duplicates { get; set; } public int Errors { get; set; } public DateTime At { get; set; } = DateTime.UtcNow; }
public class SensorDb : DbContext { public SensorDb(DbContextOptions<SensorDb> o) : base(o) { } public DbSet<WeatherReading> Readings { get; set; } public DbSet<ImportBatch> ImportBatches { get; set; }
  protected override void OnModelCreating(ModelBuilder mb) { mb.Entity<WeatherReading>().HasIndex(r => new { r.FieldId, r.RecordedAt }).IsUnique(); mb.Entity<WeatherReading>().HasIndex(r => r.OwnerId); } }
public class IngestDto { [Range(1, int.MaxValue)] public int FieldId { get; set; } [Required, StringLength(64)] public string OwnerId { get; set; } [StringLength(100)] public string FieldName { get; set; } public DateTime RecordedAt { get; set; }
  [Range(-50, 60)] public double TemperatureC { get; set; } [Range(0, 100)] public double HumidityPct { get; set; } [Range(0, 1000)] public double RainfallMm { get; set; } [Required, StringLength(100)] public string Source { get; set; } }
public record FieldRef(int Id, string Name, string OwnerId);

public static class WeatherCsv {
  public record Row(int Line, string FieldName, DateTime At, double Temp, double Humidity, double Rain);
  public record ParseResult(List<Row> Rows, List<string> Errors);
  public static readonly string[] Header = { "field", "recorded_at", "temperature_c", "humidity_pct", "rainfall_mm" };
  public static ParseResult Parse(string text) {
    var rows = new List<Row>(); var errs = new List<string>(); var inv = CultureInfo.InvariantCulture;
    var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
    if (lines.Count == 0 || string.IsNullOrWhiteSpace(lines[0])) { errs.Add("File is empty."); return new(rows, errs); }
    var head = lines[0].Split(',').Select(h => h.Trim().TrimStart('\uFEFF').ToLowerInvariant()).ToArray();
    if (!head.SequenceEqual(Header)) { errs.Add("Header must be: " + string.Join(",", Header)); return new(rows, errs); }
    for (int i = 1; i < lines.Count; i++) {
      if (string.IsNullOrWhiteSpace(lines[i])) continue;
      var c = lines[i].Split(',').Select(x => x.Trim()).ToArray(); int n = i + 1;
      if (c.Length != 5) { errs.Add($"Line {n}: expected 5 columns."); continue; }
      if (c[0].Length == 0) { errs.Add($"Line {n}: field name is empty."); continue; }
      if (!DateTime.TryParse(c[1], inv, DateTimeStyles.None, out var at)) { errs.Add($"Line {n}: invalid date '{c[1]}'."); continue; }
      if (!double.TryParse(c[2], NumberStyles.Float, inv, out var t) || t < -50 || t > 60) { errs.Add($"Line {n}: temperature must be -50..60."); continue; }
      if (!double.TryParse(c[3], NumberStyles.Float, inv, out var h) || h < 0 || h > 100) { errs.Add($"Line {n}: humidity must be 0..100."); continue; }
      if (!double.TryParse(c[4], NumberStyles.Float, inv, out var r) || r < 0 || r > 1000) { errs.Add($"Line {n}: rainfall must be 0..1000."); continue; }
      rows.Add(new Row(n, c[0], at, t, h, r));
    }
    return new(rows, errs);
  }
}
