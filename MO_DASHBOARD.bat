@echo off
setlocal
title EduLens - Windows Demo
set "DemoMode=true"
set "ASPNETCORE_URLS="
if exist "%~dp0output\EduLens_Portable_Win64\EduLens.exe" (
    cd /d "%~dp0output\EduLens_Portable_Win64" || exit /b 1
    start "" "EduLens.exe"
    exit /b
)
cd /d "%~dp0ExamAnalyticsDashboard" || exit /b 1
set "ASPNETCORE_ENVIRONMENT=Development"
dotnet run --no-launch-profile
if errorlevel 1 pause
