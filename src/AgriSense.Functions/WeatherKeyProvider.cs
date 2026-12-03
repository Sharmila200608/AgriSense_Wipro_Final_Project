using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.Logging;
namespace AgriSense.Functions;

/// <summary>
/// M3: the weather API key is NEVER in code or in appsettings.
/// Azure: KEYVAULT_URI points to the vault; the Function App's managed identity (role "Key Vault Secrets User") reads secret WEATHER_SECRET_NAME (default "WeatherApiKey").
/// Local dev only: set KEYVAULT_URI empty and put a throw-away key in WEATHER_API_KEY (local.settings.json is git-ignored).
/// The key is cached in memory after the first successful read and is never logged.
/// </summary>
public class WeatherKeyProvider {
  private readonly ILogger<WeatherKeyProvider> _log; private string _key; private readonly SemaphoreSlim _gate = new(1, 1);
  public WeatherKeyProvider(ILogger<WeatherKeyProvider> log) { _log = log; }
  static string Env(string k) => Environment.GetEnvironmentVariable(k);
  public string Source => string.IsNullOrWhiteSpace(Env("KEYVAULT_URI")) ? "environment (local dev)" : "Azure Key Vault";

  public async Task<string> GetAsync(CancellationToken ct = default) {
    if (_key != null) return _key;
    await _gate.WaitAsync(ct);
    try {
      if (_key != null) return _key;
      var vault = Env("KEYVAULT_URI");
      if (string.IsNullOrWhiteSpace(vault)) { _key = Env("WEATHER_API_KEY"); }
      else {
        var name = Env("WEATHER_SECRET_NAME") ?? "WeatherApiKey";
        var client = new SecretClient(new Uri(vault), new DefaultAzureCredential());
        _key = (await client.GetSecretAsync(name, cancellationToken: ct)).Value.Value;
        _log.LogInformation("Weather API key loaded from Key Vault secret '{Name}'", name); // name only, never the value
      }
      return string.IsNullOrWhiteSpace(_key) ? null : _key;
    } catch (Exception ex) { _log.LogError("Could not read the weather API key from {Source}: {Type}", Source, ex.GetType().Name); _key = null; return null; }
    finally { _gate.Release(); }
  }
}
