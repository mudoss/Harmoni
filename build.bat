@echo off
setlocal enabledelayedexpansion
cd /d "%~dp0"
title Harmoni build
echo ==================================================
echo   Harmoni build  (portable EXE + setup EXE)
echo ==================================================
echo.

rem Keep downloaded packages off the Windows drive when a D: drive exists.
if exist D:\ set "NUGET_PACKAGES=D:\.nuget\packages"

if not exist dist mkdir dist
if not exist bin mkdir bin

rem ---------- 1. .NET 8 SDK ----------
call :find_dotnet
if defined DOTNET goto have_dotnet
echo [1/6] .NET 8 SDK not found. Installing with winget...
winget install --id Microsoft.DotNet.SDK.8 -e --accept-package-agreements --accept-source-agreements
call :find_dotnet
if not defined DOTNET goto fail_dotnet
:have_dotnet
echo [1/6] .NET SDK: %DOTNET%

rem ---------- 2. Inno Setup ----------
call :find_iscc
if defined ISCC goto have_iscc
echo [2/6] Inno Setup not found. Installing with winget...
winget install --id JRSoftware.InnoSetup -e --accept-package-agreements --accept-source-agreements
call :find_iscc
if not defined ISCC goto fail_iscc
:have_iscc
echo [2/6] Inno Setup: %ISCC%

rem ---------- 3. native audio processor ----------
echo [3/6] Building the native audio processor...
call native\build_native.bat nopause
if errorlevel 1 goto fail_native
if not exist bin\HarmoniApo.dll goto fail_native
if not exist bin\HarmoniApoSetup.exe goto fail_native

rem ---------- 4. self-tests ----------
echo [4/6] Running self-tests...
"%DOTNET%" run --project src\Harmoni.Tests\Harmoni.Tests.csproj -c Release
if errorlevel 1 goto fail_tests

rem ---------- 5. application (portable single-file EXE) ----------
echo [5/6] Building the application...
if exist dist\app rmdir /s /q dist\app
"%DOTNET%" publish src\Harmoni.App\Harmoni.App.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o dist\app
if errorlevel 1 goto fail_app
if not exist dist\app\Harmoni.exe goto fail_app
copy /y dist\app\Harmoni.exe dist\Harmoni-Portable.exe >nul

rem ---------- 6. installer ----------
echo [6/6] Building the installer...
"%ISCC%" /Qp installer\Harmoni.iss
if errorlevel 1 goto fail_installer
if not exist dist\Harmoni-Setup.exe goto fail_installer

echo.
echo ==================================================
echo   BUILD OK
echo   Portable : %~dp0dist\Harmoni-Portable.exe
echo   Installer: %~dp0dist\Harmoni-Setup.exe
echo ==================================================
for %%F in (dist\Harmoni-Portable.exe dist\Harmoni-Setup.exe) do echo   %%F  %%~zF bytes
echo.
pause
exit /b 0

:find_dotnet
set "DOTNET="
dotnet --list-sdks 2>nul | findstr /b "8\." >nul && set "DOTNET=dotnet"
if defined DOTNET exit /b 0
if exist "%ProgramFiles%\dotnet\dotnet.exe" (
  "%ProgramFiles%\dotnet\dotnet.exe" --list-sdks 2>nul | findstr /b "8\." >nul && set "DOTNET=%ProgramFiles%\dotnet\dotnet.exe"
)
exit /b 0

:find_iscc
set "ISCC="
if exist "%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe" set "ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe"
if exist "%ProgramFiles%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if exist "%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe" set "ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
exit /b 0

:fail_dotnet
echo FAILED: could not find or install the .NET 8 SDK.
goto failed
:fail_iscc
echo FAILED: could not find or install Inno Setup.
goto failed
:fail_native
echo FAILED: native audio processor build (see messages above).
goto failed
:fail_tests
echo FAILED: self-tests (see messages above). Nothing was packaged.
goto failed
:fail_app
echo FAILED: application build (see messages above).
goto failed
:fail_installer
echo FAILED: installer build (see messages above).
goto failed
:failed
echo.
echo Copy the text above into a bug report (github.com/mudoss/Harmoni/issues).
pause
exit /b 1
