@echo off
setlocal
set "vs="
for /f "usebackq tokens=*" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "vs=%%i"
if not defined vs exit /b 0
call "%vs%\VC\Auxiliary\Build\vcvars64.bat" >nul
if errorlevel 1 exit /b 1
cl /nologo /O2 /MT /LD /EHsc /guard:cf "%~dp0Peaks.cpp" /link /OUT:PersikPeaks.dll /guard:cf /OPT:REF /OPT:ICF /INCREMENTAL:NO
exit /b %errorlevel%
