@echo off
setlocal
set ROOT=%~dp0
set PROJ=%ROOT%QuickNote\QuickNote.csproj
set TESTPROJ=%ROOT%QuickNote.Tests\QuickNote.Tests.csproj
set EXE=%ROOT%QuickNote\bin\Release\QuickNote.exe
set DIST=%ROOT%dist\QuickNote.exe

echo [1/3] Building QuickNote (Release / .NET Framework 4.5) ...
where msbuild >nul 2>nul
if %errorlevel%==0 (
  msbuild "%PROJ%" /p:Configuration=Release /v:minimal /nologo
) else (
  dotnet build "%PROJ%" -c Release -v:m
)
if errorlevel 1 goto :fail

echo [2/3] Building smoke tests ...
where msbuild >nul 2>nul
if %errorlevel%==0 (
  msbuild "%TESTPROJ%" /p:Configuration=Release /v:minimal /nologo
) else (
  dotnet build "%TESTPROJ%" -c Release -v:m
)
if errorlevel 1 goto :fail

echo [3/3] Copying single-file deliverable ...
if not exist "%ROOT%dist" mkdir "%ROOT%dist"
copy /Y "%EXE%" "%DIST%" >nul
if errorlevel 1 (
  rem Running instance keeps dist\QuickNote.exe locked: drop a side-by-side copy.
  copy /Y "%EXE%" "%ROOT%dist\QuickNote-new.exe" >nul
  if errorlevel 1 goto :fail
  echo NOTE: %DIST% is in use; new build written to %ROOT%dist\QuickNote-new.exe
  echo       Exit the running QuickNote from the tray, then rename it to QuickNote.exe.
)

echo.
echo Build OK -^> %DIST%
echo Smoke tests -^> "%ROOT%QuickNote.Tests\bin\Release\QuickNote.Smoke.exe"
exit /b 0

:fail
echo Build FAILED.
exit /b 1
