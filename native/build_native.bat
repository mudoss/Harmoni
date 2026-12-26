@echo off
setlocal enabledelayedexpansion
cd /d "%~dp0"
echo === Harmoni native build ===

set "VCVARS="
set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if exist "%VSWHERE%" (
  for /f "usebackq delims=" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VCVARS=%%i\VC\Auxiliary\Build\vcvars64.bat"
)
if not defined VCVARS (
  echo C++ build tools not found. Installing Visual Studio Build Tools via winget...
  set "LOC="
  if exist D:\ set "LOC=--installPath D:\VSBuildTools"
  winget install --id Microsoft.VisualStudio.2022.BuildTools -e --accept-package-agreements --accept-source-agreements --override "--quiet --wait --norestart --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended !LOC!"
  if exist "%VSWHERE%" (
    for /f "usebackq delims=" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VCVARS=%%i\VC\Auxiliary\Build\vcvars64.bat"
  )
)
if not defined VCVARS ( echo FAILED: could not find or install the C++ build tools. & ( if /i not "%~1"=="nopause" pause ) & exit /b 1 )
call "%VCVARS%" >nul
if errorlevel 1 ( echo FAILED: vcvars64 & ( if /i not "%~1"=="nopause" pause ) & exit /b 1 )

if not exist ..\bin mkdir ..\bin
if not exist obj mkdir obj

echo [1/3] DSP self-test
cl /nologo /O2 /EHsc /std:c++17 /Fo:obj\ /Fe:obj\dsptest.exe test.cpp >obj\dsptest.log 2>&1
if errorlevel 1 ( type obj\dsptest.log & echo FAILED: DSP test did not compile & ( if /i not "%~1"=="nopause" pause ) & exit /b 1 )
obj\dsptest.exe
if errorlevel 1 ( echo FAILED: DSP self-test & ( if /i not "%~1"=="nopause" pause ) & exit /b 1 )

echo [2/3] APO (HarmoniApo.dll)
cl /nologo /O2 /LD /MT /EHsc /std:c++17 /W3 /Fo:obj\ /Fe:..\bin\HarmoniApo.dll HarmoniApo.cpp /link /DEF:HarmoniApo.def ole32.lib advapi32.lib uuid.lib
if errorlevel 1 ( echo FAILED: HarmoniApo.dll & ( if /i not "%~1"=="nopause" pause ) & exit /b 1 )

echo [3/3] Setup tool (HarmoniApoSetup.exe)
cl /nologo /O2 /MT /EHsc /std:c++17 /W3 /Fo:obj\ /Fe:..\bin\HarmoniApoSetup.exe HarmoniApoSetup.cpp /link advapi32.lib ole32.lib uuid.lib
if errorlevel 1 ( echo FAILED: HarmoniApoSetup.exe & ( if /i not "%~1"=="nopause" pause ) & exit /b 1 )

echo.
echo BUILD OK: ..\bin\HarmoniApo.dll and ..\bin\HarmoniApoSetup.exe

if /i not "%~1"=="nopause" pause
exit /b 0
