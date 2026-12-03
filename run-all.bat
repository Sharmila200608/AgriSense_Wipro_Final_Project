@echo off
where dotnet >nul 2>nul || (echo .NET SDK not found & pause & exit /b 1)
echo Building the whole solution...
dotnet build AgriSense.slnx -v q || (echo BUILD FAILED & pause & exit /b 1)
start "Auth 5101" cmd /k dotnet run --no-build --project src\AgriSense.Auth --urls http://localhost:5101
start "Field 5102" cmd /k dotnet run --no-build --project src\AgriSense.Field --urls http://localhost:5102
start "Sensor 5103" cmd /k dotnet run --no-build --project src\AgriSense.Sensor --urls http://localhost:5103
start "Advisory 5104" cmd /k dotnet run --no-build --project src\AgriSense.Advisory --urls http://localhost:5104
timeout /t 8 >nul
start "Gateway 5100" cmd /k dotnet run --no-build --project src\AgriSense.Gateway --urls http://localhost:5100
timeout /t 3 >nul
start "MVC Web 5080" cmd /k dotnet run --no-build --project src\AgriSense.Web --urls http://localhost:5080
echo Open http://localhost:5080
