using AgriSense.Web.Controllers;
using AgriSense.Web.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

var b = WebApplication.CreateBuilder(args);
b.Services.AddHttpContextAccessor();
b.Services.AddHttpClient<ApiClient>(c => c.BaseAddress = new Uri(b.Configuration["Api:BaseUrl"] ?? "http://localhost:5100")); // Ocelot gateway
b.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o => {
  o.LoginPath = "/Account/Login"; o.AccessDeniedPath = "/Account/Denied"; o.Cookie.HttpOnly = true; o.Cookie.SameSite = SameSiteMode.Lax; o.ExpireTimeSpan = TimeSpan.FromHours(2); });
b.Services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
b.Services.AddDistributedMemoryCache(); b.Services.AddSession(o => { o.Cookie.HttpOnly = true; o.Cookie.IsEssential = true; o.IdleTimeout = TimeSpan.FromMinutes(30); });
b.Services.AddControllersWithViews(o => { o.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()); o.Filters.Add<LogActionFilter>(); o.Filters.Add<GlobalExceptionFilter>(); });
var app = b.Build();
if (app.Environment.IsDevelopment()) app.UseDeveloperExceptionPage(); else app.UseExceptionHandler("/Home/Error");
app.UseStatusCodePagesWithReExecute("/Home/Status", "?code={0}");
app.Use(async (c, next) => { c.Response.Headers["X-Content-Type-Options"] = "nosniff"; c.Response.Headers["X-Frame-Options"] = "DENY"; c.Response.Headers["Referrer-Policy"] = "no-referrer"; await next(); });
app.UseStaticFiles(); app.UseRouting(); app.UseSession(); app.UseAuthentication(); app.UseAuthorization();
app.MapGet("/health", [AllowAnonymous] () => Results.Ok(new { status = "healthy" }));
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
app.Run();
