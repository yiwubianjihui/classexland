@echo off
setlocal EnableExtensions

rem ============================================================
rem  教学喵喵包 - ClassIsland 教室一键部署模板
rem  流程：检查环境 -> 结束进程 -> 备份上课提示 -> 同步 -> 合并上课提示 -> 复检 -> 启动 -> 安装摇人器 -> 最终复检
rem ============================================================

set "ROOM=20"
set "SCRIPT_DIR=%~dp0"
set "SRC=%SCRIPT_DIR%ClassIsland-%ROOM%"
set "DST=D:\ClassIsland-%ROOM%"
set "LOG=%SCRIPT_DIR%deploy-%ROOM%.log"
set "ROBOCOPY_LOG=%SCRIPT_DIR%robocopy-%ROOM%.log"
set "PS_EXE=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
set "PS_HELPER=%~dp0deploy-process-helper.ps1"

rem ---- 摇人器安装选项：1 = 启用，0 = 关闭 ----
set "LP_DIR=%ProgramFiles%\LuckyPicker"
set "LP_DESKTOP=1"
set "LP_STARTMENU=1"
set "LP_PRELOAD=1"
set "LP_AUTOSTART=1"

rem ---- 是否重启 ClassIsland：1 = 重启，0 = 不重启 ----
set "RESTART_CLASSISLAND=1"

title 教学喵喵包 - %ROOM% 号机部署
cls
call :Log "=============================================="
call :Log " 教学喵喵包 - %ROOM% 号机部署"
call :Log " 时间：%DATE% %TIME%"
call :Log "=============================================="

rem ---------- 0. 管理员提权 ----------
fltmc >nul 2>&1
if errorlevel 1 (
    call :Log "[提示] 需要管理员权限，正在尝试提权后重新运行..."
    powershell -NoProfile -ExecutionPolicy Bypass -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    if errorlevel 1 (
        call :Log "[错误] 提权失败或用户取消 UAC，部署未执行。"
        exit /b 1
    )
    exit /b 0
)

rem ---------- 1. 环境检查 ----------
call :Log ""
call :Log "[1/8] 环境检查..."
if not exist "%SRC%\ClassIsland.exe" (
    call :Log "[错误] 缺少源目录文件：%SRC%"
    goto :Fail
)
if not exist "D:\" (
    call :Log "[错误] 未找到 D 盘，请检查硬盘是否已接入"
    goto :Fail
)
del /f /q "%SCRIPT_DIR%luckypicker-setup-error.log" >nul 2>&1
call :Log "  - 源目录：%SRC%"
call :Log "  - 目标目录：%DST%"

set "FREE_MB=0"
for /f "delims=" %%S in ('powershell -NoProfile -Command "[math]::Floor((Get-PSDrive D).Free/1MB)" 2^>nul') do set "FREE_MB=%%S"
if %FREE_MB% LSS 500 call :Log "  - [警告] D 盘剩余空间不足 500 MB，请同步检查剩余容量"

rem ---------- 2. 结束所有目标进程 ----------
call :Log ""
call :Log "[2/8] 结束 ClassIsland 与 LuckyPicker 进程..."
for %%P in ("LuckyPicker.exe" "ClassIsland.Desktop.exe" "ClassIsland.exe") do (
    call :KillProcess "%%~P"
    if errorlevel 1 (
        call :Log "[错误] 目标进程无法全部结束，立即中止部署；不会执行 robocopy，也不会启动新实例。"
        goto :Fail
    )
)
call :EnsureNoProcesses
if errorlevel 1 (
    call :Log "[错误] 结束进程后复检未通过，立即中止部署；不会执行 robocopy。"
    goto :Fail
)

rem ---------- 3. 备份上课提示 ----------
call :Log ""
call :Log "[3/8] 备份教室机上课提示..."
pushd "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "merge-class-tips.ps1" -Mode Backup -Room %ROOM%
set "TIPS_RC=%ERRORLEVEL%"
popd
if not "%TIPS_RC%"=="0" (
    call :Log "[错误] 上课提示备份失败，中止部署；尚未执行 robocopy。"
    goto :Fail
)
call :Log "  - 上课提示备份完成"

rem ---------- 4. 同步 ClassIsland ----------
call :Log ""
call :Log "[4/8] robocopy 前进程复检..."
call :EnsureNoProcesses
if errorlevel 1 (
    call :Log "[错误] robocopy 前仍有目标进程，立即中止部署。"
    goto :Fail
)

call :Log "  - 开始同步 ClassIsland 文件..."
call :RunLogged robocopy "%SRC%" "%DST%" /mir /e /mt:16 /z /r:2 /w:2 /nfl /ndl /np /XD Backups Cache Logs /LOG:"%ROBOCOPY_LOG%"
set "RC=%ERRORLEVEL%"
if %RC% GEQ 8 (
    call :Log "[错误] 文件同步失败，robocopy 退出码 %RC%；独立日志：%ROBOCOPY_LOG%"
    goto :Fail
)
if not exist "%DST%\ClassIsland.exe" (
    call :Log "[错误] 同步完成后未找到 %DST%\ClassIsland.exe"
    goto :Fail
)
call :Log "  - 文件同步完成，robocopy 退出码 %RC%；独立日志：%ROBOCOPY_LOG%"

rem ---------- 5. 合并上课提示 ----------
call :Log ""
call :Log "[5/8] 合并教室机上课提示并写回 YBH.json..."
pushd "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "merge-class-tips.ps1" -Mode Merge -Room %ROOM%
set "TIPS_RC=%ERRORLEVEL%"
popd
if not "%TIPS_RC%"=="0" (
    call :Log "[错误] 上课提示合并失败；因源文件已同步，原教室机 YBH.json 已被替换。"
    goto :Fail
)
call :Log "  - 上课提示合并完成"

rem ---------- 6. 启动前复检并启动 ClassIsland ----------
call :Log ""
call :Log "[6/8] 启动 ClassIsland 前进程复检..."
call :EnsureNoProcesses
if errorlevel 1 (
    call :Log "[错误] 启动前仍有目标进程，立即中止部署；不会启动新实例。"
    goto :Fail
)

if "%RESTART_CLASSISLAND%"=="1" (
    call :Log "  - 正在启动 ClassIsland..."
    start "" /d "%DST%" "%DST%\ClassIsland.exe"
    if errorlevel 1 (
        call :Log "[错误] 启动 ClassIsland 失败。"
        goto :Fail
    )
    call :WaitStarted
    if errorlevel 1 (
        call :Log "[错误] ClassIsland 启动后未通过进程复检，请检查 ClassIsland.Desktop.exe 是否正常启动。"
        goto :Fail
    )
    call :Log "  - 启动复检通过：ClassIsland.Desktop.exe 正在运行（启动器 ClassIsland.exe 退出属正常）。"
) else (
    call :Log "  - 按配置不重启 ClassIsland"
)

rem ---------- 7. 安装 LuckyPicker ----------
call :Log ""
call :Log "[7/8] 安装 YBH 定制摇人器..."
set "LP_SETUP="
set "LP_FAIL="
for /f "delims=" %%F in ('dir /b /a-d /o-d "%SCRIPT_DIR%LuckyPicker-win-setup-*.exe" 2^>nul') do (
    if not defined LP_SETUP set "LP_SETUP=%SCRIPT_DIR%%%F"
)
if not defined LP_SETUP (
    call :Log "  - [错误] 未找到安装包：脚本目录下没有 LuckyPicker-win-setup-*.exe。"
    set "LP_FAIL=1"
) else (
    call :Log "  - 安装包：%LP_SETUP%"
    del /f /q "%TEMP%\luckypicker_setup_error.log" >nul 2>&1
    "%LP_SETUP%" /silent "%LP_DIR%" %LP_DESKTOP% %LP_STARTMENU% %LP_PRELOAD% %LP_AUTOSTART%
    if errorlevel 1 (
        call :Log "  - [错误] 摇人器安装命令失败。"
        set "LP_FAIL=1"
        if exist "%TEMP%\luckypicker_setup_error.log" (
            type "%TEMP%\luckypicker_setup_error.log" >>"%LOG%" 2>&1
            copy /y "%TEMP%\luckypicker_setup_error.log" "%SCRIPT_DIR%luckypicker-setup-error.log" >nul 2>&1
        )
    ) else (
        if exist "%LP_DIR%\LuckyPicker.exe" (
            call :Log "  - 摇人器安装命令成功。"
            set "LP_VER="
            for /f "tokens=3" %%V in ('reg query "HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\LuckyPicker" /v DisplayVersion 2^>nul') do set "LP_VER=%%V"
            call :CheckLpVer
        ) else (
            call :Log "  - [错误] 安装命令返回成功，但未找到 %LP_DIR%\LuckyPicker.exe。"
            set "LP_FAIL=1"
        )
    )
)
if defined LP_FAIL (
    call :Log "[错误] LuckyPicker 安装或版本校验失败，部署失败。"
    if exist "%SCRIPT_DIR%luckypicker-setup-error.log" call :Log "      错误详情已保存到 %SCRIPT_DIR%luckypicker-setup-error.log"
    goto :Fail
)

rem ---------- 8. 清理与最终复检 ----------
call :Log ""
call :Log "[8/8] 清理临时文件并最终复检..."
del /f /q "%TEMP%\lucky_app_*.zip" >nul 2>&1
del /f /q "%TEMP%\luckypicker_setup.log" >nul 2>&1
call :Log "  - 临时文件已清理"
call :VerifyFinalState
if errorlevel 1 (
    call :Log "[错误] 最终状态复检失败，部署失败。"
    goto :Fail
)

call :Log ""
call :Log "[完成] %ROOM% 号机部署成功。"
call :Log "日志文件：%LOG%"
echo.
pause
exit /b 0

:Fail
call :Log ""
call :Log "[失败] 部署未完成，请查看上方错误；部署流程已中止。"
if defined TREE_FILE if exist "%TREE_FILE%" call :Log "进程树 PID 清单：%TREE_FILE%"
call :Log "日志文件：%LOG%"
echo.
pause
exit /b 1

rem ============================================================
rem  子程序
rem ============================================================

:Log
if "%~1"=="" (
    echo.
    >>"%LOG%" echo.
    exit /b 0
)
echo %~1
>>"%LOG%" echo [%DATE% %TIME%] %~1 2>nul
exit /b 0

:IsRunning
rem 返回：0=运行中，1=不存在，2=查询失败。查询失败绝不能当作不存在。
set "PROC_NAME=%~1"
call "%PS_EXE%" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%PS_HELPER%" -Mode IsRunning -Name "%~1" >nul 2>&1
exit /b %ERRORLEVEL%

:SnapshotProcessTree
rem 记录主进程及全部后代的 PID；/t 漏掉子进程时也能发现。
set "TREE_FILE=%TEMP%\classisland-deploy-%ROOM%-%RANDOM%.pids"
set "PROC_NAME=%~1"
set "SNAP_RC=0"
call "%PS_EXE%" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%PS_HELPER%" -Mode Snapshot -Name "%~1" -TreeFile "%TREE_FILE%"
set "SNAP_RC=%ERRORLEVEL%"
if not "%SNAP_RC%"=="0" (
    del /f /q "%TREE_FILE%" >nul 2>&1
    call :Log "  - [错误] 无法获取 %~1 的进程树 PID 快照，查询返回 %SNAP_RC%。"
    exit /b 1
)
if not exist "%TREE_FILE%" (
    call :Log "  - [错误] 未生成 %~1 的进程树 PID 快照。"
    exit /b 1
)
exit /b 0

:WaitProcessIds
call "%PS_EXE%" -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%PS_HELPER%" -Mode WaitIds -TreeFile "%TREE_FILE%" >nul 2>&1
exit /b %ERRORLEVEL%

:WaitProcessTree
set "WPT_INDEX=0"
:WaitProcessTreeLoop
call :WaitProcessIds
set "WPT_RC=%ERRORLEVEL%"
if "%WPT_RC%"=="0" exit /b 0
if "%WPT_RC%"=="2" exit /b 2
set /a "WPT_INDEX+=1" >nul
if %WPT_INDEX% LSS %~2 (
    ping -n 2 127.0.0.1 >nul
    goto :WaitProcessTreeLoop
)
exit /b 1

:KillProcess
set "PROC=%~1"
set "TREE_FILE="
call :IsRunning "%PROC%"
set "RUN_RC=%ERRORLEVEL%"
if "%RUN_RC%"=="1" (
    call :Log "  - %PROC% 当前未运行"
    exit /b 0
)
if not "%RUN_RC%"=="0" (
    call :Log "  - [错误] 查询 %PROC% 状态失败，无法安全结束进程。"
    exit /b 1
)
call :SnapshotProcessTree "%PROC%"
if errorlevel 1 exit /b 1
call :Log "  - 正在请求结束 %PROC% 及其子进程（PID 快照：%TREE_FILE%）..."
call :RunLogged taskkill /im "%PROC%" /t
set "KILL_RC=%ERRORLEVEL%"
if not "%KILL_RC%"=="0" call :Log "  - 结束命令返回 %KILL_RC%，以进程树实际复检结果为准（退出竞态可返回 128）。"

call :WaitProcess "%PROC%" 5
set "WAIT_RC=%ERRORLEVEL%"
if "%WAIT_RC%"=="0" call :WaitProcessTree 5
if "%WAIT_RC%"=="0" set "WAIT_RC=%ERRORLEVEL%"
if "%WAIT_RC%"=="0" (
    del /f /q "%TREE_FILE%" >nul 2>&1
    call :Log "  - %PROC% 及其进程树已退出"
    exit /b 0
)
if "%WAIT_RC%"=="2" (
    call :Log "  - [错误] 等待 %PROC% 退出时查询失败，立即中止。"
    exit /b 1
)

call :Log "  - %PROC% 或其子进程在 5 秒限时轮询后仍存活，执行强制树终止..."
call :RunLogged taskkill /f /im "%PROC%" /t
set "KILL_RC=%ERRORLEVEL%"
if not "%KILL_RC%"=="0" call :Log "  - 强制结束命令返回 %KILL_RC%，以进程树实际复检结果为准（退出竞态可返回 128）。"

call :WaitProcess "%PROC%" 10
set "WAIT_RC=%ERRORLEVEL%"
if "%WAIT_RC%"=="0" call :WaitProcessTree 10
if "%WAIT_RC%"=="0" set "WAIT_RC=%ERRORLEVEL%"
if "%WAIT_RC%"=="0" (
    del /f /q "%TREE_FILE%" >nul 2>&1
    call :Log "  - %PROC% 及其进程树已强制退出"
    exit /b 0
)
if "%WAIT_RC%"=="2" (
    call :Log "  - [错误] 强制结束后查询进程树失败，立即中止。"
) else (
    call :Log "  - [错误] %PROC% 强制结束后，主进程或快照中的子进程仍存活。"
    call :Log "  - [错误] 保留 PID 清单供排查：%TREE_FILE%"
)
exit /b 1

:WaitProcess
rem %~2 为轮询秒数；查询失败返回 2，不能误判为已退出。
set "WP_INDEX=0"
:WaitProcessLoop
call :IsRunning "%~1"
set "WP_RC=%ERRORLEVEL%"
if "%WP_RC%"=="1" exit /b 0
if "%WP_RC%"=="2" exit /b 2
set /a "WP_INDEX+=1" >nul
if %WP_INDEX% LSS %~2 (
    ping -n 2 127.0.0.1 >nul
    goto :WaitProcessLoop
)
exit /b 1

:EnsureNoProcesses
set "ENSURE_FAIL="
for %%P in ("LuckyPicker.exe" "ClassIsland.Desktop.exe" "ClassIsland.exe") do (
    call :IsRunning "%%~P"
    if errorlevel 2 (
        call :Log "  - [错误] 查询目标进程失败：%%~P"
        set "ENSURE_FAIL=1"
    ) else if not errorlevel 1 (
        call :Log "  - [错误] 目标进程仍存在：%%~P"
        set "ENSURE_FAIL=1"
    )
)
if defined ENSURE_FAIL (
    call :Log "  - [错误] 进程复检未通过（存在残留或查询失败），禁止 robocopy 和新实例启动。"
    exit /b 1
)
call :Log "  - 复检通过：LuckyPicker.exe、ClassIsland.Desktop.exe、ClassIsland.exe 均不存在，且查询正常。"
exit /b 0

:WaitStarted
rem ClassIsland.exe 只是启动器，拉起 ClassIsland.Desktop.exe 后即退出；
rem 因此以 ClassIsland.Desktop.exe 存活作为启动成功的判据。
set "WS_INDEX=0"
:WaitStartedLoop
call :IsRunning "ClassIsland.Desktop.exe"
if errorlevel 2 exit /b 2
if not errorlevel 1 exit /b 0
set /a "WS_INDEX+=1" >nul
if %WS_INDEX% LSS 10 (
    ping -n 2 127.0.0.1 >nul
    goto :WaitStartedLoop
)
exit /b 1

:VerifyFinalState
if "%RESTART_CLASSISLAND%"=="1" (
    call :WaitStarted
    if errorlevel 1 (
        call :Log "  - [错误] ClassIsland 启动后 10 秒内未检测到 ClassIsland.Desktop.exe。"
        exit /b 1
    )
    call :Log "  - ClassIsland 启动状态复检通过。"
)
call :IsRunning "LuckyPicker.exe"
if errorlevel 1 (
    call :Log "  - LuckyPicker 已安装，当前未运行。"
) else (
    call :Log "  - LuckyPicker 已安装且正在运行。"
)
exit /b 0

:RunLogged
set "RL_START=%TIME%"
call :TimeToCs "%RL_START%"
set "RL_START_CS=%TIME_CS%"
>>"%LOG%" echo [%DATE% %TIME%] [RUN] %*
call %* >>"%LOG%" 2>&1
set "RL_RC=%ERRORLEVEL%"
set "RL_END=%TIME%"
call :TimeToCs "%RL_END%"
set /a "RL_ELAPSED=TIME_CS-RL_START_CS"
if %RL_ELAPSED% LSS 0 set /a "RL_ELAPSED+=86400000"
>>"%LOG%" echo [%DATE% %TIME%] [END] 退出码=%RL_RC% 耗时=%RL_ELAPSED% 毫秒
call :Log "  - 命令退出码=%RL_RC%，耗时=%RL_ELAPSED% 毫秒"
exit /b %RL_RC%

:TimeToCs
set "TT=%~1"
set "TT=%TT: =%"
for /f "tokens=1-4 delims=:." %%A in ("%TT%") do set /a "TIME_CS=1000*((1%%A-100)*3600+(1%%B-100)*60+(1%%C-100))+(1%%D-100)"
exit /b 0

:CheckLpVer
if not defined LP_VER (
    call :Log "  - [错误] 未读取到摇人器 DisplayVersion，注册表项可能缺失。"
    set "LP_FAIL=1"
    exit /b 0
)
if /i not "%LP_VER%"=="1.2.4+26" (
    call :Log "  - [错误] 摇人器版本校验失败：要求 1.2.4+26，实际 [%LP_VER%]。"
    set "LP_FAIL=1"
) else (
    call :Log "  - 摇人器版本校验通过：%LP_VER%"
)
exit /b 0
