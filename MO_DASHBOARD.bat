@echo off
title ExamAnalytics Dashboard (SQLite - Offline)
cd /d "%~dp0ExamAnalyticsDashboard"
if exist "bin\Release\net10.0\win-x64\publish\ExamAnalyticsDashboard.exe" (
    "bin\Release\net10.0\win-x64\publish\ExamAnalyticsDashboard.exe" --open-browser
) else (
    dotnet run -- --open-browser
)
pause
