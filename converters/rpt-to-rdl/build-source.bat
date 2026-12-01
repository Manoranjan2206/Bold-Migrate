@echo off
setlocal

rem Restore the source library project first, then build the console project
rem in both x86 (32-bit) and x64 (64-bit) flavors from the repository root.
rem
rem Both builds write into the SAME folder -- console\bin\%CONFIGURATION%\
rem following the Telerik ReportDesigner pattern. The two executables and
rem their matching *.exe.config files coexist in a single folder, and all
rem shared managed dependencies live there exactly once.
rem
rem Then the tools the console starts for each report (tools\): CrystalPreview
rem and BoldRender once per bitness (the x86 console starts the x86 tools, the
rem x64 console the x64 ones), BoldDesignerHost and the AI assistant
rem (RptToRdlAi, .NET 8) once.
rem
rem Output folder contents (docs\Application_Build_Output_Requirement.md):
rem   .env                                     the keys file (written from console\.env.example when there is none)
rem   CrystalReportToSSRSConverter.exe         (64-bit, Amd64)
rem   CrystalReportToSSRSConverter.exe.config
rem   CrystalReportToSSRSConverter.x86.exe     (32-bit, X86)
rem   CrystalReportToSSRSConverter.x86.exe.config
rem   Dependencies\                            shared managed dependencies, studio.settings.ini
rem   Dependencies\tools\x64\{CrystalPreview,BoldRender}\
rem   Dependencies\tools\x86\{CrystalPreview,BoldRender}\
rem   Dependencies\tools\BoldDesignerHost\
rem   Dependencies\tools\AiAssistant\          (RptToRdlAi.exe)
set "SCRIPT_DIR=%~dp0"
set "CONFIGURATION=%~1"
if "%CONFIGURATION%"=="" set "CONFIGURATION=Release"

set "SOURCE_PROJECT=%SCRIPT_DIR%src\CrystalReportToSSRSConverterEngine.csproj"
set "CONSOLE_SOLUTION=%SCRIPT_DIR%console\CrystalReportToSSRSConverter.sln"
set "OUTPUT_DIR=%SCRIPT_DIR%console\bin\%CONFIGURATION%"

echo Restoring %SOURCE_PROJECT%...
dotnet restore "%SOURCE_PROJECT%"
if errorlevel 1 goto :restore_failed

rem Start with a clean output folder so the final layout contains exactly
rem what the two builds produce (no stale files from prior runs).
echo Cleaning %OUTPUT_DIR%...
if exist "%OUTPUT_DIR%" rmdir /S /Q "%OUTPUT_DIR%"
if errorlevel 1 goto :build_failed

rem Build x86 first via the solution file. The solution's
rem SolutionConfigurationPlatforms section maps Release|x86 to the
rem project's Release|x86 PropertyGroup, which is required by the .NET
rem SDK's strict Configuration|Platform validation when building without
rem Visual Studio.
echo Building %CONSOLE_SOLUTION% -- %CONFIGURATION% / x86 ...
dotnet build "%CONSOLE_SOLUTION%" -c %CONFIGURATION% -p:Platform=x86
if errorlevel 1 goto :build_failed

rem Build x64 next. The 64-bit executable and its config are written to
rem OUTPUT_DIR. The shared dependency DLLs are written again (byte-identical
rem copies for AnyCPU managed assemblies), and the x86 outputs from the
rem previous step remain because their filenames differ.
echo Building %CONSOLE_SOLUTION% -- %CONFIGURATION% / x64 ...
dotnet build "%CONSOLE_SOLUTION%" -c %CONFIGURATION% -p:Platform=x64
if errorlevel 1 goto :build_failed

rem The tools write into %OUTPUT_DIR%\Dependencies\tools\ (their OutputPath).
for %%P in (x86 x64) do (
  for %%T in (CrystalPreview BoldRender) do (
    echo Building tools\%%T -- %CONFIGURATION% / %%P ...
    dotnet build "%SCRIPT_DIR%tools\%%T\%%T.csproj" -c %CONFIGURATION% -p:Platform=%%P
    if errorlevel 1 goto :build_failed
  )
)
echo Building tools\BoldDesignerHost -- %CONFIGURATION% ...
dotnet build "%SCRIPT_DIR%tools\BoldDesignerHost\BoldDesignerHost.csproj" -c %CONFIGURATION%
if errorlevel 1 goto :build_failed
echo Building tools\AiAssistant -- %CONFIGURATION% ...
dotnet build "%SCRIPT_DIR%tools\AiAssistant\RptToRdlAi.csproj" -c %CONFIGURATION%
if errorlevel 1 goto :build_failed

rem Sanity check: verify both executables, both configs, the keys file and every tool are present.
if not exist "%OUTPUT_DIR%\.env" goto :missing_outputs
if not exist "%OUTPUT_DIR%\CrystalReportToSSRSConverter.x86.exe" goto :missing_outputs
if not exist "%OUTPUT_DIR%\CrystalReportToSSRSConverter.x86.exe.config" goto :missing_outputs
if not exist "%OUTPUT_DIR%\CrystalReportToSSRSConverter.exe" goto :missing_outputs
if not exist "%OUTPUT_DIR%\CrystalReportToSSRSConverter.exe.config" goto :missing_outputs
if not exist "%OUTPUT_DIR%\Dependencies\studio.settings.ini" goto :missing_outputs
for %%P in (x86 x64) do (
  if not exist "%OUTPUT_DIR%\Dependencies\tools\%%P\CrystalPreview\CrystalPreview.exe" goto :missing_outputs
  if not exist "%OUTPUT_DIR%\Dependencies\tools\%%P\BoldRender\BoldRender.exe" goto :missing_outputs
)
if not exist "%OUTPUT_DIR%\Dependencies\tools\BoldDesignerHost\BoldDesignerHost.exe" goto :missing_outputs
if not exist "%OUTPUT_DIR%\Dependencies\tools\AiAssistant\RptToRdlAi.exe" goto :missing_outputs

echo.
echo Build completed successfully.
echo   32-bit : %OUTPUT_DIR%\CrystalReportToSSRSConverter.x86.exe
echo   64-bit : %OUTPUT_DIR%\CrystalReportToSSRSConverter.exe
rem Started without arguments (a double-click): keep the window open so the result can be read.
if "%~1"=="" pause
exit /b 0

:missing_outputs
echo.
echo Build failed: one or more expected outputs are missing in %OUTPUT_DIR%.
pause
exit /b 1

:restore_failed
echo.
echo Restore failed.
pause
exit /b 1

:build_failed
echo.
echo Build failed.
pause
exit /b 1