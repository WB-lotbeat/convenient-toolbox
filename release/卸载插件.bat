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

rem 【第一手：不带 /t，只杀主进程】
rem 为什么先把 /t 去掉：/t 会把 SolidWorks 那一整棵子进程树都带上，其中有些
rem 子进程（许可服务、后台加载器之类）比主进程更难结束；只要在某个子进程上被拒，
rem 整条命令就跟着报失败，看上去像"主进程也杀不掉"。
"%SystemRoot%\System32\taskkill.exe" /f /im SLDWORKS.exe

call :wait_sw 2
if "%SW_RUNNING%"=="0" goto sw_is_gone

rem 【第二手：连子进程树一起】主进程还活着，再来一次带 /t 的
"%SystemRoot%\System32\taskkill.exe" /f /t /im SLDWORKS.exe

call :wait_sw 3
if "%SW_RUNNING%"=="0" goto sw_is_gone

rem 【第三手：WMI】taskkill 被安全软件拦掉时，WMI 的 terminate 走另一条调用路径
echo 还开着，换一种方式再试一次...
"%SystemRoot%\System32\wbem\wmic.exe" process where "name='SLDWORKS.exe'" call terminate >nul 2>&1

call :wait_sw 5
if "%SW_RUNNING%"=="0" goto sw_is_gone

rem 【第四手：不再死磕，直接往下走】
rem 这一版之前三次关不掉就 exit，用户只能关窗口重来。但实践里遇到的情况是：
rem 进程其实早就退出了，只剩下一个"空壳"（进程对象还被别的句柄占着），
rem 这种对象没有可终止的东西，taskkill 无论重试多少次都只会回「拒绝访问」。
rem 而且它也不再锁着插件文件 —— regasm 照样能读、能注册表，没理由卡住。
echo.
echo [说明] 三次都没关掉，但这多半不是权限问题。
echo.
echo        去任务管理器看一眼：如果那些 SLDWORKS.exe 的「内存」只有几十 KB
echo        （正常运行时是几百 MB），说明它们已经退出，只剩下一个空壳 ——
echo        进程对象还被别的句柄占着，Windows 已经没有东西可以终止，
echo        所以永远回「拒绝访问」。这种空壳也不会再锁着插件文件。
echo.
echo        所以接下来直接继续注销，它能成功就不用管这些空壳。
echo        如果后一步报「拒绝访问」或「文件被占用」，请重启电脑后再运行一次 ——
echo        那是清掉空壳进程唯一可靠的办法。
echo.
pause
goto sw_ready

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
exit /b 0

rem ============================================================
rem  子过程：等 SolidWorks 真的退出
rem
rem  %1 = 最多等几秒。每 1 秒查一次，提前消失就立刻返回。
rem  必须放在文件最末尾，并且主流程用 exit /b 0 收尾 ——
rem  否则执行到 pause 之后会直接掉进来，把整段再跑一遍。
rem ============================================================
:wait_sw
set /a WAIT_N=0
:wait_sw_loop
"%SystemRoot%\System32\tasklist.exe" /fi "imagename eq SLDWORKS.exe" /nh 2>nul | "%SystemRoot%\System32\findstr.exe" /i "SLDWORKS" >nul
if errorlevel 1 goto wait_sw_ok
set /a WAIT_N+=1
if %WAIT_N% GEQ %1 goto wait_sw_fail
"%SystemRoot%\System32\ping.exe" -n 2 127.0.0.1 >nul
goto wait_sw_loop

:wait_sw_ok
set "SW_RUNNING=0"
exit /b 0

:wait_sw_fail
set "SW_RUNNING=1"
exit /b 1
