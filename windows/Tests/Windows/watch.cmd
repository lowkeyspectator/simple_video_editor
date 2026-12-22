@rem Builds watch.exe from watch.cpp with the Visual Studio that is on this machine.
@echo off
for /f "usebackq tokens=*" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -property installationPath`) do set VS=%%i
if "%PROCESSOR_ARCHITECTURE%"=="ARM64" (call "%VS%\VC\Auxiliary\Build\vcvarsall.bat" arm64) else (call "%VS%\VC\Auxiliary\Build\vcvarsall.bat" x64)
cl /nologo /EHsc /std:c++20 /O2 /W3 /DUNICODE /D_UNICODE "%~dp0watch.cpp" /Fe:watch.exe
