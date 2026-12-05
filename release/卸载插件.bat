@echo off
chcp 936 >nul
setlocal
title convenient工具箱 - 卸载插件

rem ============================================================
rem  卸载插件.bat
rem
rem  作用：把插件从 Windows 注册表里「注销」，让 SolidWorks 不再加载它。
rem        只动注册表，不删除任何文件（dll 还在，以后想用重新注册即可）。
rem
rem  用法：右键 → 以管理员身份运行（必须管理员）
rem
rem  什么时候用：
rem    · 换新版本之前想彻底清干净
rem    · 插件报「加载失败」想重装
rem    · 不想用了，要从 SolidWorks 插件列表里彻底消失
rem ============================================================

cd /d "%~dp0"

echo ==========================================================
echo    convenient工具箱 —— 插件卸载
echo ==========================================================
echo.

rem 插件入口类的 GUID。卸载时要用它去删注册表两条记录。
rem 这个值必须和 Addin\SwAddin.cs 里的 [Guid("...")] 完全一致，改代码后这里也要改。
set "ADDIN_GUID={8B7E4C2A-9F31-4D6A-B5C8-3E1D7A2F6C94}"

rem ---------- 检查：管理员 ----------
net session >nul 2>&1
if errorlevel 1 (
    echo [失败] 当前不是管理员权限，无法改注册表。
    echo        请关闭本窗口，在「卸载插件.bat」上点右键 →「以管理员身份运行」。
    echo.
    pause
    exit /b 1
)

rem ---------- 检查：SolidWorks 必须已关闭 ----------
rem 【为什么必须关】插件 DLL 被 SolidWorks 加载后就被进程锁住，
rem RegAsm /unregister 会被拒绝；更麻烦的是"看起来成功了"但注册表没清干净，
rem 于是 SolidWorks 下次启动还会去加载一个已经不存在的插件、每次报错。
rem
rem 【为什么直接问"要不要强制关闭"】
rem 旧版问"已经关闭了吗，继续"，用户答"继续"之后照样失败 —— 那句话只是在推责任。
rem 现在给两个明确的出口：选 Y 由这里关掉（不保存），选 N 直接退出。
rem
rem 【为什么用 goto 摊平】括号块里不能有 :label + goto（cmd 会把整块一次性解析），
rem 强杀之后要轮询等进程消失，必须写在顶层。
set "SW_RUNNING=0"
"%SystemRoot%\System32\tasklist.exe" /fi "imagename eq SLDWORKS.exe" /nh 2>nul | "%SystemRoot%\System32\findstr.exe" /i "SLDWORKS" >nul && set "SW_RUNNING=1"
if "%SW_RUNNING%"=="0" goto sw_ready

echo [注意] 检测到 SolidWorks 正在运行，插件仍被它加载着。
echo.
echo        卸载（注销）需要先关掉 SolidWorks。本程序可以强制关闭它，
echo        但这样**不会保存任何文件** —— 没存的修改会直接丢失。
echo.
echo        建议：先切到 SolidWorks 自己保存好，回来选 N；
echo              确认没有要保存的内容，选 Y 由这里直接关掉。
echo.
choice /c YN /m "是否强制关闭 SolidWorks 全部进程并继续卸载"
if errorlevel 2 (
    echo.
    echo 已退出：没有关闭 SolidWorks，也没有改动任何注册表记录。
    echo 请自己保存并完全退出 SolidWorks 后，重新运行本文件。
    echo.
    pause
    exit /b 1
)

echo.
echo 正在关闭 SolidWorks...
"%SystemRoot%\System32\taskkill.exe" /f /t /im SLDWORKS.exe >nul 2>&1

rem 强杀是异步的：命令返回时进程往往还没退干净，立刻注销会撞上文件锁。
rem 每 1 秒查一次，最多等 10 秒。
set /a SW_WAIT=0
:wait_sw_gone
"%SystemRoot%\System32\tasklist.exe" /fi "imagename eq SLDWORKS.exe" /nh 2>nul | "%SystemRoot%\System32\findstr.exe" /i "SLDWORKS" >nul
if errorlevel 1 goto sw_is_gone
set /a SW_WAIT+=1
if %SW_WAIT% GEQ 10 goto sw_cannot_kill
"%SystemRoot%\System32\ping.exe" -n 2 127.0.0.1 >nul
goto wait_sw_gone

:sw_cannot_kill
echo.
echo [失败] 10 秒内没能关闭 SolidWorks，已停止，没有改动注册表。
echo        常见原因：没有管理员权限、被杀毒软件拦截、或 SolidWorks 正在弹窗等人点。
echo        请手动关闭 SolidWorks 后再运行本文件。
echo.
pause
exit /b 1

:sw_is_gone
echo        已关闭。

:sw_ready

set "REGASM=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe"
set "DLL=%~dp0ConvenientToolbox.dll"

echo.
if exist "%DLL%" (
    echo 正在注销：%DLL%
    "%REGASM%" "%DLL%" /unregister
    if errorlevel 1 (
        echo [提示] RegAsm 注销返回了错误码 %errorlevel%，继续清理注册表残留。
    )
) else (
    echo [提示] 本文件夹里没有 ConvenientToolbox.dll。
    echo        跳过 RegAsm 步骤，直接清理注册表残留。
)

rem ---------- 兜底：手动删掉两条注册表记录 ----------
rem 为什么还要手动删？dll 被删掉/移动过时，RegAsm 找不到文件就没法注销，
rem 但注册表里的记录还在，SolidWorks 启动时会一直报「找不到插件」。
echo.
echo 正在清理注册表残留...
reg delete "HKLM\SOFTWARE\SolidWorks\Addins\%ADDIN_GUID%" /f >nul 2>&1
reg delete "HKCU\Software\SolidWorks\AddInsStartup\%ADDIN_GUID%" /f >nul 2>&1

echo.
echo ==========================================================
echo    [完成] 插件已从注册表移除
echo ==========================================================
echo.
echo    说明：
echo    · dll 文件没有被删除，还在本文件夹里
echo    · 重新启动 SolidWorks，「工具」→「插件」列表里就没有它了
echo    · 以后想恢复：重新运行「注册插件.bat」即可
echo.
pause
endlocal
