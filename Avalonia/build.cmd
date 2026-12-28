@echo off
rem build.cmd            single exe, needs the .NET 11 Desktop Runtime
rem build.cmd standalone single exe with the runtime inside
setlocal
set SC=false
if /i "%~1"=="standalone" set SC=true
dotnet publish "%~dp0OpenLcrStudio.Avalonia.csproj" -c Release -r win-x64 --self-contained %SC% -p:EnableCompressionInSingleFile=%SC% -o "%~dp0publish"
