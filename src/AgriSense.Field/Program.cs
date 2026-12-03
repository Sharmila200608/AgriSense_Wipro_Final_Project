using System.Text;
using System.Text.Json;
using AgriSense.FieldApi.Data;
using AgriSense.FieldApi.Services;
using AgriSense.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;

var b = WebApplication.CreateBuilder(args); b.AddAgriKeyVault();
b.Services.AddServiceDb<AppDb>(b.Configuration, "AgriSenseFieldDb"); b.Services.AddAgriJwt(b.Configuration); b.Services.AddAgriCache(b.Configuration); b.Services.AddEventPublisher(b.Configuration);
b.Services.AddScoped(typeof(IRepository<>), typeof(Repository<>));
b.Services.AddScoped<ISoilTestService, SoilTestService>(); b.Services.AddScoped<IFarmService, FarmService>(); b.Services.AddScoped<IFieldService, FieldService>();
b.Services.AddScoped<IActivityService, ActivityService>(); b.Services.AddScoped<IYieldService, YieldService>();
var app = b.Build();
app.UseAgriSecureHeaders(); app.UseAuthentication(); app.UseAuthorization();
using (var s = app.Services.CreateScope()) await Seeder.RunAsync(s.ServiceProvider, app.Configuration);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
static object MapField(Field f) => new { f.Id, f.FarmId, FarmName = f.Farm?.Name, OwnerId = f.Farm?.FarmerId, f.Name, f.AreaAcres, f.SoilType, f.CropName, f.Latitude, f.Longitude, f.LastSoilTestAt, Crops = f.Crops.Select(c => new { c.Id, c.Name, c.Category }) };
app.MapGet("/health", () => Results.Ok(new { service = "field", status = "healthy", cache = AgriExtensions.CacheKind(app.Configuration) }));
app.MapGet("/api/public/stats", async (AppDb db) => Results.Ok(new { farms = await db.Farms.CountAsync(), fields = await db.Fields.CountAsync(), soilTests = await db.SoilTests.CountAsync(),
  crops = await db.Crops.Where(c => c.Active).OrderBy(c => c.Name).Take(8).Select(c => new { c.Id, c.Name, c.Category, c.GrowingDays }).ToListAsync() })).AllowAnonymous();
app.MapGet("/api/internal/fields", async (AppDb db) => Results.Ok(await db.Fields.Select(f => new { f.Id, f.Name, OwnerId = f.Farm.FarmerId, f.Latitude, f.Longitude }).ToListAsync())).RequireInternalKey();
var api = app.MapGroup("/api").RequireAuthorization();

// Farms
api.MapGet("/farms", async (IFarmService s, System.Security.Claims.ClaimsPrincipal u) => Results.Ok(await s.ListAsync(u)));
api.MapGet("/farms/check-name", async (IFarmService s, System.Security.Claims.ClaimsPrincipal u, string name) => Results.Ok(!await s.NameTakenAsync(name ?? "", u)));
api.MapGet("/farms/{id:int}", async (int id, IFarmService s, System.Security.Claims.ClaimsPrincipal u) => await s.GetAsync(id, u) is { } f ? Results.Ok(f) : Results.NotFound());
api.MapPost("/farms", async (Farm m, IFarmService s, System.Security.Claims.ClaimsPrincipal u) => { var (f, err) = await s.CreateAsync(m, u); return f == null ? Results.Conflict(new { title = err }) : Results.Created($"/api/farms/{f.Id}", f); }).Validate<Farm>();
api.MapDelete("/farms/{id:int}", async (int id, IFarmService s, System.Security.Claims.ClaimsPrincipal u) => { var (ok, err) = await s.DeleteAsync(id, u); return ok ? Results.NoContent() : err.Contains("not found") ? Results.NotFound() : Results.Conflict(new { title = err }); });

// Fields (SQL view + stored procedure endpoints)
api.MapGet("/fields", async (IFieldService s, System.Security.Claims.ClaimsPrincipal u, string q) => Results.Ok((await s.ListAsync(u, q)).Select(MapField)));
api.MapGet("/fields/summary", async (IFieldService s, System.Security.Claims.ClaimsPrincipal u, int? farmId) => Results.Ok(await s.SummaryAsync(u, farmId)));
api.MapGet("/fields/{id:int}/report", async (int id, IFieldService s, System.Security.Claims.ClaimsPrincipal u) => await s.ReportAsync(id, u) is { } r ? Results.Ok(r) : Results.NotFound());
api.MapPost("/fields", async (FieldCreateDto d, IFieldService s, System.Security.Claims.ClaimsPrincipal u) => { var (f, err) = await s.CreateAsync(d, u); return f == null ? Results.BadRequest(new { title = err }) : Results.Created($"/api/fields/{f.Id}", MapField(f)); })
  .RequireAuthorization(new AuthorizeAttribute { Roles = "Farmer,Admin" }).Validate<FieldCreateDto>();
api.MapDelete("/fields/{id:int}", async (int id, IFieldService s, System.Security.Claims.ClaimsPrincipal u) => { var (ok, err) = await s.DeleteAsync(id, u); return ok ? Results.NoContent() : err.Contains("not found") ? Results.NotFound() : Results.Conflict(new { title = err }); });

// Crops: frequently-read list cached in Redis (memory fallback). X-Cache shows HIT/MISS.
api.MapGet("/crops", async (AppDb db, IDistributedCache cache, IConfiguration cfg, HttpContext http) => {
  var kind = AgriExtensions.CacheKind(cfg); var cached = await cache.GetStringAsync("crops:all");
  if (cached != null) { http.Response.Headers["X-Cache"] = $"HIT ({kind})"; return Results.Content(cached, "application/json"); }
  var list = await db.Crops.OrderBy(c => c.Name).Select(c => new { c.Id, c.Name, c.Category, c.GrowingDays, c.Active, FieldCount = c.Fields.Count }).ToListAsync();
  var body = JsonSerializer.Serialize(list, json); await cache.SetStringAsync("crops:all", body, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10) });
  http.Response.Headers["X-Cache"] = $"MISS ({kind})"; return Results.Content(body, "application/json");
});
api.MapPost("/crops", async (Crop c, AppDb db, IDistributedCache cache) => {
  if (await db.Crops.AnyAsync(x => x.Name == c.Name)) return Results.Conflict(new { title = "Crop already exists." });
  c.Id = 0; c.Fields = null; db.Crops.Add(c); await db.SaveChangesAsync(); await cache.RemoveAsync("crops:all"); return Results.Created($"/api/crops/{c.Id}", new { c.Id, c.Name });
}).RequireAuthorization(new AuthorizeAttribute { Roles = Roles.Staff }).Validate<Crop>();

// Soil tests (publishes SoilTestAdded)
api.MapGet("/soiltests", async (ISoilTestService s, System.Security.Claims.ClaimsPrincipal u, int? fieldId) => Results.Ok((await s.ListAsync(u, fieldId)).Select(t => new { t.Id, t.FieldId, FieldName = t.Field.Name, t.SampleDate, t.PH, t.NitrogenKgHa, t.PhosphorusKgHa, t.PotassiumKgHa, t.MoisturePercent })));
api.MapPost("/soiltests", async (SoilTest t, ISoilTestService s, System.Security.Claims.ClaimsPrincipal u) => {
  var (saved, err, published) = await s.AddAsync(t, u); return saved == null ? Results.NotFound(new { title = err }) : Results.Created($"/api/soiltests/{saved.Id}", new { saved.Id, eventPublished = published, warning = err });
}).Validate<SoilTest>();

// Activities
api.MapGet("/activities", async (IActivityService s, System.Security.Claims.ClaimsPrincipal u, string type) => Results.Ok((await s.ListAsync(u, type)).Select(a => new { a.Id, a.FieldId, FieldName = a.Field.Name, a.Type, a.Date, a.Quantity, a.Unit, a.Notes })));
api.MapGet("/activities/export", async (IActivityService s, System.Security.Claims.ClaimsPrincipal u, string type) => Results.File(Encoding.UTF8.GetBytes(await s.ExportCsvAsync(u, type)), "text/csv", "activities.csv"));
api.MapPost("/activities", async (AgriActivity a, IActivityService s, System.Security.Claims.ClaimsPrincipal u) => { var (saved, err) = await s.CreateAsync(a, u); return saved == null ? Results.BadRequest(new { title = err }) : Results.Created($"/api/activities/{saved.Id}", new { saved.Id }); }).Validate<AgriActivity>();

// Yield (recorded yield only)
api.MapGet("/yield", async (IYieldService s, System.Security.Claims.ClaimsPrincipal u) => Results.Ok((await s.ListAsync(u)).Select(y => new { y.Id, y.FieldId, FieldName = y.Field.Name, y.HarvestDate, y.QuantityKg, y.Notes })));
api.MapGet("/yield/report", async (IYieldService s, System.Security.Claims.ClaimsPrincipal u) => Results.Ok(await s.ReportAsync(u)));
api.MapPost("/yield", async (YieldRecord y, IYieldService s, System.Security.Claims.ClaimsPrincipal u) => { var (saved, err) = await s.AddAsync(y, u); return saved == null ? Results.BadRequest(new { title = err }) : Results.Created($"/api/yield/{saved.Id}", new { saved.Id }); }).Validate<YieldRecord>();
app.Run();
