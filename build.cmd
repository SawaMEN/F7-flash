@echo off
setlocal
cd /d "%~dp0"
set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (echo .NET Framework 4.8 is required. & exit /b 1)
if not exist bin mkdir bin
set "LIBS=/r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Xml.dll /r:System.Core.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll"
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /win32manifest:app.manifest /win32icon:app.ico /out:bin\OnyxRecovery.exe %LIBS% src\*.cs
if errorlevel 1 exit /b 1
echo Built bin\OnyxRecovery.exe
if /I not "%~1"=="test" exit /b 0
"%CSC%" /nologo /target:exe /main:Tests /platform:anycpu /optimize+ /codepage:65001 /out:bin\Tests.exe %LIBS% src\*.cs tests\*.cs
if errorlevel 1 exit /b 1
bin\Tests.exe
exit /b %errorlevel%
