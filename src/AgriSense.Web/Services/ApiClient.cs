// Put in src/AgriSense.Web/Services/ApiClient.cs  (namespace AgriSense.Web.Services)
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
namespace AgriSense.Web.Services;

public class ApiUnauthorizedException : Exception { }
public class ApiResult<T> { public bool Ok { get; set; } public int Status { get; set; } public T Data { get; set; } public string Error { get; set; } public Dictionary<string, string[]> Errors { get; set; } public string Cache { get; set; } }

/// <summary>Calls the Ocelot gateway and forwards the user's JWT (stored in the MVC auth cookie as "access_token").</summary>
public class ApiClient {
  private static readonly JsonSerializerOptions J = new(JsonSerializerDefaults.Web);
  private readonly HttpClient _h; private readonly IHttpContextAccessor _ctx;
  public ApiClient(HttpClient h, IHttpContextAccessor ctx) { _h = h; _ctx = ctx; }
  async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req) {
    var tok = await _ctx.HttpContext.GetTokenAsync("access_token");
    if (!string.IsNullOrEmpty(tok)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tok);
    var r = await _h.SendAsync(req);
    if (r.StatusCode == HttpStatusCode.Unauthorized && !string.IsNullOrEmpty(tok)) throw new ApiUnauthorizedException(); // token expired: filter signs the user out
    return r;
  }
  static async Task<ApiResult<T>> Wrap<T>(HttpResponseMessage r) {
    var res = new ApiResult<T> { Ok = r.IsSuccessStatusCode, Status = (int)r.StatusCode, Cache = r.Headers.TryGetValues("X-Cache", out var v) ? v.FirstOrDefault() : null };
    var text = await r.Content.ReadAsStringAsync();
    if (res.Ok) { if (!string.IsNullOrWhiteSpace(text) && typeof(T) != typeof(object)) res.Data = JsonSerializer.Deserialize<T>(text, J); return res; }
    try { using var d = JsonDocument.Parse(text); var root = d.RootElement;
      if (root.TryGetProperty("errors", out var e)) res.Errors = JsonSerializer.Deserialize<Dictionary<string, string[]>>(e.GetRawText(), J);
      if (root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String) res.Error = t.GetString();
      if (root.TryGetProperty("detail", out var dt) && dt.ValueKind == JsonValueKind.String) res.Error = dt.GetString(); }
    catch { res.Error = "Request failed (" + res.Status + ")"; }
    if (res.Errors != null) res.Error = string.Join(" ", res.Errors.Values.SelectMany(x => x));
    return res;
  }
  public async Task<ApiResult<T>> GetAsync<T>(string path) => await Wrap<T>(await SendAsync(new HttpRequestMessage(HttpMethod.Get, path)));
  public async Task<ApiResult<T>> PostAsync<T>(string path, object body) => await Wrap<T>(await SendAsync(new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(JsonSerializer.Serialize(body, J), Encoding.UTF8, "application/json") }));
  public async Task<ApiResult<object>> DeleteAsync(string path) => await Wrap<object>(await SendAsync(new HttpRequestMessage(HttpMethod.Delete, path)));
  public async Task<ApiResult<T>> PostFileAsync<T>(string path, IFormFile file) {
    var form = new MultipartFormDataContent(); var sc = new StreamContent(file.OpenReadStream()); sc.Headers.ContentType = new MediaTypeHeaderValue(file.ContentType ?? "text/csv"); form.Add(sc, "file", file.FileName);
    return await Wrap<T>(await SendAsync(new HttpRequestMessage(HttpMethod.Post, path) { Content = form }));
  }
  public async Task<(byte[] bytes, string type)> GetBytesAsync(string path) { var r = await SendAsync(new HttpRequestMessage(HttpMethod.Get, path)); return (await r.Content.ReadAsByteArrayAsync(), r.Content.Headers.ContentType?.ToString() ?? "text/csv"); }
}
