using AgriSense.Shared;
using Ocelot.DependencyInjection;
using Ocelot.Middleware;

var b = WebApplication.CreateBuilder(args);
b.Configuration.AddJsonFile(b.Configuration["Ocelot:File"] ?? "ocelot.json", optional: false, reloadOnChange: true);
b.Services.AddOcelot(b.Configuration);
var app = b.Build();
app.UseAgriSecureHeaders();
app.MapWhen(c => c.Request.Path == "/health", a => a.Run(c => c.Response.WriteAsJsonAsync(new { service = "gateway", status = "healthy" })));
await app.UseOcelot();
app.Run();
