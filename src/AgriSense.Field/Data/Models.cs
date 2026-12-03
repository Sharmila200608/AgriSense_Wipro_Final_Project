using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
namespace AgriSense.FieldApi.Data;

public class Farm { public int Id { get; set; } [MaxLength(64)] public string FarmerId { get; set; } [Required, StringLength(100)] public string Name { get; set; } [Required, StringLength(200)] public string Location { get; set; } [Range(0.01, 100000)] public double TotalAreaAcres { get; set; } }
public class Crop { public int Id { get; set; } [Required, StringLength(100)] public string Name { get; set; } [StringLength(50)] public string Category { get; set; } [Range(1, 1000)] public int GrowingDays { get; set; } = 120; public bool Active { get; set; } = true; public ICollection<Field> Fields { get; set; } = new List<Field>(); }
public class Field { public int Id { get; set; } public int FarmId { get; set; } public Farm Farm { get; set; } [Required, StringLength(100)] public string Name { get; set; } [Range(0.01, 100000)] public double AreaAcres { get; set; }
  [StringLength(50)] public string SoilType { get; set; } [StringLength(100)] public string CropName { get; set; } public double? Latitude { get; set; } public double? Longitude { get; set; } public DateTime? LastSoilTestAt { get; set; }
  public ICollection<Crop> Crops { get; set; } = new List<Crop>(); }
public class SoilTest { public int Id { get; set; } public int FieldId { get; set; } public Field Field { get; set; } [NotFutureDate] public DateTime SampleDate { get; set; } [Range(0, 14)] public double PH { get; set; }
  [Range(0, 5000)] public double? NitrogenKgHa { get; set; } [Range(0, 5000)] public double? PhosphorusKgHa { get; set; } [Range(0, 5000)] public double? PotassiumKgHa { get; set; } [Range(0, 100)] public double? MoisturePercent { get; set; } public string CreatedByUserId { get; set; } }
public class AgriActivity : IValidatableObject { public int Id { get; set; } public int FieldId { get; set; } public Field Field { get; set; } [Required] public string Type { get; set; } [NotFutureDate] public DateTime Date { get; set; } = DateTime.Today;
  [Range(0, 1000000)] public double? Quantity { get; set; } [StringLength(20)] public string Unit { get; set; } [StringLength(500)] public string Notes { get; set; } public string CreatedByUserId { get; set; }
  public IEnumerable<ValidationResult> Validate(ValidationContext c) {
    if (Quantity != null && string.IsNullOrWhiteSpace(Unit)) yield return new ValidationResult("Unit is required when a quantity is entered.", new[] { nameof(Unit) });
    if (Type == "Irrigation" && Quantity == null) yield return new ValidationResult("Irrigation needs a quantity (for example mm).", new[] { nameof(Quantity) }); } }
public class YieldRecord { public int Id { get; set; } public int FieldId { get; set; } public Field Field { get; set; } [NotFutureDate] public DateTime HarvestDate { get; set; } [Range(0.1, 10000000)] public double QuantityKg { get; set; } [StringLength(300)] public string Notes { get; set; } public string CreatedByUserId { get; set; } }
public class FieldCreateDto { [Range(1, int.MaxValue)] public int FarmId { get; set; } [Required, StringLength(100)] public string Name { get; set; } [Range(0.01, 100000)] public double AreaAcres { get; set; } [StringLength(50)] public string SoilType { get; set; }
  [StringLength(100)] public string CropName { get; set; } [Range(-90, 90)] public double? Latitude { get; set; } [Range(-180, 180)] public double? Longitude { get; set; } public int[] CropIds { get; set; } }
public class FieldSummary { public int FieldId { get; set; } public string FieldName { get; set; } public int FarmId { get; set; } public string FarmName { get; set; } public double AreaAcres { get; set; } public DateTime? LastSoilTestAt { get; set; } public int SoilTestCount { get; set; } public int ActivityCount { get; set; } }
public class FieldReportRow { public int FieldId { get; set; } public double? AvgPH { get; set; } public int SoilTestCount { get; set; } public int ActivityCount { get; set; } public double TotalYieldKg { get; set; } }

[AttributeUsage(AttributeTargets.Property)]
public class NotFutureDateAttribute : ValidationAttribute {
  protected override ValidationResult IsValid(object value, ValidationContext ctx) => value is DateTime d && d.Date > DateTime.Today ? new ValidationResult(ErrorMessage ?? "Date cannot be in the future.") : ValidationResult.Success;
}
public class AppDb : DbContext {
  public AppDb(DbContextOptions<AppDb> o) : base(o) { }
  public DbSet<Farm> Farms { get; set; } public DbSet<Field> Fields { get; set; } public DbSet<Crop> Crops { get; set; } public DbSet<SoilTest> SoilTests { get; set; }
  public DbSet<AgriActivity> Activities { get; set; } public DbSet<YieldRecord> YieldRecords { get; set; }
  protected override void OnModelCreating(ModelBuilder mb) {
    base.OnModelCreating(mb);
    mb.Entity<Field>().HasMany(f => f.Crops).WithMany(c => c.Fields); // many-to-many
    mb.Entity<Crop>().HasIndex(c => c.Name).IsUnique();
    mb.Entity<Farm>().HasIndex(f => f.Name); mb.Entity<Farm>().HasIndex(f => f.FarmerId); mb.Entity<Field>().HasIndex(f => f.Name);
    mb.Entity<SoilTest>().HasIndex(t => new { t.FieldId, t.SampleDate });
    mb.Entity<SoilTest>().ToTable(t => t.HasTrigger("trg_SoilTests_UpdateField"));
    mb.Entity<FieldSummary>().HasNoKey().ToView("vw_FieldSummary");
    mb.Entity<FieldReportRow>().HasNoKey().ToView((string)null);
    foreach (var fk in mb.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()).Where(k => k.DeclaringEntityType.ClrType.Namespace == "AgriSense.FieldApi.Data" && k.DeleteBehavior == DeleteBehavior.Cascade).ToList()) fk.DeleteBehavior = DeleteBehavior.Restrict;
  }
}
