using System.ComponentModel.DataAnnotations;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
namespace AgriSense.Shared;

public static class Roles { public const string Farmer = "Farmer", Agronomist = "Agronomist", Admin = "Admin", Staff = "Agronomist,Admin"; }

/// <summary>Business event published by the Field service, consumed by the Advisory service.</summary>
public record SoilTestAdded(int SoilTestId, int FieldId, string FieldName, string CropName, string OwnerId, DateTime SampleDate, double PH,
  double? NitrogenKgHa, double? PhosphorusKgHa, double? PotassiumKgHa, double? MoisturePercent);

public interface IEventPublisher { Task PublishAsync<T>(string queue, T evt, CancellationToken ct = default); }

/// <summary>Real Azure Service Bus queue publisher (used when ServiceBus:ConnectionString is set).</summary>
public class ServiceBusPublisher : IEventPublisher, IAsyncDisposable {
  private readonly ServiceBusClient _c; public ServiceBusPublisher(string cs) { _c = new ServiceBusClient(cs); }
  public async Task PublishAsync<T>(string queue, T evt, CancellationToken ct = default) {
    await using var s = _c.CreateSender(queue);
    await s.SendMessageAsync(new ServiceBusMessage(JsonSerializer.Serialize(evt)) { ContentType = "application/json", Subject = typeof(T).Name }, ct);
  }
  public ValueTask DisposeAsync() => _c.DisposeAsync();
}
/// <summary>LOCAL DEV FALLBACK (no Azure): posts the event straight to the consumer's internal endpoint. Not a message broker.</summary>
public class HttpFallbackPublisher : IEventPublisher {
  private readonly IHttpClientFactory _f; private readonly IConfiguration _c;
  public HttpFallbackPublisher(IHttpClientFactory f, IConfiguration c) { _f = f; _c = c; }
  public async Task PublishAsync<T>(string queue, T evt, CancellationToken ct = default) {
    var url = _c["Events:LocalHandlerUrl"]; if (string.IsNullOrEmpty(url)) throw new InvalidOperationException("Events:LocalHandlerUrl not configured");
    var req = new HttpRequestMessage(HttpMethod.Post, $"{url.TrimEnd('/')}/internal/events/{queue}") { Content = JsonContent.Create(evt) };
    req.Headers.Add("X-Api-Key", _c["Internal:ApiKey"]);
    (await _f.CreateClient().SendAsync(req, ct)).EnsureSuccessStatusCode();
  }
}

public class ValidationFilter<T> : IEndpointFilter where T : class {
  public async ValueTask<object> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next) {
    var m = ctx.Arguments.OfType<T>().FirstOrDefault(); if (m == null) return Results.BadRequest(new { title = "Request body required." });
    var res = new List<ValidationResult>();
    if (!Validator.TryValidateObject(m, new ValidationContext(m), res, true))
      return Results.ValidationProblem(res.GroupBy(r => r.MemberNames.FirstOrDefault() ?? "").ToDictionary(g => g.Key, g => g.Select(r => r.ErrorMessage).ToArray()));
    return await next(ctx);
  }
}
/// <summary>Service-to-service protection (X-Api-Key header, constant-time compare).</summary>
public class ApiKeyFilter : IEndpointFilter {
  public async ValueTask<object> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next) {
    var http = ctx.HttpContext; var exp = http.RequestServices.GetRequiredService<IConfiguration>()["Internal:ApiKey"];
    if (string.IsNullOrEmpty(exp) || !http.Request.Headers.TryGetValue("X-Api-Key", out var got) ||
        !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(got.ToString()), Encoding.UTF8.GetBytes(exp))) return Results.Unauthorized();
    return await next(ctx);
  }
}

public static class AgriExtensions {
  /// <summary>M3 feature flag: Tamil (regional-language) advisories. Config key Features:RegionalLanguageAdvisories (env Features__RegionalLanguageAdvisories).</summary>
  public static bool RegionalAdvisories(IConfiguration c) => c.GetValue<bool>("Features:RegionalLanguageAdvisories");

  /// <summary>M3: when KeyVault:Uri is set, secrets are read from Azure Key Vault (managed identity in Azure, `az login` locally) and override appsettings/env.
  /// Secret names use "--" for ":" (Jwt--Key, Internal--ApiKey, ServiceBus--ConnectionString, ConnectionStrings--Default). Without KeyVault:Uri nothing changes (local dev).</summary>
  public static WebApplicationBuilder AddAgriKeyVault(this WebApplicationBuilder b) {
    var uri = b.Configuration["KeyVault:Uri"];
    if (!string.IsNullOrWhiteSpace(uri)) b.Configuration.AddAzureKeyVault(new Uri(uri), new DefaultAzureCredential());
    return b;
  }

  public static string Uid(this ClaimsPrincipal u) => u.FindFirstValue(ClaimTypes.NameIdentifier);
  public static bool IsStaff(this ClaimsPrincipal u) => u.IsInRole(Roles.Agronomist) || u.IsInRole(Roles.Admin);
  public static RouteHandlerBuilder Validate<T>(this RouteHandlerBuilder b) where T : class => b.AddEndpointFilter<ValidationFilter<T>>();
  public static RouteHandlerBuilder RequireInternalKey(this RouteHandlerBuilder b) => b.AddEndpointFilter<ApiKeyFilter>();

  public static SymmetricSecurityKey JwtKey(IConfiguration c) {
    var k = c["Jwt:Key"]; if (string.IsNullOrWhiteSpace(k) || k.Length < 32) throw new InvalidOperationException("Jwt:Key must be set (32+ chars).");
    return new SymmetricSecurityKey(Encoding.UTF8.GetBytes(k));
  }
  public static string CreateJwt(IConfiguration c, string id, string email, string role) =>
    new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor {
      Subject = new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, id), new Claim(ClaimTypes.Name, email), new Claim(ClaimTypes.Role, role) }),
      Expires = DateTime.UtcNow.AddHours(2), Issuer = c["Jwt:Issuer"], Audience = c["Jwt:Audience"],
      SigningCredentials = new SigningCredentials(JwtKey(c), SecurityAlgorithms.HmacSha256) });
  public static IServiceCollection AddAgriJwt(this IServiceCollection s, IConfiguration c) {
    s.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o => o.TokenValidationParameters = new TokenValidationParameters {
      ValidateIssuer = true, ValidIssuer = c["Jwt:Issuer"], ValidateAudience = true, ValidAudience = c["Jwt:Audience"], IssuerSigningKey = JwtKey(c),
      RoleClaimType = ClaimTypes.Role, NameClaimType = ClaimTypes.Name, ClockSkew = TimeSpan.FromMinutes(1) });
    s.AddAuthorization(); return s;
  }
  public static IServiceCollection AddServiceDb<T>(this IServiceCollection s, IConfiguration c, string dbName) where T : DbContext {
    var sqlite = string.Equals(c["Database:Provider"], "Sqlite", StringComparison.OrdinalIgnoreCase);
    return s.AddDbContext<T>(o => { if (sqlite) o.UseSqlite($"Data Source={dbName}.db"); else o.UseSqlServer(c.GetConnectionString("Default")); });
  }
  /// <summary>Uses EF migrations when the service has any (dotnet ef migrations add InitialCreate), otherwise creates the schema directly.</summary>
  public static void InitDb(this DbContext db) { if (db.Database.GetMigrations().Any()) db.Database.Migrate(); else db.Database.EnsureCreated(); }
  public static string CacheKind(IConfiguration c) => string.IsNullOrWhiteSpace(c["Redis:Connection"]) ? "memory-fallback" : "redis";
  public static IServiceCollection AddAgriCache(this IServiceCollection s, IConfiguration c) {
    var r = c["Redis:Connection"];
    if (!string.IsNullOrWhiteSpace(r)) s.AddStackExchangeRedisCache(o => { o.Configuration = r; o.InstanceName = "agrisense:"; }); else s.AddDistributedMemoryCache();
    return s;
  }
  public static IServiceCollection AddEventPublisher(this IServiceCollection s, IConfiguration c) {
    s.AddHttpClient(); var cs = c["ServiceBus:ConnectionString"];
    if (!string.IsNullOrWhiteSpace(cs)) s.AddSingleton<IEventPublisher>(new ServiceBusPublisher(cs)); else s.AddSingleton<IEventPublisher, HttpFallbackPublisher>();
    return s;
  }
  public static IApplicationBuilder UseAgriSecureHeaders(this IApplicationBuilder app, string csp = "default-src 'none'; frame-ancestors 'none'") =>
    app.Use(async (ctx, next) => {
      var h = ctx.Response.Headers; h["X-Content-Type-Options"] = "nosniff"; h["X-Frame-Options"] = "DENY"; h["Referrer-Policy"] = "no-referrer";
      h["Permissions-Policy"] = "geolocation=(), camera=(), microphone=()"; h["Content-Security-Policy"] = csp; await next();
    });
}
