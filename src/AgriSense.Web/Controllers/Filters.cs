using System.Diagnostics;
using AgriSense.Web.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
namespace AgriSense.Web.Controllers;

/// <summary>Custom action filter: logs every action with duration and remembers the previous page in Session.</summary>
public class LogActionFilter : IActionFilter {
  private readonly ILogger<LogActionFilter> _log; public LogActionFilter(ILogger<LogActionFilter> log) { _log = log; }
  public void OnActionExecuting(ActionExecutingContext ctx) {
    ctx.HttpContext.Items["sw"] = Stopwatch.StartNew();
    var r = ctx.HttpContext.Request;
    if (r.Method == "GET" && !r.Path.StartsWithSegments("/api")) {
      var s = ctx.HttpContext.Session; var cur = $"{ctx.RouteData.Values["controller"]}/{ctx.RouteData.Values["action"]}";
      var last = s.GetString("LastPage"); if (last != null && last != cur) s.SetString("PrevPage", last); s.SetString("LastPage", cur);
    }
  }
  public void OnActionExecuted(ActionExecutedContext ctx) {
    var ms = (ctx.HttpContext.Items["sw"] as Stopwatch)?.ElapsedMilliseconds;
    _log.LogInformation("{User} {Controller}.{Action} took {Ms} ms", ctx.HttpContext.User.Identity?.Name ?? "anonymous", ctx.RouteData.Values["controller"], ctx.RouteData.Values["action"], ms);
  }
}
/// <summary>Custom exception filter for MVC pages (API uses ProblemDetails). Disabled in Development so you see details.</summary>
public class GlobalExceptionFilter : IExceptionFilter {
  private readonly ILogger<GlobalExceptionFilter> _log; private readonly IWebHostEnvironment _env;
  public GlobalExceptionFilter(ILogger<GlobalExceptionFilter> log, IWebHostEnvironment env) { _log = log; _env = env; }
  public void OnException(ExceptionContext ctx) {
    if (ctx.Exception is ApiUnauthorizedException) { ctx.Result = new SignOutResult(CookieAuthenticationDefaults.AuthenticationScheme, new AuthenticationProperties { RedirectUri = "/Account/Login" }); ctx.ExceptionHandled = true; return; }
    if (_env.IsDevelopment() || ctx.HttpContext.Request.Path.StartsWithSegments("/api")) return;
    _log.LogError(ctx.Exception, "Unhandled exception"); ctx.Result = new RedirectToActionResult("Error", "Home", null); ctx.ExceptionHandled = true;
  }
}
