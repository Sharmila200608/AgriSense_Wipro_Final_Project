using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding.Validation;
namespace AgriSense.Web.Data;

// View models only (no EF). Data now lives in the Field, Sensor, Advisory and Auth services behind the gateway.
public class Farm { public int Id { get; set; } [Required, StringLength(100), Remote("CheckName", "Farms", ErrorMessage = "You already have a farm with this name.")] public string Name { get; set; } [Required, StringLength(200)] public string Location { get; set; } [Range(0.01, 100000)] public double TotalAreaAcres { get; set; } }
public class Crop { public int Id { get; set; } [Required, StringLength(100)] public string Name { get; set; } [StringLength(50)] public string Category { get; set; } [Range(1, 1000)] public int GrowingDays { get; set; } = 120; public bool Active { get; set; } = true; public int FieldCount { get; set; } }
public class Field { public int Id { get; set; } public int FarmId { get; set; } public string FarmName { get; set; } [Required, StringLength(100)] public string Name { get; set; } [Range(0.01, 100000)] public double AreaAcres { get; set; }
  public string SoilType { get; set; } public string CropName { get; set; } [Range(-90, 90)] public double? Latitude { get; set; } [Range(-180, 180)] public double? Longitude { get; set; } public DateTime? LastSoilTestAt { get; set; } public List<Crop> Crops { get; set; } = new(); }
public class SoilTest { public int Id { get; set; } public int FieldId { get; set; } public string FieldName { get; set; } [DataType(DataType.Date), NotFutureDate] public DateTime SampleDate { get; set; } = DateTime.Today; [Range(0, 14)] public double PH { get; set; }
  [Range(0, 5000)] public double? NitrogenKgHa { get; set; } [Range(0, 5000)] public double? PhosphorusKgHa { get; set; } [Range(0, 5000)] public double? PotassiumKgHa { get; set; } [Range(0, 100)] public double? MoisturePercent { get; set; } }
public class WeatherReading { public int Id { get; set; } public int FieldId { get; set; } public string FieldName { get; set; } public DateTime RecordedAt { get; set; } public double TemperatureC { get; set; } public double HumidityPct { get; set; } public double RainfallMm { get; set; } public string Source { get; set; } }
public class AgriActivity : IValidatableObject { public int Id { get; set; } public int FieldId { get; set; } public string FieldName { get; set; } [Required] public string Type { get; set; } [DataType(DataType.Date), NotFutureDate] public DateTime Date { get; set; } = DateTime.Today;
  [Range(0, 1000000)] public double? Quantity { get; set; } [StringLength(20)] public string Unit { get; set; } [StringLength(500)] public string Notes { get; set; }
  public IEnumerable<ValidationResult> Validate(ValidationContext c) {
    if (Quantity != null && string.IsNullOrWhiteSpace(Unit)) yield return new ValidationResult("Unit is required when a quantity is entered.", new[] { nameof(Unit) });
    if (Type == "Irrigation" && Quantity == null) yield return new ValidationResult("Irrigation needs a quantity (for example mm).", new[] { nameof(Quantity) }); } }
public class YieldRecord { public int Id { get; set; } public int FieldId { get; set; } public string FieldName { get; set; } [DataType(DataType.Date), NotFutureDate] public DateTime HarvestDate { get; set; } = DateTime.Today; [Range(0.1, 10000000)] public double QuantityKg { get; set; } [StringLength(300)] public string Notes { get; set; } }
public class YieldRow { public string FieldName { get; set; } public string CropName { get; set; } public int Records { get; set; } public double TotalKg { get; set; } public double KgPerAcre { get; set; } }
public class Advisory { public int Id { get; set; } public int FieldId { get; set; } public string FieldName { get; set; } public string Title { get; set; } public string Recommendation { get; set; } public string Reasoning { get; set; } public string Engine { get; set; } public string Status { get; set; } public string ReviewedBy { get; set; } public DateTime CreatedAt { get; set; } public string Language { get; set; } }
public class FieldSummary { public int FieldId { get; set; } public string FieldName { get; set; } public int FarmId { get; set; } public string FarmName { get; set; } public double AreaAcres { get; set; } public DateTime? LastSoilTestAt { get; set; } public int SoilTestCount { get; set; } public int ActivityCount { get; set; } }
public class FieldReportRow { public int FieldId { get; set; } public double? AvgPH { get; set; } public int SoilTestCount { get; set; } public int ActivityCount { get; set; } public double TotalYieldKg { get; set; } }
public class ImportBatch { public int Id { get; set; } public string FileName { get; set; } public int TotalRows { get; set; } public int Imported { get; set; } public int Duplicates { get; set; } public int Errors { get; set; } public DateTime At { get; set; } }
public class UserRow { public string Id { get; set; } public string Email { get; set; } [JsonPropertyName("fullName")] public string Name { get; set; } [JsonPropertyName("role")] public string Roles { get; set; } }
public class ImportResultVm { public bool Done { get; set; } public int Total { get; set; } public int Imported { get; set; } public int Duplicates { get; set; } public List<string> Errors { get; set; } = new(); }
public class LoginVm { [Required, EmailAddress] public string Email { get; set; } [Required, DataType(DataType.Password)] public string Password { get; set; } }
public class RegisterVm { [Required, StringLength(80)] public string FullName { get; set; } [Required, EmailAddress] public string Email { get; set; } [Required, DataType(DataType.Password)] public string Password { get; set; } }
public class LoginResp { public string Id { get; set; } public string Token { get; set; } public string Role { get; set; } public string Email { get; set; } public string Name { get; set; } }
public class StatsDto { public int Farms { get; set; } public int Fields { get; set; } public int SoilTests { get; set; } public List<Crop> Crops { get; set; } = new(); }
public class SoilPostResp { public int Id { get; set; } public bool EventPublished { get; set; } public string Warning { get; set; } }
public class HomeVm { public int Farms, Fields, SoilTests; public List<Crop> Crops = new(); }
public class DashboardVm { public int Farms, Fields, SoilTests, Readings, Activities, Pending, TotalAdvisories, Users, ImportsOk, ImportsFail; public List<Advisory> Recent = new(), PendingList = new(); public List<Field> Stale = new(); public List<ImportBatch> Imports = new(); public string PhJson, StatusJson, ActJson, WxJson, RolesJson, PrevPage; }

/// <summary>Custom validation attribute (server + client via unobtrusive adapter "notfuture").</summary>
[AttributeUsage(AttributeTargets.Property)]
public class NotFutureDateAttribute : ValidationAttribute, IClientModelValidator {
  protected override ValidationResult IsValid(object value, ValidationContext ctx) => value is DateTime d && d.Date > DateTime.Today ? new ValidationResult(ErrorMessage ?? "Date cannot be in the future.") : ValidationResult.Success;
  public void AddValidation(ClientModelValidationContext ctx) { ctx.Attributes["data-val"] = "true"; ctx.Attributes["data-val-notfuture"] = ErrorMessage ?? "Date cannot be in the future."; }
}

public class AgentCitation { public string Source { get; set; } public string Heading { get; set; } public string Excerpt { get; set; } }
public class AgentResult { public string FieldName { get; set; } public string Crop { get; set; } public List<string> Facts { get; set; } = new(); public List<string> Irrigation { get; set; } = new(); public List<string> Fertiliser { get; set; } = new();
  public string Narrative { get; set; } public string Engine { get; set; } public string Disclaimer { get; set; } public List<AgentCitation> Citations { get; set; } = new(); }
