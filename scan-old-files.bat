@echo off
REM Ultra-fast batch file to estimate data size and files older than 3 years
REM Usage: scan-old-files.bat [folder_path]
REM If no path provided, scans current directory

setlocal enabledelayedexpansion

if "%~1"=="" (
    set "SCAN_PATH=%CD%"
    echo No path provided. Scanning current directory: %SCAN_PATH%
) else (
    set "SCAN_PATH=%~1"
    echo Scanning directory: %SCAN_PATH%
)

echo.
echo ========================================
echo ULTRA-FAST DATA SIZE ESTIMATE
echo FILES OLDER THAN 3 YEARS
echo ========================================
echo.

echo Getting quick size estimate using robocopy...
echo.

REM Use robocopy for ultra-fast directory analysis
for /f "tokens=*" %%i in ('robocopy "%SCAN_PATH%" "%SCAN_PATH%" /L /NJH /NJS /NP /NDL /NC /NS /E ^| findstr /r /c:"[0-9][0-9]*[ ]*Files"') do (
    set "TOTAL_FILES_LINE=%%i"
)

REM Get total size using dir command (faster than PowerShell for large dirs)
for /f "tokens=*" %%i in ('dir "%SCAN_PATH%" /s /a-d ^| findstr /r /c:"File(s)" ^| findstr /v "Dir(s)"') do (
    set "SIZE_LINE=%%i"
)

REM Extract numbers from the lines
for /f "tokens=1 delims= " %%a in ("%TOTAL_FILES_LINE%") do set "TOTAL_FILES=%%a"
for /f "tokens=3 delims= " %%a in ("%SIZE_LINE%") do set "TOTAL_SIZE_BYTES=%%a"

echo Total files found: %TOTAL_FILES%
echo Total size (raw): %TOTAL_SIZE_BYTES% bytes

REM Now get files older than 3 years using forfiles (much faster than PowerShell for counting)
echo.
echo Counting files older than 3 years...

set "OLD_FILES_COUNT=0"
for /f %%c in ('forfiles /p "%SCAN_PATH%" /s /d -1095 /c "cmd /c echo @file" 2^>nul ^| find /c "@file"') do set "OLD_FILES_COUNT=%%c"

REM Estimate old data size (rough approximation: assume old files are average size)
if %TOTAL_FILES% gtr 0 (
    set /a "AVG_SIZE=%TOTAL_SIZE_BYTES%/%TOTAL_FILES%"
    set /a "EST_OLD_SIZE=%AVG_SIZE%*%OLD_FILES_COUNT%"
) else (
    set "EST_OLD_SIZE=0"
)

REM Format sizes nicely
call :FormatSize %TOTAL_SIZE_BYTES%
set "TOTAL_SIZE_FORMATTED=%FORMATTED_SIZE%"

call :FormatSize %EST_OLD_SIZE%
set "OLD_SIZE_FORMATTED=%FORMATTED_SIZE%"

echo.
echo ========================================
echo ESTIMATE RESULTS
echo ========================================
echo.
echo Total data size: %TOTAL_SIZE_FORMATTED%
echo Estimated data older than 3 years: %OLD_SIZE_FORMATTED%
if %TOTAL_SIZE_BYTES% gtr 0 (
    set /a "PERCENT=(%EST_OLD_SIZE%*100)/%TOTAL_SIZE_BYTES%"
    echo Estimated percentage old: %PERCENT%%%
)
echo.
echo Total files: %TOTAL_FILES%
echo Files older than 3 years: %OLD_FILES_COUNT%
echo.
echo NOTE: Size estimate for old files is approximate (uses average file size)
echo.

goto :eof

:FormatSize
set "bytes=%1"
if %bytes% lss 1024 (
    set "FORMATTED_SIZE=%bytes% B"
) else if %bytes% lss 1048576 (
    set /a "kb=%bytes%/1024"
    set "FORMATTED_SIZE=%kb% KB"
) else if %bytes% lss 1073741824 (
    set /a "mb=%bytes%/1048576"
    set "FORMATTED_SIZE=%mb% MB"
) else (
    set /a "gb=%bytes%/1073741824"
    set "FORMATTED_SIZE=%gb% GB"
)
goto :eof

echo.
echo ========================================
echo Analysis completed.
pause
