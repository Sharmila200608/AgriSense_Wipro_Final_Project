@echo off
REM Creates the EF Core "InitialCreate" migration for every service that owns a database. Run ONCE, then commit the Migrations folders.
where dotnet >nul 2>nul || (echo .NET SDK not found & pause & exit /b 1)
dotnet ef --version >nul 2>nul || dotnet tool install --global dotnet-ef
for %%S in (Auth Field Sensor Advisory) do (
  echo === %%S ===
  dotnet ef migrations add InitialCreate --project src\AgriSense.%%S --output-dir Migrations || (echo FAILED for %%S & pause & exit /b 1)
)
echo.
echo Done. IMPORTANT: if your local databases were created earlier without migrations, drop them first so the migrations can create them:
echo   dotnet ef database drop --project src\AgriSense.Auth --force   (same for Field, Sensor, Advisory)
echo Then start the services (run-all.bat): they call Migrate() automatically.
pause
