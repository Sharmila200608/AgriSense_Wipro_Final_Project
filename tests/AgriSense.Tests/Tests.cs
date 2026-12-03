using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using AgriSense.AdvisoryApi;
using AgriSense.FieldApi.Data;
using AgriSense.FieldApi.Services;
using AgriSense.SensorApi;
using AgriSense.Shared;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
namespace AgriSense.Tests;

/// <summary>Records published events; can be told to fail (simulates Service Bus being down).</summary>
public class FakePublisher : IEventPublisher {
  public List<(string Queue, object Evt)> Sent = new(); public bool Fail;
  public Task PublishAsync<T>(string queue, T evt, CancellationToken ct = default) { if (Fail) throw new InvalidOperationException("bus down"); Sent.Add((queue, evt)); return Task.CompletedTask; }
}

/// <summary>Field-service test fixture: in-memory SQLite, two farmers (a, b), one field each, one crop.</summary>
public class Ctx : IDisposable {
  readonly SqliteConnection _c = new("DataSource=:memory:"); public AppDb Db; public FakePublisher Pub = new();
  public FarmService Farms; public FieldService Fields; public ActivityService Acts; public SoilTestService Soil; public YieldService Yield; public int FaFarm, FaField, FbField;
  public Ctx() {
    _c.Open(); Db = new AppDb(new DbContextOptionsBuilder<AppDb>().UseSqlite(_c).Options); Db.Database.EnsureCreated();
    var fa = new Farm { FarmerId = "a", Name = "A", Location = "x", TotalAreaAcres = 1 }; var fb = new Farm { FarmerId = "b", Name = "B", Location = "y", TotalAreaAcres = 1 };
    Db.Farms.AddRange(fa, fb); Db.SaveChanges();
    var f1 = new Field { FarmId = fa.Id, Name = "FA", AreaAcres = 2, CropName = "Rice" }; var f2 = new Field { FarmId = fb.Id, Name = "FB", AreaAcres = 1 };
    Db.Fields.AddRange(f1, f2); Db.Crops.Add(new Crop { Name = "Rice" }); Db.SaveChanges(); FaFarm = fa.Id; FaField = f1.Id; FbField = f2.Id;
    var rf = new Repository<Farm>(Db); var rfi = new Repository<Field>(Db);
    Farms = new FarmService(rf, rfi); Fields = new FieldService(Db, rfi, rf, new Repository<Crop>(Db));
    Acts = new ActivityService(new Repository<AgriActivity>(Db), rfi); Yield = new YieldService(new Repository<YieldRecord>(Db), rfi);
    Soil = new SoilTestService(new Repository<SoilTest>(Db), rfi, Pub, NullLogger<SoilTestService>.Instance);
  }
  public static ClaimsPrincipal P(string id, string role = "Farmer") => new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, id), new Claim(ClaimTypes.Role, role) }, "t"));
  public void Dispose() { Db.Dispose(); _c.Dispose(); }
}

// ---------------- Field service: ownership, repository + services ----------------
public class FieldServiceTests : IDisposable {
  readonly Ctx _x = new(); public void Dispose() => _x.Dispose();

  [Fact] public void Farmer_SeesOnlyOwnFarmsAndFields() {
    Assert.Equal("A", Assert.Single(Scope.Farms(_x.Db.Farms, Ctx.P("a")).ToList()).Name);
    Assert.Equal("FA", Assert.Single(Scope.Fields(_x.Db.Fields, Ctx.P("a")).ToList()).Name);
  }
  [Fact] public void Agronomist_SeesAllFarms() => Assert.Equal(2, Scope.Farms(_x.Db.Farms, Ctx.P("z", "Agronomist")).Count());

  [Fact] public async Task Farm_DuplicateNameRejected_ButOtherFarmerMayReuseIt() {
    var (f, err) = await _x.Farms.CreateAsync(new Farm { Name = "A", Location = "z", TotalAreaAcres = 2 }, Ctx.P("a"));
    Assert.Null(f); Assert.Contains("already", err);
    var (ok, _) = await _x.Farms.CreateAsync(new Farm { Name = "A", Location = "z", TotalAreaAcres = 2 }, Ctx.P("b")); Assert.NotNull(ok);
  }
  [Fact] public async Task Farm_DeleteBlockedWhenFieldsExist() { var (ok, err) = await _x.Farms.DeleteAsync(_x.FaFarm, Ctx.P("a")); Assert.False(ok); Assert.Contains("fields", err); }
  [Fact] public async Task Farm_DeleteByOtherFarmerRejected() { var (ok, _) = await _x.Farms.DeleteAsync(_x.FaFarm, Ctx.P("b")); Assert.False(ok); }

  [Fact] public async Task Field_CreateAssignsManyToManyCrops() {
    var cropId = _x.Db.Crops.First().Id;
    var (f, err) = await _x.Fields.CreateAsync(new FieldCreateDto { FarmId = _x.FaFarm, Name = "New", AreaAcres = 1, CropIds = new[] { cropId } }, Ctx.P("a"));
    Assert.Null(err); Assert.Single(f.Crops); Assert.Equal("Rice", f.CropName);
    Assert.Single(_x.Db.Crops.Include(c => c.Fields).First().Fields.Where(x => x.Name == "New"));
  }
  [Fact] public async Task Field_CreateOnForeignFarmRejected() { var (f, _) = await _x.Fields.CreateAsync(new FieldCreateDto { FarmId = _x.FaFarm, Name = "X", AreaAcres = 1 }, Ctx.P("b")); Assert.Null(f); }
  [Fact] public async Task Field_SearchFiltersByName() => Assert.Single(await _x.Fields.ListAsync(Ctx.P("z", "Admin"), "FB"));
  [Fact] public async Task Field_DeleteBlockedWhenItHasHistory() {
    await _x.Acts.CreateAsync(new AgriActivity { FieldId = _x.FaField, Type = "Sowing" }, Ctx.P("a"));
    var (ok, err) = await _x.Fields.DeleteAsync(_x.FaField, Ctx.P("a")); Assert.False(ok); Assert.Contains("history", err);
  }
  [Fact] public async Task Field_ReportComputesAverageAndTotals() {
    _x.Db.SoilTests.AddRange(new SoilTest { FieldId = _x.FaField, PH = 6, SampleDate = DateTime.Today }, new SoilTest { FieldId = _x.FaField, PH = 8, SampleDate = DateTime.Today });
    _x.Db.YieldRecords.Add(new YieldRecord { FieldId = _x.FaField, HarvestDate = DateTime.Today, QuantityKg = 120 }); _x.Db.SaveChanges();
    var r = await _x.Fields.ReportAsync(_x.FaField, Ctx.P("a")); Assert.Equal(7, r.AvgPH); Assert.Equal(2, r.SoilTestCount); Assert.Equal(120, r.TotalYieldKg);
    Assert.Null(await _x.Fields.ReportAsync(_x.FaField, Ctx.P("b"))); // other farmer cannot read it
  }

  [Fact] public async Task Activity_InvalidTypeRejected() { var (a, _) = await _x.Acts.CreateAsync(new AgriActivity { FieldId = _x.FaField, Type = "Hacking" }, Ctx.P("a")); Assert.Null(a); }
  [Fact] public async Task Activity_ForeignFieldRejected() { var (a, _) = await _x.Acts.CreateAsync(new AgriActivity { FieldId = _x.FaField, Type = "Sowing" }, Ctx.P("b")); Assert.Null(a); }
  [Fact] public async Task Activity_ExportEscapesFormulaInjection() {
    await _x.Acts.CreateAsync(new AgriActivity { FieldId = _x.FaField, Type = "Other", Notes = "=HYPERLINK(\"http://evil\")" }, Ctx.P("a"));
    var csv = await _x.Acts.ExportCsvAsync(Ctx.P("a"), null); Assert.Contains("\"'=HYPERLINK", csv); Assert.StartsWith("Date,Field,Type", csv);
  }

  [Fact] public async Task Yield_ReportGivesKgPerAcre_AndOnlyOwnFields() {
    await _x.Yield.AddAsync(new YieldRecord { FieldId = _x.FaField, HarvestDate = DateTime.Today, QuantityKg = 500 }, Ctx.P("a")); // FA = 2 acres
    var row = Assert.Single(await _x.Yield.ReportAsync(Ctx.P("a"))); Assert.Equal(250, row.KgPerAcre);
    Assert.Empty(await _x.Yield.ReportAsync(Ctx.P("b")));
  }
}

// ---------------- SoilTestAdded event (publisher is faked) ----------------
public class SoilTestEventTests : IDisposable {
  readonly Ctx _x = new(); public void Dispose() => _x.Dispose();

  [Fact] public async Task SoilTest_PublishesSoilTestAddedEvent_AndRaisesCSharpEvent() {
    int raised = 0; _x.Soil.SoilTestSaved += (_, _) => raised++;
    var (t, err, published) = await _x.Soil.AddAsync(new SoilTest { FieldId = _x.FaField, PH = 6.5, SampleDate = DateTime.Today }, Ctx.P("a"));
    Assert.NotNull(t); Assert.Null(err); Assert.True(published); Assert.Equal(1, raised);
    var sent = Assert.Single(_x.Pub.Sent); Assert.Equal("soiltestadded", sent.Queue);
    var evt = Assert.IsType<SoilTestAdded>(sent.Evt); Assert.Equal(_x.FaField, evt.FieldId); Assert.Equal("a", evt.OwnerId); Assert.Equal(6.5, evt.PH);
  }
  [Fact] public async Task SoilTest_OnOtherFarmersField_IsRejectedAndNothingPublished() {
    var (t, err, published) = await _x.Soil.AddAsync(new SoilTest { FieldId = _x.FaField, PH = 6.5, SampleDate = DateTime.Today }, Ctx.P("b"));
    Assert.Null(t); Assert.NotNull(err); Assert.False(published); Assert.Empty(_x.Pub.Sent); Assert.Equal(0, _x.Db.SoilTests.Count());
  }
  [Fact] public async Task SoilTest_IsKeptWhenPublishingFails() {
    _x.Pub.Fail = true;
    var (t, err, published) = await _x.Soil.AddAsync(new SoilTest { FieldId = _x.FaField, PH = 6.5, SampleDate = DateTime.Today }, Ctx.P("a"));
    Assert.NotNull(t); Assert.False(published); Assert.Contains("could not be published", err); Assert.Equal(1, _x.Db.SoilTests.Count());
  }
}

// ---------------- Validation (annotations, custom attribute, IValidatableObject) ----------------
public class ValidationTests {
  static bool Valid(object o) => Validator.TryValidateObject(o, new ValidationContext(o), new List<ValidationResult>(), true);
  [Fact] public void NotFutureDate_RejectsTomorrow() => Assert.False(Valid(new SoilTest { PH = 6, SampleDate = DateTime.Today.AddDays(1) }));
  [Fact] public void NotFutureDate_AcceptsToday() => Assert.True(Valid(new SoilTest { PH = 6, SampleDate = DateTime.Today }));
  [Fact] public void SoilTest_PhRangeEnforced() => Assert.False(Valid(new SoilTest { PH = 15, SampleDate = DateTime.Today }));
  [Fact] public void Activity_QuantityRequiresUnit() {
    var a = new AgriActivity { Type = "Other", Quantity = 5 }; var r = new List<ValidationResult>();
    Assert.False(Validator.TryValidateObject(a, new ValidationContext(a), r, true)); Assert.Contains(r, x => x.ErrorMessage.Contains("Unit"));
  }
  [Fact] public void Activity_IrrigationRequiresQuantity() => Assert.False(Valid(new AgriActivity { Type = "Irrigation" }));
}

// ---------------- Sensor service: CSV import parsing ----------------
public class WeatherCsvTests {
  const string H = "field,recorded_at,temperature_c,humidity_pct,rainfall_mm\n";
  [Fact] public void ValidRow_IsParsed() { var r = WeatherCsv.Parse(H + "North Field,2026-10-20 06:00,27.5,72,0.5"); Assert.Single(r.Rows); Assert.Empty(r.Errors); Assert.Equal(27.5, r.Rows[0].Temp); }
  [Fact] public void InvalidRows_ReportLineNumbers() {
    var r = WeatherCsv.Parse(H + "A,2026-10-20,999,50,0\nA,not-a-date,20,50,0\nA,2026-10-20,20,50");
    Assert.Empty(r.Rows); Assert.Equal(3, r.Errors.Count); Assert.Contains("Line 2", r.Errors[0]);
  }
  [Fact] public void WrongHeader_IsRejected() => Assert.Single(WeatherCsv.Parse("a,b,c\n1,2,3").Errors);
  [Fact] public void BlankLines_AreSkipped() => Assert.Single(WeatherCsv.Parse(H + "\nA,2026-10-20 06:00,20,50,0\n\n").Rows);
}

// ---------------- Advisory service: rule engine, idempotent handler, M3 Tamil flag ----------------
public class AdvisoryTests {
  static SoilTestAdded E(int id = 1, double ph = 6.5, double? moisture = 30, double? n = 1, string crop = "Rice", int ageDays = 0) =>
    new(id, 1, "F1", crop, "owner", DateTime.Today.AddDays(-ageDays), ph, n, n, n, moisture);

  [Fact] public void AcidicLowMoisture_RecommendsLimingAndIrrigation() {
    var a = AdvisoryEngine.Generate(E(ph: 5.0, moisture: 10)); Assert.Contains("acidic", a.Recommendation); Assert.Contains("irrigation", a.Recommendation); Assert.Contains("pH 5", a.Reasoning);
  }
  [Fact] public void MissingData_IsReportedNotAssumed() {
    var a = AdvisoryEngine.Generate(E(moisture: null, n: null, crop: "", ageDays: 400));
    Assert.Contains("Missing/limited data", a.Recommendation); Assert.Contains("older than 180", a.Recommendation); Assert.Contains("No crop registered", a.Recommendation); Assert.Contains("moisture not recorded", a.Recommendation);
  }
  [Fact] public void TamilText_OnlyCreatedWhenFlagIsOn() {
    var off = AdvisoryEngine.Generate(E(ph: 5.0), false); Assert.Null(off.RecommendationTa); Assert.Null(off.TitleTa);
    var on = AdvisoryEngine.Generate(E(ph: 5.0), true); Assert.False(string.IsNullOrWhiteSpace(on.RecommendationTa)); Assert.Contains("வயலுக்கான ஆலோசனை", on.TitleTa); Assert.Equal(on.Recommendation.Contains("irrigation"), on.RecommendationTa.Contains("நீர்ப்பாசனம்"));
  }
  [Fact] public async Task Handler_IsIdempotent_SameEventTwiceCreatesOneAdvisory() {
    using var c = new SqliteConnection("DataSource=:memory:"); c.Open();
    using var db = new AdvisoryDb(new DbContextOptionsBuilder<AdvisoryDb>().UseSqlite(c).Options); db.Database.EnsureCreated();
    await AdvisoryHandler.HandleAsync(db, E(7), true); await AdvisoryHandler.HandleAsync(db, E(7), true);
    var adv = Assert.Single(db.Advisories.ToList()); Assert.Equal("PendingReview", adv.Status); Assert.Equal(7, adv.SourceSoilTestId); Assert.NotNull(adv.RecommendationTa);
  }
}

// ---------------- M4: RAG retrieval + agent rules ----------------
public class AgentTests {
  static readonly GuideIndex G = new(new[] {
    ("rice", "# Rice\n## Soil pH\nRice prefers pH 5.5-7.0.\n## Irrigation\nIrrigation trigger: soil moisture below 30%. Keep fields moist.\n## Fertiliser\nTarget (kg/ha): N 280-420, P 11-22, K 110-280. Split nitrogen."),
    ("maize", "# Maize\n## Irrigation\nIrrigation trigger: soil moisture below 25%. Avoid waterlogging.\n## Fertiliser\nTarget (kg/ha): N 280-420, P 12-24, K 120-250."),
    ("general", "# General\n## Irrigation\nIrrigation trigger: soil moisture below 25%.\n## Fertiliser\nTarget (kg/ha): N 200-400, P 10-25, K 100-250.") });
  static FieldFacts F(string crop, double? moisture = 18, double? n = 200, double? rain = 2) => new(1, "F", crop, DateTime.Today, 6.5, n, 15, 150, moisture, 3, rain, 28);
  
  [Fact] public void Retrieval_ReturnsOnlyTheCropsOwnGuide() { var hits = G.Search("irrigation soil moisture", "rice", 3); Assert.NotEmpty(hits); Assert.All(hits, h => Assert.Equal("rice", h.Chunk.Crop)); Assert.Equal("Irrigation", hits[0].Chunk.Heading); }
  [Fact] public void Retrieval_FallsBackToGeneralGuide_ForUnknownCrop() => Assert.All(G.Search("irrigation moisture", "banana"), h => Assert.Equal("general", h.Chunk.Crop));
  [Fact] public void LowMoisture_UsesGuideThreshold_AndRecommendsIrrigation() { var p = AgentRules.Plan(F("Rice"), G); Assert.Contains("below the guide trigger 30%", p.Irrigation[0]); Assert.Contains("irrigate soon", p.Irrigation[0]); }
  [Fact] public void RecentHeavyRain_HoldsIrrigation() { var p = AgentRules.Plan(F("Rice", rain: 40), G); Assert.Contains("re-measure", p.Irrigation[0]); }
  [Fact] public void Fertiliser_ComparesNutrientsToGuideRanges() { var p = AgentRules.Plan(F("Rice"), G); Assert.Contains(p.Fertiliser, x => x.Contains("below the guide range 280-420")); Assert.Contains(p.Fertiliser, x => x.Contains("Phosphorus") && x.Contains("within")); }
  [Fact] public void MissingData_AsksForTestInsteadOfGuessing() { var p = AgentRules.Plan(F("Rice", moisture: null, n: null), G); Assert.Contains("measure moisture", p.Irrigation[0]); Assert.Contains("complete a soil test", p.Fertiliser[0]); }
  [Fact] public void Plan_ReportsTheGuidePassagesItUsed() => Assert.NotEmpty(AgentRules.Plan(F("Maize"), G).Used);
}
