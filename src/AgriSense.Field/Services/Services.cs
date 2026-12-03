using System.Globalization;
using System.Security.Claims;
using System.Text;
using AgriSense.FieldApi.Data;
using AgriSense.Shared;
using Microsoft.EntityFrameworkCore;
namespace AgriSense.FieldApi.Services;

/// <summary>Single place for ownership rules: farmers see own data, agronomists/admins see all.</summary>
public static class Scope {
  public static bool IsStaff(ClaimsPrincipal u) => u.IsInRole("Agronomist") || u.IsInRole("Admin");
  public static string Uid(ClaimsPrincipal u) => u.FindFirstValue(ClaimTypes.NameIdentifier);
  public static IQueryable<Farm> Farms(IQueryable<Farm> q, ClaimsPrincipal u) { var s = IsStaff(u); var id = Uid(u); return q.Where(f => s || f.FarmerId == id); }
  public static IQueryable<Field> Fields(IQueryable<Field> q, ClaimsPrincipal u) { var s = IsStaff(u); var id = Uid(u); return q.Where(f => s || f.Farm.FarmerId == id); }
}
public static class CsvSafe { public static string Cell(string s) { if (s == null) return "\"\""; if (s.Length > 0 && "=+-@\t\r".IndexOf(s[0]) >= 0) s = "'" + s; return "\"" + s.Replace("\"", "\"\"") + "\""; } }

// ---- Repository pattern (generic) ----
public interface IRepository<T> where T : class { IQueryable<T> Query(); Task AddAsync(T e); void Remove(T e); Task SaveAsync(); }
public class Repository<T> : IRepository<T> where T : class {
  private readonly AppDb _db; public Repository(AppDb db) { _db = db; }
  public IQueryable<T> Query() => _db.Set<T>(); public async Task AddAsync(T e) => await _db.Set<T>().AddAsync(e); public void Remove(T e) => _db.Set<T>().Remove(e); public Task SaveAsync() => _db.SaveChangesAsync();
}

// ---- Service layer ----
public interface ISoilTestService { event EventHandler<SoilTest> SoilTestSaved; Task<List<SoilTest>> ListAsync(ClaimsPrincipal u, int? fieldId); Task<(SoilTest test, string error, bool published)> AddAsync(SoilTest t, ClaimsPrincipal u); }
public class SoilTestService : ISoilTestService {
  private readonly IRepository<SoilTest> _tests; private readonly IRepository<Field> _fields; private readonly IEventPublisher _pub; private readonly ILogger<SoilTestService> _log;
  public event EventHandler<SoilTest> SoilTestSaved;
  public SoilTestService(IRepository<SoilTest> tests, IRepository<Field> fields, IEventPublisher pub, ILogger<SoilTestService> log) { _tests = tests; _fields = fields; _pub = pub; _log = log; }
  public async Task<List<SoilTest>> ListAsync(ClaimsPrincipal u, int? fieldId) {
    var ids = Scope.Fields(_fields.Query(), u).Select(f => f.Id);
    return await _tests.Query().Include(t => t.Field).Where(t => ids.Contains(t.FieldId) && (fieldId == null || t.FieldId == fieldId)).OrderByDescending(t => t.SampleDate).Take(300).ToListAsync();
  }
  /// <summary>Saves the soil test, raises a C# event, then publishes SoilTestAdded. The soil test is kept even if publishing fails.</summary>
  public async Task<(SoilTest test, string error, bool published)> AddAsync(SoilTest t, ClaimsPrincipal user) {
    var field = await Scope.Fields(_fields.Query(), user).Include(f => f.Farm).FirstOrDefaultAsync(f => f.Id == t.FieldId);
    if (field == null) return (null, "Field not found or not accessible.", false);
    t.Id = 0; t.Field = null; t.CreatedByUserId = Scope.Uid(user); await _tests.AddAsync(t); await _tests.SaveAsync(); SoilTestSaved?.Invoke(this, t);
    try { await _pub.PublishAsync("soiltestadded", new SoilTestAdded(t.Id, field.Id, field.Name, field.CropName, field.Farm.FarmerId, t.SampleDate, t.PH, t.NitrogenKgHa, t.PhosphorusKgHa, t.PotassiumKgHa, t.MoisturePercent)); return (t, null, true); }
    catch (Exception ex) { _log.LogError(ex, "Publishing SoilTestAdded failed for {Id}", t.Id); return (t, "Soil test saved, but the SoilTestAdded event could not be published.", false); }
  }
}

public interface IFarmService { Task<List<Farm>> ListAsync(ClaimsPrincipal u); Task<Farm> GetAsync(int id, ClaimsPrincipal u); Task<(Farm farm, string error)> CreateAsync(Farm f, ClaimsPrincipal u); Task<(bool ok, string error)> DeleteAsync(int id, ClaimsPrincipal u); Task<bool> NameTakenAsync(string name, ClaimsPrincipal u); }
public class FarmService : IFarmService {
  private readonly IRepository<Farm> _farms; private readonly IRepository<Field> _fields;
  public FarmService(IRepository<Farm> farms, IRepository<Field> fields) { _farms = farms; _fields = fields; }
  public Task<List<Farm>> ListAsync(ClaimsPrincipal u) => Scope.Farms(_farms.Query(), u).OrderBy(f => f.Name).ToListAsync();
  public Task<Farm> GetAsync(int id, ClaimsPrincipal u) => Scope.Farms(_farms.Query(), u).FirstOrDefaultAsync(f => f.Id == id);
  public Task<bool> NameTakenAsync(string name, ClaimsPrincipal u) { var uid = Scope.Uid(u); return _farms.Query().AnyAsync(f => f.FarmerId == uid && f.Name == name); }
  public async Task<(Farm farm, string error)> CreateAsync(Farm f, ClaimsPrincipal u) {
    if (await NameTakenAsync(f.Name, u)) return (null, "You already have a farm with this name.");
    f.Id = 0; f.FarmerId = Scope.Uid(u); await _farms.AddAsync(f); await _farms.SaveAsync(); return (f, null);
  }
  public async Task<(bool ok, string error)> DeleteAsync(int id, ClaimsPrincipal u) {
    var f = await GetAsync(id, u); if (f == null) return (false, "Farm not found.");
    if (!(u.IsInRole("Admin") || f.FarmerId == Scope.Uid(u))) return (false, "Only the owner or an admin can delete this farm.");
    if (await _fields.Query().AnyAsync(x => x.FarmId == id)) return (false, "Remove the farm's fields first.");
    _farms.Remove(f); await _farms.SaveAsync(); return (true, null);
  }
}

public interface IFieldService {
  Task<List<Field>> ListAsync(ClaimsPrincipal u, string q); Task<(Field field, string error)> CreateAsync(FieldCreateDto d, ClaimsPrincipal u); Task<(bool ok, string error)> DeleteAsync(int id, ClaimsPrincipal u);
  Task<List<FieldSummary>> SummaryAsync(ClaimsPrincipal u, int? farmId); Task<FieldReportRow> ReportAsync(int fieldId, ClaimsPrincipal u);
}
public class FieldService : IFieldService {
  private readonly AppDb _db; private readonly IRepository<Field> _fields; private readonly IRepository<Farm> _farms; private readonly IRepository<Crop> _crops;
  public FieldService(AppDb db, IRepository<Field> fields, IRepository<Farm> farms, IRepository<Crop> crops) { _db = db; _fields = fields; _farms = farms; _crops = crops; }
  public Task<List<Field>> ListAsync(ClaimsPrincipal u, string q) {
    var query = Scope.Fields(_fields.Query(), u).Include(f => f.Farm).Include(f => f.Crops).AsQueryable();
    if (!string.IsNullOrWhiteSpace(q)) query = query.Where(f => f.Name.Contains(q) || f.Farm.Name.Contains(q) || (f.CropName != null && f.CropName.Contains(q)));
    return query.OrderBy(f => f.Name).ToListAsync();
  }
  public async Task<(Field field, string error)> CreateAsync(FieldCreateDto d, ClaimsPrincipal u) {
    var farm = await Scope.Farms(_farms.Query(), u).FirstOrDefaultAsync(x => x.Id == d.FarmId); if (farm == null) return (null, "Invalid farm.");
    var f = new Field { FarmId = d.FarmId, Name = d.Name, AreaAcres = d.AreaAcres, SoilType = d.SoilType, CropName = d.CropName, Latitude = d.Latitude, Longitude = d.Longitude };
    var ids = d.CropIds;
    if (ids != null && ids.Length > 0) { f.Crops = await _crops.Query().Where(c => ids.Contains(c.Id) && c.Active).ToListAsync(); if (string.IsNullOrWhiteSpace(f.CropName) && f.Crops.Count > 0) f.CropName = f.Crops.First().Name; }
    await _fields.AddAsync(f); await _fields.SaveAsync(); f.Farm = farm; return (f, null);
  }
  public async Task<(bool ok, string error)> DeleteAsync(int id, ClaimsPrincipal u) {
    var f = await Scope.Fields(_fields.Query(), u).Include(x => x.Farm).FirstOrDefaultAsync(x => x.Id == id); if (f == null) return (false, "Field not found.");
    if (!(u.IsInRole("Admin") || f.Farm.FarmerId == Scope.Uid(u))) return (false, "Only the owner or an admin can delete this field.");
    if (await _db.SoilTests.AnyAsync(x => x.FieldId == id) || await _db.Activities.AnyAsync(x => x.FieldId == id) || await _db.YieldRecords.AnyAsync(x => x.FieldId == id)) return (false, "This field has history (soil tests, activities or yield) and cannot be deleted.");
    _fields.Remove(f); await _fields.SaveAsync(); return (true, null);
  }
  /// <summary>Uses SQL view vw_FieldSummary on SQL Server; LINQ fallback on other providers.</summary>
  public async Task<List<FieldSummary>> SummaryAsync(ClaimsPrincipal u, int? farmId) {
    if (_db.Database.IsSqlServer()) {
      var farmIds = Scope.Farms(_farms.Query(), u).Select(x => x.Id);
      var q = _db.Set<FieldSummary>().Where(s => farmIds.Contains(s.FarmId)); if (farmId != null) q = q.Where(s => s.FarmId == farmId);
      return await q.OrderBy(s => s.FieldName).ToListAsync();
    }
    return await Scope.Fields(_fields.Query(), u).Where(f => farmId == null || f.FarmId == farmId).Select(f => new FieldSummary { FieldId = f.Id, FieldName = f.Name, FarmId = f.FarmId, FarmName = f.Farm.Name, AreaAcres = f.AreaAcres, LastSoilTestAt = f.LastSoilTestAt,
      SoilTestCount = _db.SoilTests.Count(t => t.FieldId == f.Id), ActivityCount = _db.Activities.Count(a => a.FieldId == f.Id) }).OrderBy(s => s.FieldName).ToListAsync();
  }
  /// <summary>Uses stored procedure sp_FieldReport on SQL Server; LINQ fallback elsewhere.</summary>
  public async Task<FieldReportRow> ReportAsync(int id, ClaimsPrincipal u) {
    if (!await Scope.Fields(_fields.Query(), u).AnyAsync(f => f.Id == id)) return null;
    if (_db.Database.IsSqlServer()) return (await _db.Set<FieldReportRow>().FromSqlInterpolated($"EXEC sp_FieldReport {id}").ToListAsync()).FirstOrDefault();
    return new FieldReportRow { FieldId = id, AvgPH = await _db.SoilTests.Where(t => t.FieldId == id).Select(t => (double?)t.PH).AverageAsync(), SoilTestCount = await _db.SoilTests.CountAsync(t => t.FieldId == id),
      ActivityCount = await _db.Activities.CountAsync(a => a.FieldId == id), TotalYieldKg = await _db.YieldRecords.Where(y => y.FieldId == id).SumAsync(y => y.QuantityKg) };
  }
}

public interface IActivityService { Task<List<AgriActivity>> ListAsync(ClaimsPrincipal u, string type); Task<(AgriActivity act, string error)> CreateAsync(AgriActivity a, ClaimsPrincipal u); Task<string> ExportCsvAsync(ClaimsPrincipal u, string type); }
public class ActivityService : IActivityService {
  public static readonly string[] Types = { "Sowing", "Irrigation", "Fertilizer application", "Pesticide application", "Weeding", "Harvesting", "Other" };
  private readonly IRepository<AgriActivity> _acts; private readonly IRepository<Field> _fields;
  public ActivityService(IRepository<AgriActivity> acts, IRepository<Field> fields) { _acts = acts; _fields = fields; }
  public async Task<List<AgriActivity>> ListAsync(ClaimsPrincipal u, string type) {
    var ids = Scope.Fields(_fields.Query(), u).Select(f => f.Id);
    var q = _acts.Query().Include(a => a.Field).Where(a => ids.Contains(a.FieldId)); if (!string.IsNullOrEmpty(type)) q = q.Where(a => a.Type == type);
    return await q.OrderByDescending(a => a.Date).Take(500).ToListAsync();
  }
  public async Task<(AgriActivity act, string error)> CreateAsync(AgriActivity a, ClaimsPrincipal u) {
    if (!Types.Contains(a.Type)) return (null, "Invalid activity type.");
    if (!await Scope.Fields(_fields.Query(), u).AnyAsync(f => f.Id == a.FieldId)) return (null, "Invalid field.");
    a.Id = 0; a.Field = null; a.CreatedByUserId = Scope.Uid(u); await _acts.AddAsync(a); await _acts.SaveAsync(); return (a, null);
  }
  public async Task<string> ExportCsvAsync(ClaimsPrincipal u, string type) {
    var sb = new StringBuilder("Date,Field,Type,Quantity,Unit,Notes\n");
    foreach (var a in await ListAsync(u, type)) sb.AppendLine(string.Join(",", a.Date.ToString("yyyy-MM-dd"), CsvSafe.Cell(a.Field.Name), CsvSafe.Cell(a.Type), a.Quantity?.ToString(CultureInfo.InvariantCulture) ?? "", CsvSafe.Cell(a.Unit), CsvSafe.Cell(a.Notes)));
    return sb.ToString();
  }
}

public record YieldRow(string FieldName, string CropName, int Records, double TotalKg, double KgPerAcre);
public interface IYieldService { Task<(YieldRecord y, string error)> AddAsync(YieldRecord y, ClaimsPrincipal u); Task<List<YieldRecord>> ListAsync(ClaimsPrincipal u); Task<List<YieldRow>> ReportAsync(ClaimsPrincipal u); }
public class YieldService : IYieldService {
  private readonly IRepository<YieldRecord> _y; private readonly IRepository<Field> _f;
  public YieldService(IRepository<YieldRecord> y, IRepository<Field> f) { _y = y; _f = f; }
  public async Task<(YieldRecord y, string error)> AddAsync(YieldRecord y, ClaimsPrincipal u) {
    if (!await Scope.Fields(_f.Query(), u).AnyAsync(f => f.Id == y.FieldId)) return (null, "Invalid field.");
    y.Id = 0; y.Field = null; y.CreatedByUserId = Scope.Uid(u); await _y.AddAsync(y); await _y.SaveAsync(); return (y, null);
  }
  public async Task<List<YieldRecord>> ListAsync(ClaimsPrincipal u) { var ids = Scope.Fields(_f.Query(), u).Select(f => f.Id); return await _y.Query().Include(r => r.Field).Where(r => ids.Contains(r.FieldId)).OrderByDescending(r => r.HarvestDate).Take(200).ToListAsync(); }
  /// <summary>Recorded yield only (no estimates). Fields without harvest records do not appear.</summary>
  public async Task<List<YieldRow>> ReportAsync(ClaimsPrincipal u) {
    var fields = await Scope.Fields(_f.Query(), u).ToListAsync(); var ids = fields.Select(f => f.Id).ToList();
    var sums = await _y.Query().Where(r => ids.Contains(r.FieldId)).GroupBy(r => r.FieldId).Select(g => new { g.Key, N = g.Count(), T = g.Sum(x => x.QuantityKg) }).ToListAsync();
    return sums.Select(s => { var f = fields.First(x => x.Id == s.Key); return new YieldRow(f.Name, f.CropName ?? "-", s.N, Math.Round(s.T, 1), Math.Round(s.T / f.AreaAcres, 1)); }).OrderBy(r => r.FieldName).ToList();
  }
}
