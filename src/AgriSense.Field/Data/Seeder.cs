using Microsoft.EntityFrameworkCore;
namespace AgriSense.FieldApi.Data;

/// <summary>SQL Server view, stored procedure and trigger (idempotent CREATE OR ALTER), applied after migrations.</summary>
public static class SqlObjects {
  static readonly string[] Batches = {
@"CREATE OR ALTER VIEW vw_FieldSummary AS
SELECT f.Id AS FieldId, f.Name AS FieldName, fm.Id AS FarmId, fm.Name AS FarmName, f.AreaAcres, f.LastSoilTestAt,
 (SELECT COUNT(*) FROM SoilTests s WHERE s.FieldId = f.Id) AS SoilTestCount,
 (SELECT COUNT(*) FROM Activities a WHERE a.FieldId = f.Id) AS ActivityCount
FROM Fields f JOIN Farms fm ON fm.Id = f.FarmId",
@"CREATE OR ALTER PROCEDURE sp_FieldReport @FieldId INT AS
BEGIN SET NOCOUNT ON;
 SELECT @FieldId AS FieldId,
  (SELECT AVG(PH) FROM SoilTests WHERE FieldId = @FieldId) AS AvgPH,
  (SELECT COUNT(*) FROM SoilTests WHERE FieldId = @FieldId) AS SoilTestCount,
  (SELECT COUNT(*) FROM Activities WHERE FieldId = @FieldId) AS ActivityCount,
  (SELECT ISNULL(SUM(QuantityKg), 0) FROM YieldRecords WHERE FieldId = @FieldId) AS TotalYieldKg
END",
@"CREATE OR ALTER TRIGGER trg_SoilTests_UpdateField ON SoilTests AFTER INSERT AS
BEGIN SET NOCOUNT ON;
 UPDATE f SET LastSoilTestAt = i.mx FROM Fields f JOIN (SELECT FieldId, MAX(SampleDate) AS mx FROM inserted GROUP BY FieldId) i ON i.FieldId = f.Id;
END" };
  public static async Task ApplyAsync(AppDb db) { foreach (var sql in Batches) await db.Database.ExecuteSqlRawAsync(sql); }
}
public static class Seeder {
  public static async Task RunAsync(IServiceProvider sp, IConfiguration cfg) {
    var db = sp.GetRequiredService<AppDb>();
    if (db.Database.GetMigrations().Any()) await db.Database.MigrateAsync(); else await db.Database.EnsureCreatedAsync();
    if (db.Database.IsSqlServer()) await SqlObjects.ApplyAsync(db);
    if (db.Crops.Any() || string.IsNullOrEmpty(cfg["Seed:DemoPassword"])) return;
    var rice = new Crop { Name = "Rice", Category = "Cereal", GrowingDays = 130 }; var banana = new Crop { Name = "Banana", Category = "Fruit", GrowingDays = 300 };
    var maize = new Crop { Name = "Maize", Category = "Cereal", GrowingDays = 110 }; var cotton = new Crop { Name = "Cotton", Category = "Fibre", GrowingDays = 160 };
    db.Crops.AddRange(rice, banana, maize, cotton, new Crop { Name = "Tomato", Category = "Vegetable", GrowingDays = 100 }); db.SaveChanges();
    var fa = new Farm { FarmerId = "u-farmer1", Name = "Demo Farm", Location = "Thanjavur, Tamil Nadu", TotalAreaAcres = 10 }; var fb = new Farm { FarmerId = "u-farmer2", Name = "Green Valley Farm", Location = "Coimbatore, Tamil Nadu", TotalAreaAcres = 6 };
    db.Farms.AddRange(fa, fb); db.SaveChanges();
    var north = new Field { FarmId = fa.Id, Name = "North Field", AreaAcres = 4, SoilType = "Red loam", CropName = "Rice", Latitude = 10.78, Longitude = 79.14, LastSoilTestAt = DateTime.Today.AddDays(-10), Crops = { rice } };
    var river = new Field { FarmId = fa.Id, Name = "River Plot", AreaAcres = 3, SoilType = "Alluvial", CropName = "Banana", Latitude = 10.80, Longitude = 79.10, LastSoilTestAt = DateTime.Today.AddDays(-20), Crops = { banana } };
    var east = new Field { FarmId = fb.Id, Name = "East Plot", AreaAcres = 2.5, SoilType = "Black cotton", CropName = "Maize", Latitude = 11.0168, Longitude = 76.9558, LastSoilTestAt = DateTime.Today.AddDays(-5), Crops = { maize, cotton } };
    db.Fields.AddRange(north, river, east); db.SaveChanges();
    db.SoilTests.AddRange(new SoilTest { FieldId = north.Id, SampleDate = DateTime.Today.AddDays(-10), PH = 5.2, MoisturePercent = 15, NitrogenKgHa = 220, PhosphorusKgHa = 12, PotassiumKgHa = 150, CreatedByUserId = "u-farmer1" },
      new SoilTest { FieldId = river.Id, SampleDate = DateTime.Today.AddDays(-20), PH = 6.8, MoisturePercent = 32, NitrogenKgHa = 260, PhosphorusKgHa = 20, PotassiumKgHa = 210, CreatedByUserId = "u-farmer1" },
      new SoilTest { FieldId = east.Id, SampleDate = DateTime.Today.AddDays(-5), PH = 7.9, CreatedByUserId = "u-farmer2" });
    db.Activities.AddRange(new AgriActivity { FieldId = north.Id, Type = "Sowing", Date = DateTime.Today.AddDays(-40), Notes = "Direct seeding", CreatedByUserId = "u-farmer1" },
      new AgriActivity { FieldId = north.Id, Type = "Irrigation", Date = DateTime.Today.AddDays(-6), Quantity = 25, Unit = "mm", CreatedByUserId = "u-farmer1" },
      new AgriActivity { FieldId = river.Id, Type = "Fertilizer application", Date = DateTime.Today.AddDays(-15), Quantity = 40, Unit = "kg", CreatedByUserId = "u-farmer1" },
      new AgriActivity { FieldId = east.Id, Type = "Weeding", Date = DateTime.Today.AddDays(-3), CreatedByUserId = "u-farmer2" });
    db.YieldRecords.AddRange(new YieldRecord { FieldId = north.Id, HarvestDate = DateTime.Today.AddDays(-200), QuantityKg = 5200, Notes = "Previous season" }, new YieldRecord { FieldId = river.Id, HarvestDate = DateTime.Today.AddDays(-90), QuantityKg = 8300, Notes = "First cut" });
    db.SaveChanges();
  }
}
