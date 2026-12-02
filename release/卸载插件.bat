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
set "SW_RUNNING=0"
"%SystemRoot%\System32\tasklist.exe" /fi "imagename eq SLDWORKS.exe" /nh 2>nul | "%SystemRoot%\System32\findstr.exe" /i "SLDWORKS" >nul && set "SW_RUNNING=1"
if "%SW_RUNNING%"=="1" (
    echo [注意] 检测到 SolidWorks 正在运行。
    echo        请先完全退出 SolidWorks，否则注销可能失败。
    echo.
    choice /c YN /m "已经关闭了吗，继续"
    if errorlevel 2 (
        echo 已取消。请关闭 SolidWorks 后重跑。
        pause
        exit /b 1
    )
)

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
