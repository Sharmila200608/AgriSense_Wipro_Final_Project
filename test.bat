@echo off
dotnet test tests\AgriSense.Tests
if errorlevel 1 (echo TESTS FAILED & pause & exit /b 1)
