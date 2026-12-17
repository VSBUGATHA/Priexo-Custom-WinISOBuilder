@echo off
setlocal
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" (
    echo ERROR: csc.exe not found at %CSC%
    exit /b 1
)
if not exist "%~dp0tools\oscdimg.exe" (
    echo ERROR: tools\oscdimg.exe not found!
    echo Copy oscdimg.exe from Windows ADK Deployment Tools into tools\oscdimg.exe
    exit /b 1
)
"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /win32manifest:"%~dp0src\app.manifest" /resource:"%~dp0tools\oscdimg.exe",oscdimg.exe /out:"%~dp0PriexoCustomWinISOBuilder.exe" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll "%~dp0src\Program.cs"
if %errorlevel% neq 0 (
    echo Build failed!
    exit /b %errorlevel%
)
echo Built PriexoCustomWinISOBuilder.exe successfully!
