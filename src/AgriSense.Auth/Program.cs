using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using AgriSense.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var b = WebApplication.CreateBuilder(args); b.AddAgriKeyVault();
b.Services.AddServiceDb<AuthDb>(b.Configuration, "AgriSenseAuthDb");
b.Services.AddAgriJwt(b.Configuration);
var app = b.Build();
app.UseAgriSecureHeaders(); app.UseAuthentication(); app.UseAuthorization();
var hasher = new PasswordHasher<User>();
using (var s = app.Services.CreateScope()) {
  var db = s.ServiceProvider.GetRequiredService<AuthDb>(); db.InitDb();
  string ap = app.Configuration["Seed:AdminPassword"], dp = app.Configuration["Seed:DemoPassword"];
  if (!db.Users.Any() && !string.IsNullOrEmpty(ap) && !string.IsNullOrEmpty(dp)) {
    User U(string id, string email, string name, string role, string pw) { var u = new User { Id = id, Email = email, FullName = name, Role = role }; u.PasswordHash = hasher.HashPassword(u, pw); return u; }
    db.Users.AddRange(U("u-admin", "admin@agrisense.local", "Demo Admin", Roles.Admin, ap), U("u-agro", "agronomist@agrisense.local", "Demo Agronomist", Roles.Agronomist, dp),
      U("u-farmer1", "farmer@agrisense.local", "Demo Farmer", Roles.Farmer, dp), U("u-farmer2", "farmer2@agrisense.local", "Second Farmer", Roles.Farmer, dp));
    db.SaveChanges();
  }
}
app.MapGet("/health", () => Results.Ok(new { service = "auth", status = "healthy" }));
app.MapPost("/api/auth/login", async (LoginDto d, AuthDb db, IConfiguration c) => {
  var u = await db.Users.FirstOrDefaultAsync(x => x.Email == d.Email.ToLower());
  if (u == null) return Results.Problem("Invalid email or password.", statusCode: 401);
  if (u.LockedUntil > DateTime.UtcNow) return Results.Problem("Account locked. Try again in a few minutes.", statusCode: 423);
  if (hasher.VerifyHashedPassword(u, u.PasswordHash, d.Password) == PasswordVerificationResult.Failed) {
    u.FailedLogins++; if (u.FailedLogins >= 5) { u.LockedUntil = DateTime.UtcNow.AddMinutes(5); u.FailedLogins = 0; }
    await db.SaveChangesAsync(); return Results.Problem("Invalid email or password.", statusCode: 401);
  }
  u.FailedLogins = 0; await db.SaveChangesAsync();
  return Results.Ok(new { id = u.Id, token = AgriExtensions.CreateJwt(c, u.Id, u.Email, u.Role), role = u.Role, email = u.Email, name = u.FullName });
}).AllowAnonymous().Validate<LoginDto>();
app.MapPost("/api/auth/register", async (RegisterDto d, AuthDb db, IConfiguration c) => {
  var email = d.Email.ToLower(); if (await db.Users.AnyAsync(x => x.Email == email)) return Results.Conflict(new { title = "Email already registered." });
  var u = new User { Id = Guid.NewGuid().ToString(), Email = email, FullName = d.FullName, Role = Roles.Farmer }; // public registration is always Farmer
  u.PasswordHash = hasher.HashPassword(u, d.Password); db.Users.Add(u); await db.SaveChangesAsync();
  return Results.Created("/api/auth/me", new { id = u.Id, token = AgriExtensions.CreateJwt(c, u.Id, u.Email, u.Role), role = u.Role, email = u.Email, name = u.FullName });
}).AllowAnonymous().Validate<RegisterDto>();
app.MapGet("/api/auth/me", (ClaimsPrincipal u) => Results.Ok(new { id = u.Uid(), email = u.Identity.Name, role = u.FindFirstValue(ClaimTypes.Role) })).RequireAuthorization();
app.MapGet("/api/auth/users", async (AuthDb db) => Results.Ok(await db.Users.OrderBy(x => x.Email).Select(x => new { x.Id, x.Email, x.FullName, x.Role }).ToListAsync()))
  .RequireAuthorization(new AuthorizeAttribute { Roles = Roles.Admin });
app.Run();

public class LoginDto { [Required, EmailAddress, StringLength(200)] public string Email { get; set; } [Required, StringLength(100)] public string Password { get; set; } }
public class RegisterDto {
  [Required, StringLength(80)] public string FullName { get; set; } [Required, EmailAddress, StringLength(200)] public string Email { get; set; }
  [Required, RegularExpression(@"^(?=.*[a-z])(?=.*[A-Z])(?=.*\d).{8,100}$", ErrorMessage = "Password needs 8+ chars with upper, lower and a digit.")] public string Password { get; set; } }
public class User { public string Id { get; set; } [MaxLength(200)] public string Email { get; set; } public string FullName { get; set; } public string PasswordHash { get; set; } public string Role { get; set; } public int FailedLogins { get; set; } public DateTime? LockedUntil { get; set; } }
public class AuthDb : DbContext { public AuthDb(DbContextOptions<AuthDb> o) : base(o) { } public DbSet<User> Users { get; set; }
  protected override void OnModelCreating(ModelBuilder mb) { mb.Entity<User>().HasKey(u => u.Id); mb.Entity<User>().HasIndex(u => u.Email).IsUnique(); } }
