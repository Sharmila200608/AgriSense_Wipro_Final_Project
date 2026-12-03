using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using AgriSense.Shared;
using Azure.Messaging.ServiceBus;
using Microsoft.EntityFrameworkCore;
namespace AgriSense.AdvisoryApi;

public class Advisory { public int Id { get; set; } public int SourceSoilTestId { get; set; } public int FieldId { get; set; } public string FieldName { get; set; } [MaxLength(64)] public string OwnerId { get; set; }
  public string Title { get; set; } public string Recommendation { get; set; } public string Reasoning { get; set; } public string Engine { get; set; } = "Rule-based (not an LLM)"; [MaxLength(30)] public string Status { get; set; } = "PendingReview";
  public string ReviewedBy { get; set; }
  public string TitleTa { get; set; } public string RecommendationTa { get; set; } public string ReasoningTa { get; set; } // M3: Tamil version (only when the flag is on)
  public DateTime CreatedAt { get; set; } = DateTime.UtcNow; }
public class AdvisoryDb : DbContext { public AdvisoryDb(DbContextOptions<AdvisoryDb> o) : base(o) { } public DbSet<Advisory> Advisories { get; set; }
  protected override void OnModelCreating(ModelBuilder mb) { mb.Entity<Advisory>().HasIndex(a => a.SourceSoilTestId).IsUnique(); mb.Entity<Advisory>().HasIndex(a => a.Status); mb.Entity<Advisory>().HasIndex(a => a.OwnerId); } }
public class ReviewDto { public bool Approve { get; set; } }

public static class AdvisoryEngine {
  // Generic illustrative thresholds, NOT crop-specific agronomic truth. Agronomist review required.
  // M3: every message is written in English and Tamil side by side; the Tamil text is only stored when the regional-language flag is on.
  public static Advisory Generate(SoilTestAdded e, bool withTamil = false) {
    var rec = new List<(string En, string Ta)>(); var why = new List<(string En, string Ta)>(); var missing = new List<(string En, string Ta)>();
    if (string.IsNullOrWhiteSpace(e.CropName)) missing.Add(("No crop registered on this field, so advice is not crop-specific.", "இந்த வயலில் பயிர் பதிவு செய்யப்படவில்லை; எனவே ஆலோசனை குறிப்பிட்ட பயிருக்கானது அல்ல."));
    if ((DateTime.Today - e.SampleDate).TotalDays > 180) missing.Add(("Soil sample is older than 180 days.", "மண் மாதிரி 180 நாட்களுக்கு மேல் பழையது."));
    if (e.PH < 5.5) { rec.Add(("Soil looks acidic; discuss liming with an agronomist.", "மண் அமிலத்தன்மை உடையது; சுண்ணாம்பு இடுவது குறித்து வேளாண் நிபுணரிடம் ஆலோசிக்கவும்.")); why.Add(($"pH {e.PH} < 5.5", $"pH {e.PH} < 5.5")); }
    else if (e.PH > 7.5) { rec.Add(("Soil looks alkaline; review amendments with an agronomist.", "மண் காரத்தன்மை உடையது; மண் சீர்திருத்தப் பொருட்கள் குறித்து வேளாண் நிபுணரிடம் ஆலோசிக்கவும்.")); why.Add(($"pH {e.PH} > 7.5", $"pH {e.PH} > 7.5")); }
    else why.Add(($"pH {e.PH} is within 5.5-7.5", $"pH {e.PH} என்பது 5.5-7.5 வரம்பிற்குள் உள்ளது"));
    if (e.MoisturePercent is null) missing.Add(("Soil moisture not recorded; irrigation need unknown.", "மண் ஈரப்பதம் பதிவு செய்யப்படவில்லை; நீர்ப்பாசனத் தேவை தெரியவில்லை."));
    else if (e.MoisturePercent < 20) { rec.Add(("Moisture is low; consider irrigation.", "ஈரப்பதம் குறைவாக உள்ளது; நீர்ப்பாசனம் செய்வதைப் பரிசீலிக்கவும்.")); why.Add(($"moisture {e.MoisturePercent}% < 20%", $"ஈரப்பதம் {e.MoisturePercent}% < 20%")); }
    else why.Add(($"moisture {e.MoisturePercent}% >= 20%", $"ஈரப்பதம் {e.MoisturePercent}% >= 20%"));
    if (e.NitrogenKgHa is null || e.PhosphorusKgHa is null || e.PotassiumKgHa is null) missing.Add(("N/P/K incomplete; fertilizer review not possible.", "N/P/K தகவல் முழுமையாக இல்லை; உர மதிப்பாய்வு சாத்தியமில்லை."));
    else rec.Add(("Review fertilizer plan against crop-specific guidance; no quantity is prescribed here.", "பயிருக்கேற்ற வழிகாட்டுதலின்படி உரத் திட்டத்தை மறுபரிசீலனை செய்யவும்; இங்கு அளவு பரிந்துரைக்கப்படவில்லை."));

    static string Join(IEnumerable<string> x) => string.Join(" ", x);
    var adv = new Advisory { SourceSoilTestId = e.SoilTestId, FieldId = e.FieldId, FieldName = e.FieldName, OwnerId = e.OwnerId, Title = $"Advisory for {e.FieldName}",
      Recommendation = (rec.Count == 0 ? "No immediate action flagged." : Join(rec.Select(x => x.En))) + (missing.Count > 0 ? "\nMissing/limited data: " + Join(missing.Select(x => x.En)) : "") + "\nDecision support only; not a guaranteed outcome.",
      Reasoning = string.Join("; ", why.Select(x => x.En)) };
    if (withTamil) {
      adv.TitleTa = $"{e.FieldName} வயலுக்கான ஆலோசனை";
      adv.RecommendationTa = (rec.Count == 0 ? "உடனடி நடவடிக்கை எதுவும் குறிப்பிடப்படவில்லை." : Join(rec.Select(x => x.Ta))) + (missing.Count > 0 ? "\nகுறைவான/இல்லாத தகவல்: " + Join(missing.Select(x => x.Ta)) : "") + "\nஇது முடிவெடுக்க உதவும் ஆலோசனை மட்டுமே; உறுதியான விளைவு அல்ல.";
      adv.ReasoningTa = string.Join("; ", why.Select(x => x.Ta));
    }
    return adv;
  }
}
public static class AdvisoryHandler {
  /// <summary>Idempotent: the same SoilTestAdded event never creates two advisories (unique SourceSoilTestId). withTamil = M3 regional-language flag.</summary>
  public static async Task HandleAsync(AdvisoryDb db, SoilTestAdded e, bool withTamil = false) {
    if (await db.Advisories.AnyAsync(a => a.SourceSoilTestId == e.SoilTestId)) return;
    db.Advisories.Add(AdvisoryEngine.Generate(e, withTamil));
    try { await db.SaveChangesAsync(); } catch (DbUpdateException) { /* duplicate delivery raced: already handled */ }
  }
}
/// <summary>Consumes the Azure Service Bus queue "soiltestadded". Failed messages are retried, then dead-lettered by Service Bus.</summary>
public class SoilTestConsumer : BackgroundService {
  private readonly IServiceProvider _sp; private readonly IConfiguration _c; private readonly ILogger<SoilTestConsumer> _log;
  public SoilTestConsumer(IServiceProvider sp, IConfiguration c, ILogger<SoilTestConsumer> log) { _sp = sp; _c = c; _log = log; }
  protected override async Task ExecuteAsync(CancellationToken ct) {
    var cs = _c["ServiceBus:ConnectionString"];
    if (string.IsNullOrWhiteSpace(cs)) { _log.LogWarning("Service Bus not configured: using LOCAL HTTP fallback endpoint /internal/events/soiltestadded"); return; }
    await using var client = new ServiceBusClient(cs); await using var p = client.CreateProcessor("soiltestadded", new ServiceBusProcessorOptions { MaxConcurrentCalls = 2 });
    p.ProcessMessageAsync += async a => { var evt = JsonSerializer.Deserialize<SoilTestAdded>(a.Message.Body.ToString()); using var scope = _sp.CreateScope(); await AdvisoryHandler.HandleAsync(scope.ServiceProvider.GetRequiredService<AdvisoryDb>(), evt, AgriExtensions.RegionalAdvisories(_c)); await a.CompleteMessageAsync(a.Message); };
    p.ProcessErrorAsync += e => { _log.LogError(e.Exception, "Service Bus processing error"); return Task.CompletedTask; };
    await p.StartProcessingAsync(ct); _log.LogInformation("Listening to Service Bus queue soiltestadded");
    try { await Task.Delay(Timeout.Infinite, ct); } catch (OperationCanceledException) { }
    await p.StopProcessingAsync();
  }
}
