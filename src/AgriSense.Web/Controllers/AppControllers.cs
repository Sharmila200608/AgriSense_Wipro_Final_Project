using System.Security.Claims;
using System.Text.Json;
using AgriSense.Web.Data;
using AgriSense.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
namespace AgriSense.Web.Controllers;

/// <summary>Thin MVC controllers: every action calls the Ocelot gateway through ApiClient (JWT forwarded).</summary>
public abstract class AppController : Controller {
  protected readonly ApiClient Api; protected AppController(ApiClient api) { Api = api; }
  protected static string Q(string name, string v) => string.IsNullOrWhiteSpace(v) ? "" : $"?{name}=" + Uri.EscapeDataString(v);
  protected async Task<List<T>> ListAsync<T>(string path) => (await Api.GetAsync<List<T>>(path)).Data ?? new List<T>();
  protected void AddApiErrors<T>(ApiResult<T> r, string fallbackKey = "") {
    if (r.Errors != null) { foreach (var kv in r.Errors) foreach (var m in kv.Value) ModelState.AddModelError(kv.Key ?? "", m); }
    else ModelState.AddModelError(fallbackKey, r.Error ?? "Request failed (" + r.Status + ").");
  }
}

[AllowAnonymous]
public class HomeController : AppController {
  public HomeController(ApiClient api) : base(api) { }
  public async Task<IActionResult> Index() {
    var vm = new HomeVm();
    try { var r = await Api.GetAsync<StatsDto>("/api/public/stats"); if (r.Ok && r.Data != null) { vm.Farms = r.Data.Farms; vm.Fields = r.Data.Fields; vm.SoilTests = r.Data.SoilTests; vm.Crops = r.Data.Crops; } }
    catch (HttpRequestException) { TempData["err"] = "The API gateway is not reachable. Start run-all.bat."; }
    return View(vm);
  }
  public IActionResult Status(int code = 500) { ViewBag.Code = code; return View(); }
  public IActionResult Error() { ViewBag.Code = 500; return View("Status"); }
}

[AllowAnonymous]
public class AccountController : AppController {
  public AccountController(ApiClient api) : base(api) { }
  [HttpGet] public IActionResult Login() => View(new LoginVm());
  [HttpPost] public async Task<IActionResult> Login(LoginVm m) {
    if (!ModelState.IsValid) return View(m);
    var r = await Api.PostAsync<LoginResp>("/api/auth/login", new { email = m.Email, password = m.Password });
    if (!r.Ok) { ModelState.AddModelError("", r.Error ?? "Invalid email or password."); return View(m); }
    await SignInUser(r.Data); return RedirectToAction("Index", "Dashboard");
  }
  [HttpGet] public IActionResult Register() => View(new RegisterVm());
  [HttpPost] public async Task<IActionResult> Register(RegisterVm m) {
    if (!ModelState.IsValid) return View(m);
    var r = await Api.PostAsync<LoginResp>("/api/auth/register", new { fullName = m.FullName, email = m.Email, password = m.Password });
    if (!r.Ok) { AddApiErrors(r); return View(m); }
    await SignInUser(r.Data); return RedirectToAction("Index", "Dashboard");
  }
  [HttpPost, Authorize] public async Task<IActionResult> Logout() { await HttpContext.SignOutAsync(); return RedirectToAction("Index", "Home"); }
  public IActionResult Denied() => View();
  async Task SignInUser(LoginResp d) {
    var claims = new[] { new Claim(ClaimTypes.NameIdentifier, d.Id), new Claim(ClaimTypes.Name, d.Email), new Claim(ClaimTypes.Role, d.Role) };
    var props = new AuthenticationProperties(); props.StoreTokens(new[] { new AuthenticationToken { Name = "access_token", Value = d.Token } });
    await HttpContext.SignInAsync(new ClaimsPrincipal(new ClaimsIdentity(claims, "Cookies")), props);
  }
}

/// <summary>One controller, three role-specific dashboards built from the services' data.</summary>
public class DashboardController : AppController {
  public DashboardController(ApiClient api) : base(api) { }
  public async Task<IActionResult> Index() {
    var fT = ListAsync<Field>("/api/fields"); var sT = ListAsync<SoilTest>("/api/soiltests"); var aT = ListAsync<AgriActivity>("/api/activities");
    var vT = ListAsync<Advisory>("/api/advisories"); var wT = ListAsync<WeatherReading>("/api/weather"); var mT = ListAsync<Farm>("/api/farms");
    await Task.WhenAll(fT, sT, aT, vT, wT, mT);
    var fields = fT.Result; var tests = sT.Result; var acts = aT.Result; var adv = vT.Result; var wx = wT.Result;
    var last = tests.OrderByDescending(t => t.SampleDate).Take(10).Reverse().ToList();
    var days = wx.GroupBy(w => w.RecordedAt.Date).OrderBy(g => g.Key).TakeLast(14).ToList();
    var st = adv.GroupBy(a => a.Status).Select(g => new { g.Key, N = g.Count() }).ToList(); var ac = acts.GroupBy(a => a.Type).Select(g => new { g.Key, N = g.Count() }).ToList();
    var vm = new DashboardVm { Farms = mT.Result.Count, Fields = fields.Count, SoilTests = tests.Count, Readings = wx.Count, Activities = acts.Count, Pending = adv.Count(a => a.Status == "PendingReview"), TotalAdvisories = adv.Count,
      Recent = adv.Take(4).ToList(), PrevPage = HttpContext.Session.GetString("PrevPage"),
      PhJson = JsonSerializer.Serialize(new { labels = last.Select(t => t.FieldName + " " + t.SampleDate.ToString("dd MMM")), values = last.Select(t => t.PH) }),
      StatusJson = JsonSerializer.Serialize(new { labels = st.Select(x => x.Key), values = st.Select(x => x.N) }), ActJson = JsonSerializer.Serialize(new { labels = ac.Select(x => x.Key), values = ac.Select(x => x.N) }),
      WxJson = JsonSerializer.Serialize(new { labels = days.Select(g => g.Key.ToString("dd MMM")), temp = days.Select(g => Math.Round(g.Average(w => w.TemperatureC), 1)), rain = days.Select(g => g.Sum(w => w.RainfallMm)) }) };
    bool staff = User.IsInRole("Agronomist") || User.IsInRole("Admin"), admin = User.IsInRole("Admin"); var cutoff = DateTime.Today.AddDays(-180);
    if (staff) { vm.Stale = fields.Where(f => f.LastSoilTestAt == null || f.LastSoilTestAt < cutoff).OrderBy(f => f.LastSoilTestAt).Take(8).ToList(); vm.PendingList = adv.Where(a => a.Status == "PendingReview").OrderBy(a => a.CreatedAt).Take(6).ToList(); }
    if (admin) {
      var users = await ListAsync<UserRow>("/api/auth/users"); var roles = new[] { "Farmer", "Agronomist", "Admin" };
      vm.Users = users.Count; vm.RolesJson = JsonSerializer.Serialize(new { labels = roles, values = roles.Select(r => users.Count(u => u.Roles == r)) });
      vm.Imports = await ListAsync<ImportBatch>("/api/weather/imports"); vm.ImportsOk = vm.Imports.Count(i => i.Errors == 0); vm.ImportsFail = vm.Imports.Count(i => i.Errors > 0);
    }
    return View(admin ? "Admin" : staff ? "Agronomist" : "Farmer", vm);
  }
}

public class FarmsController : AppController {
  public FarmsController(ApiClient api) : base(api) { }
  public async Task<IActionResult> Index() => View(await ListAsync<Farm>("/api/farms"));
  [HttpGet("farms/{id:int:min(1)}")] // attribute routing + route constraint
  public async Task<IActionResult> Details(int id) {
    var f = await Api.GetAsync<Farm>("/api/farms/" + id); if (!f.Ok) return NotFound();
    ViewBag.Fields = await ListAsync<FieldSummary>("/api/fields/summary?farmId=" + id); return View(f.Data);
  }
  public IActionResult Create() => View(new Farm());
  [HttpPost] public async Task<IActionResult> Create(Farm m) {
    if (!ModelState.IsValid) return View(m);
    var r = await Api.PostAsync<Farm>("/api/farms", m); if (!r.Ok) { AddApiErrors(r, "Name"); return View(m); }
    TempData["ok"] = "Farm created."; return RedirectToAction(nameof(Index));
  }
  [HttpPost] public async Task<IActionResult> Delete(int id) { var r = await Api.DeleteAsync("/api/farms/" + id); TempData[r.Ok ? "ok" : "err"] = r.Ok ? "Farm deleted." : r.Error; return RedirectToAction(nameof(Index)); }
  [AcceptVerbs("GET", "POST")] public async Task<IActionResult> CheckName(string name) => Json((await Api.GetAsync<bool>("/api/farms/check-name" + Q("name", name))).Data);
}

public class FieldsController : AppController {
  public FieldsController(ApiClient api) : base(api) { }
  public async Task<IActionResult> Index(string q) { ViewBag.Q = q; return View(await ListAsync<Field>("/api/fields" + Q("q", q))); }
  public async Task<IActionResult> Search(string q) => PartialView("_FieldRows", await ListAsync<Field>("/api/fields" + Q("q", q))); // AJAX live search
  public async Task<IActionResult> Report(int id) { var r = await Api.GetAsync<FieldReportRow>($"/api/fields/{id}/report"); return r.Ok ? Json(r.Data) : NotFound(); } // AJAX (stored procedure)
  async Task Fill() { ViewBag.Farms = new SelectList(await ListAsync<Farm>("/api/farms"), "Id", "Name"); ViewBag.Crops = await ListAsync<Crop>("/api/crops"); }
  public async Task<IActionResult> Create() { await Fill(); return View(new Field()); }
  [HttpPost] public async Task<IActionResult> Create(Field m, int[] cropIds) {
    if (ModelState.IsValid) {
      var r = await Api.PostAsync<object>("/api/fields", new { farmId = m.FarmId, name = m.Name, areaAcres = m.AreaAcres, soilType = m.SoilType, cropName = m.CropName, latitude = m.Latitude, longitude = m.Longitude, cropIds });
      if (r.Ok) { TempData["ok"] = "Field created."; return RedirectToAction(nameof(Index)); }
      AddApiErrors(r);
    }
    await Fill(); return View(m);
  }
  [HttpPost] public async Task<IActionResult> Delete(int id) { var r = await Api.DeleteAsync("/api/fields/" + id); TempData[r.Ok ? "ok" : "err"] = r.Ok ? "Field deleted." : r.Error; return RedirectToAction(nameof(Index)); }
}

public class CropsController : AppController {
  public CropsController(ApiClient api) : base(api) { }
  public async Task<IActionResult> Index() { var r = await Api.GetAsync<List<Crop>>("/api/crops"); ViewBag.Cache = r.Cache; return View(r.Data ?? new List<Crop>()); }
  [Authorize(Roles = "Admin,Agronomist")] public IActionResult Create() => View(new Crop());
  [HttpPost, Authorize(Roles = "Admin,Agronomist")] public async Task<IActionResult> Create(Crop m) {
    if (!ModelState.IsValid) return View(m);
    var r = await Api.PostAsync<object>("/api/crops", new { name = m.Name, category = m.Category, growingDays = m.GrowingDays, active = m.Active });
    if (!r.Ok) { AddApiErrors(r, "Name"); return View(m); }
    TempData["ok"] = "Crop added."; return RedirectToAction(nameof(Index));
  }
}

public class SoilTestsController : AppController {
  public SoilTestsController(ApiClient api) : base(api) { }
  public async Task<IActionResult> Index() => View(await ListAsync<SoilTest>("/api/soiltests"));
  async Task Fill() => ViewBag.Fields = new SelectList(await ListAsync<Field>("/api/fields"), "Id", "Name");
  public async Task<IActionResult> Create() { await Fill(); return View(new SoilTest()); }
  [HttpPost] public async Task<IActionResult> Create(SoilTest m) {
    if (ModelState.IsValid) {
      var r = await Api.PostAsync<SoilPostResp>("/api/soiltests", new { fieldId = m.FieldId, sampleDate = m.SampleDate, ph = m.PH, nitrogenKgHa = m.NitrogenKgHa, phosphorusKgHa = m.PhosphorusKgHa, potassiumKgHa = m.PotassiumKgHa, moisturePercent = m.MoisturePercent });
      if (r.Ok) { if (r.Data.EventPublished) TempData["ok"] = "Soil test saved. SoilTestAdded event published; the Advisory service is generating the advisory."; else TempData["err"] = r.Data.Warning ?? "Soil test saved, but the event could not be published."; return RedirectToAction(nameof(Index)); }
      AddApiErrors(r, "FieldId");
    }
    await Fill(); return View(m);
  }
}

public class WeatherController : AppController {
  public WeatherController(ApiClient api) : base(api) { }
  public async Task<IActionResult> Index(int? fieldId) {
    var list = await ListAsync<WeatherReading>("/api/weather" + (fieldId == null ? "" : "?fieldId=" + fieldId));
    var asc = list.OrderBy(w => w.RecordedAt).ToList();
    ViewBag.Labels = JsonSerializer.Serialize(asc.Select(w => w.RecordedAt.ToString("dd MMM HH:mm"))); ViewBag.Temps = JsonSerializer.Serialize(asc.Select(w => w.TemperatureC)); ViewBag.Rain = JsonSerializer.Serialize(asc.Select(w => w.RainfallMm));
    ViewBag.Fields = await ListAsync<Field>("/api/fields"); ViewBag.FieldId = fieldId; return View(list);
  }
  public IActionResult Import() => View(new ImportResultVm());
  public async Task<IActionResult> Template() { var (bytes, _) = await Api.GetBytesAsync("/api/weather/template"); return File(bytes, "text/csv", "weather_template.csv"); }
  [HttpPost] public async Task<IActionResult> Import(IFormFile file) {
    if (file == null || file.Length == 0) { ModelState.AddModelError("", "Choose a CSV file."); return View(new ImportResultVm()); }
    var r = await Api.PostFileAsync<ImportResultVm>("/api/weather/import", file);
    if (!r.Ok) { ModelState.AddModelError("", r.Error ?? "Import failed."); return View(new ImportResultVm()); }
    r.Data.Done = true; return View(r.Data);
  }
}

public class ActivitiesController : AppController {
  public static readonly string[] Types = { "Sowing", "Irrigation", "Fertilizer application", "Pesticide application", "Weeding", "Harvesting", "Other" };
  public ActivitiesController(ApiClient api) : base(api) { }
  public async Task<IActionResult> Index(string type) { ViewBag.Types = Types; ViewBag.Type = type; return View(await ListAsync<AgriActivity>("/api/activities" + Q("type", type))); }
  public async Task<IActionResult> Export(string type) { var (bytes, _) = await Api.GetBytesAsync("/api/activities/export" + Q("type", type)); return File(bytes, "text/csv", "activities.csv"); }
  async Task Fill() { ViewBag.Fields = new SelectList(await ListAsync<Field>("/api/fields"), "Id", "Name"); ViewBag.TypeList = new SelectList(Types); }
  public async Task<IActionResult> Create() { await Fill(); return View(new AgriActivity()); }
  [HttpPost] public async Task<IActionResult> Create(AgriActivity m) {
    if (ModelState.IsValid) {
      var r = await Api.PostAsync<object>("/api/activities", new { fieldId = m.FieldId, type = m.Type, date = m.Date, quantity = m.Quantity, unit = m.Unit, notes = m.Notes });
      if (r.Ok) { TempData["ok"] = "Activity recorded."; return RedirectToAction(nameof(Index)); }
      AddApiErrors(r);
    }
    await Fill(); return View(m);
  }
}

public class YieldController : AppController {
  public YieldController(ApiClient api) : base(api) { }
  public async Task<IActionResult> Index() {
    ViewBag.Report = await ListAsync<YieldRow>("/api/yield/report"); ViewBag.Fields = new SelectList(await ListAsync<Field>("/api/fields"), "Id", "Name");
    return View(await ListAsync<YieldRecord>("/api/yield"));
  }
  [HttpPost] public async Task<IActionResult> Create(YieldRecord m) {
    if (!ModelState.IsValid) { TempData["err"] = string.Join(" ", ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage)); return RedirectToAction(nameof(Index)); }
    var r = await Api.PostAsync<object>("/api/yield", new { fieldId = m.FieldId, harvestDate = m.HarvestDate, quantityKg = m.QuantityKg, notes = m.Notes });
    TempData[r.Ok ? "ok" : "err"] = r.Ok ? "Harvest recorded." : r.Error; return RedirectToAction(nameof(Index));
  }
}

public class AdvisoriesController : AppController {
  private readonly IConfiguration _cfg; public AdvisoriesController(ApiClient api, IConfiguration cfg) : base(api) { _cfg = cfg; }
  /// <summary>M3: language toggle (en / ta). Only active when Features:RegionalLanguageAdvisories is on; choice is remembered in a cookie.</summary>
  public async Task<IActionResult> Index(string status, string lang) {
    bool flag = _cfg.GetValue<bool>("Features:RegionalLanguageAdvisories");
    if (flag && (lang == "en" || lang == "ta")) Response.Cookies.Append("agri_lang", lang, new CookieOptions { Expires = DateTimeOffset.UtcNow.AddYears(1), HttpOnly = true, IsEssential = true, SameSite = SameSiteMode.Lax });
    var cur = !flag ? "en" : (lang == "en" || lang == "ta") ? lang : (Request.Cookies["agri_lang"] == "ta" ? "ta" : "en");
    ViewBag.Status = status; ViewBag.Lang = cur; ViewBag.LangFlag = flag;
    var qs = new List<string>(); if (!string.IsNullOrEmpty(status)) qs.Add("status=" + Uri.EscapeDataString(status)); if (cur == "ta") qs.Add("lang=ta");
    return View(await ListAsync<Advisory>("/api/advisories" + (qs.Count > 0 ? "?" + string.Join("&", qs) : "")));
  }
  [HttpPost, Authorize(Roles = "Agronomist,Admin")]
  public async Task<IActionResult> Review(int id, bool approve) { var r = await Api.PostAsync<object>($"/api/advisories/{id}/review", new { approve }); TempData[r.Ok ? "ok" : "err"] = r.Ok ? (approve ? "Advisory approved." : "Advisory rejected.") : r.Error; return RedirectToAction(nameof(Index)); }
}

/// <summary>M4: farm advisory agent. Calls POST /api/agent/recommend (RAG over crop guides) through the gateway with the user's JWT.</summary>
public class AgentController : AppController {
  public AgentController(ApiClient api) : base(api) { }
  public async Task<IActionResult> Index() { ViewBag.Fields = await ListAsync<Field>("/api/fields"); return View(); }
  [HttpPost]
  public async Task<IActionResult> Index(int fieldId, string question) {
    ViewBag.Fields = await ListAsync<Field>("/api/fields"); ViewBag.FieldId = fieldId; ViewBag.Question = question;
    var r = await Api.PostAsync<AgentResult>("/api/agent/recommend", new { fieldId, question });
    if (r.Ok) ViewBag.Result = r.Data; else ViewBag.Error = r.Error ?? "The agent could not answer.";
    return View();
  }
}

[Authorize(Roles = "Admin")]
public class AdminController : AppController {
  public AdminController(ApiClient api) : base(api) { }
  public async Task<IActionResult> Users() { ViewBag.Imports = await ListAsync<ImportBatch>("/api/weather/imports"); return View(await ListAsync<UserRow>("/api/auth/users")); }
}
