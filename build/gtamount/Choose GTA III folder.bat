@echo off
setlocal EnableExtensions DisableDelayedExpansion
rem Tells the GTA III mount for s&box where the game is, for copies that aren't Steam's: Rockstar's launcher or the CD.
rem It puts a link to that folder in s&box's core\gta3_mount and "copy = retail" in gta3_config.txt beside it: a mount can't
rem open folders of its own accord, only see what's in s&box's. Nothing in the game's folder is copied or changed.
rem   Choose GTA III folder.bat                     asks
rem   Choose GTA III folder.bat "D:\Games\GTA III"  uses that one
rem   Choose GTA III folder.bat steam               back to Steam's copy
rem Double-clicked: the asking is done by a second one, so that this window stays open whatever happens to that.
if not "%~1"=="" goto begin
cmd /c ""%~f0" /ask"
pause
endlocal & exit /b

:begin
for %%D in ("%~dp0..\..\core") do set "CORE=%%~fD"
set "OURS=%CORE%\gta3_mount"
set "LINK=%OURS%\game"
set "CONFIG=%OURS%\gta3_config.txt"
set "SYS=%SystemRoot%\System32"
set "ASKED="
set "GAME=%~1"
if /i "%~1"=="/ask" set "ASKED=1"
if not exist "%CORE%\" goto misplaced
if not defined ASKED goto check

echo.
echo   GTA III for s^&box: which copy of the game?
echo.
set "NOW=steam"
if exist "%CONFIG%" %SYS%\findstr.exe /r /i /c:"^ *copy *= *retail" "%CONFIG%" >nul && set "NOW=retail"
if "%NOW%"=="retail" if exist "%LINK%\gta3.exe" echo   Now: the retail copy in the folder chosen before.
if "%NOW%"=="retail" if not exist "%LINK%\gta3.exe" echo   Now: the retail copy, but it's gone from the folder chosen before. Choose it again.
if "%NOW%"=="steam" echo   Now: Steam's copy.
echo.
echo   Paste the folder your GTA III is installed in (the one with gta3.exe in it), then press Enter.
echo   For Steam's copy type: steam
:ask
echo.
set "GAME="
set /p "GAME=  > "
if not defined GAME goto nothing

:check
rem Quotes off, and gta3.exe itself will do too.
set "GAME=%GAME:"=%"
if not defined GAME goto nothing
if /i "%GAME%"=="steam" goto steam
if /i "%GAME:~-9%"=="\gta3.exe" set "GAME=%GAME:~0,-9%"
if "%GAME:~-1%"=="\" set "GAME=%GAME:~0,-1%"
if "%GAME:~-1%"==":" set "GAME=%GAME%\"
if not exist "%GAME%\gta3.exe" goto noexe
if not exist "%GAME%\models\gta3.img" goto noimg
if not exist "%GAME%\data\gta3.dat" goto noimg
if not exist "%OURS%" mkdir "%OURS%"
call :unlink
if exist "%LINK%" goto inway
mklink /J "%LINK%" "%GAME%" >nul
if not exist "%LINK%\gta3.exe" goto nolink
call :config retail
echo.
echo   Done: s^&box will use "%GAME%".
echo   Restart s^&box if it's running.
goto end

:steam
if not exist "%OURS%" mkdir "%OURS%"
call :unlink
if exist "%LINK%" goto inway
call :config steam
echo.
echo   Done: s^&box will use Steam's copy. Restart it if it's running.
goto end

:nothing
echo   No folder given; nothing was changed.
set "GAME="
goto failed
:misplaced
echo   This has to be in s^&box's own mounts folder (steamapps\common\sbox\mounts\gtamount); nothing was changed.
set "GAME="
goto failed
:noexe
echo   There's no gta3.exe in "%GAME%"; nothing was changed.
goto failed
:noimg
echo   "%GAME%" has a gta3.exe but not the game's models\gta3.img and data\gta3.dat; nothing was changed.
echo   It has to be the original GTA III, not The Definitive Edition.
goto failed
:inway
echo   "%LINK%" is in the way and isn't a link; it was left alone.
goto failed
:nolink
echo   Windows couldn't make the link. The game has to be on a drive of this computer, not on a network.
goto failed

rem Only ever takes the link away: without /s, a folder with anything of its own in it stays.
:unlink
rmdir "%LINK%" 2>nul
exit /b 0

rem The settings file, as the mount reads it.
:config
>"%CONFIG%" echo # Which copy of GTA III the mount uses. Restart s^&box after changing it.
>>"%CONFIG%" echo #   steam   the one Steam installed (what it does by default)
>>"%CONFIG%" echo #   retail  one from Rockstar's launcher or a CD, in the folder given to "Choose GTA III folder.bat"
>>"%CONFIG%" echo copy = %1
exit /b 0

rem A wrong answer is asked for again; an empty one ends it.
:failed
if defined ASKED if defined GAME goto ask
endlocal & exit /b 1
:end
endlocal & exit /b 0
