@echo off
setlocal
cd /d "%~dp0"
where dotnet >nul 2>nul
if errorlevel 1 (
 echo Instale o SDK .NET com suporte ao .NET Framework 4.8.
 pause
 exit /b 1
)
dotnet build LMUOverlay.csproj -c Release
if errorlevel 1 (pause & exit /b 1)
copy /y "bin\Release\net48\LMUOverlay.exe" "LMUOverlay.exe" >nul
copy /y "bin\Release\net48\LMUOverlay.exe.config" "LMUOverlay.exe.config" >nul
copy /y "bin\Release\net48\NAudio*.dll" . >nul
copy /y "bin\Release\net48\Microsoft.Win32.Registry.dll" . >nul
copy /y "bin\Release\net48\System.Security.AccessControl.dll" . >nul
copy /y "bin\Release\net48\System.Security.Principal.Windows.dll" . >nul
echo Compilacao concluida. Para gerar o instalador MSI, execute: wix build installer\ArtsLmuOverlay.wxs -o Instalar-Arts-LMU-Overlay-0.14.0.msi
pause
