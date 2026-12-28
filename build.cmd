@echo off
rem Needs the .NET 11 SDK.  Use "build.cmd standalone" to bundle the .NET runtime.
if /i "%~1"=="standalone" (
  dotnet publish "%~dp0OpenLcrStudio.csproj" -c Release -r win-x64 --self-contained true -p:EnableCompressionInSingleFile=true -o "%~dp0publish"
) else (
  dotnet publish "%~dp0OpenLcrStudio.csproj" -c Release -r win-x64 --self-contained false -o "%~dp0publish"
)
