using System.Security.Claims;
using AgriSense.AdvisoryApi;
using AgriSense.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;

var b = WebApplication.CreateBuilder(args); b.AddAgriKeyVault();
b.Services.AddServiceDb<AdvisoryDb>(b.Configuration, "AgriSenseAdvisoryDb"); b.Services.AddAgriJwt(b.Configuration); b.Services.AddHostedService<SoilTestConsumer>(); b.Services.AddAgent();
var app = b.Build();
app.UseAgriSecureHeaders(); app.UseAuthentication(); app.UseAuthorization();
using (var s = app.Services.CreateScope()) {
  var db = s.ServiceProvider.GetRequiredService<AdvisoryDb>(); db.InitDb(); bool ta = AgriExtensions.RegionalAdvisories(app.Configuration);
  if (db.Database.IsSqlServer()) db.Database.ExecuteSqlRaw("IF COL_LENGTH('Advisories','TitleTa') IS NULL ALTER TABLE Advisories ADD TitleTa nvarchar(max) NULL, RecommendationTa nvarchar(max) NULL, ReasoningTa nvarchar(max) NULL");
  if (!db.Advisories.Any() && !string.IsNullOrEmpty(app.Configuration["Seed:DemoPassword"])) { // demo advisories for the 3 seeded soil tests (ids 1-3 on fresh databases)
    var d = DateTime.Today;
    await AdvisoryHandler.HandleAsync(db, new SoilTestAdded(1, 1, "North Field", "Rice", "u-farmer1", d.AddDays(-10), 5.2, 220, 12, 150, 15), ta);
    await AdvisoryHandler.HandleAsync(db, new SoilTestAdded(2, 2, "River Plot", "Banana", "u-farmer1", d.AddDays(-20), 6.8, 260, 20, 210, 32), ta);
    await AdvisoryHandler.HandleAsync(db, new SoilTestAdded(3, 3, "East Plot", "Maize", "u-farmer2", d.AddDays(-5), 7.9, null, null, null, null), ta);
    var a2 = db.Advisories.First(x => x.SourceSoilTestId == 2); a2.Status = "Approved"; a2.ReviewedBy = "agronomist@agrisense.local"; db.SaveChanges();
  }
}
app.MapAgent();
app.MapGet("/health", () => Results.Ok(new { service = "advisory", status = "healthy", regionalLanguage = AgriExtensions.RegionalAdvisories(app.Configuration), consumer = string.IsNullOrWhiteSpace(app.Configuration["ServiceBus:ConnectionString"]) ? "http-fallback" : "service-bus" }));
// LOCAL fallback for the SoilTestAdded event (only used when Service Bus is not configured).
app.MapPost("/internal/events/soiltestadded", async (SoilTestAdded evt, AdvisoryDb db, IConfiguration cfg) => { await AdvisoryHandler.HandleAsync(db, evt, AgriExtensions.RegionalAdvisories(cfg)); return Results.Accepted(); }).RequireInternalKey();
var api = app.MapGroup("/api/advisories").RequireAuthorization();
// ?lang=ta returns the Tamil text when the regional-language flag is on and a Tamil version exists (older advisories fall back to English; Language says which was returned).
api.MapGet("", async (ClaimsPrincipal u, AdvisoryDb db, IConfiguration cfg, string status, string lang) => {
  var staff = u.IsStaff(); var uid = u.Uid(); var wantTa = AgriExtensions.RegionalAdvisories(cfg) && string.Equals(lang, "ta", StringComparison.OrdinalIgnoreCase);
  var list = await db.Advisories.Where(a => (staff || a.OwnerId == uid) && (status == null || a.Status == status)).OrderByDescending(a => a.CreatedAt).Take(200).ToListAsync();
  return Results.Ok(list.Select(a => { var t = wantTa && a.RecommendationTa != null;
    return new { a.Id, a.FieldId, a.FieldName, Title = t ? a.TitleTa : a.Title, Recommendation = t ? a.RecommendationTa : a.Recommendation, Reasoning = t ? a.ReasoningTa : a.Reasoning, a.Engine, a.Status, a.ReviewedBy, a.CreatedAt, Language = t ? "ta" : "en" }; }));
});
api.MapPost("/{id:int}/review", async (int id, ReviewDto d, ClaimsPrincipal u, AdvisoryDb db) => {
  var a = await db.Advisories.FindAsync(id); if (a == null) return Results.NotFound();
  a.Status = d.Approve ? "Approved" : "Rejected"; a.ReviewedBy = u.Identity.Name; await db.SaveChangesAsync(); return Results.Ok(new { a.Id, a.Status });
}).RequireAuthorization(new AuthorizeAttribute { Roles = Roles.Staff });
app.Run();
