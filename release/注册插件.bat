@echo off
chcp 936 >nul
setlocal
title convenient工具箱 - 注册插件

rem ============================================================
rem  注册插件.bat
rem
rem  作用：把这个文件夹里的 ConvenientToolbox.dll 登记到 Windows 注册表，
rem        让 SolidWorks 启动时能「找到」并「加载」这个插件。
rem
rem  用法：右键本文件 → 以管理员身份运行（必须管理员，否则写注册表被拒）
rem
rem  原理：调用 .NET 自带的 RegAsm.exe。插件代码里写了 [ComRegisterFunction]，
rem        RegAsm 一执行，它会自动补上 SolidWorks 需要的两条注册表记录：
rem          HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\Addins\{GUID}
rem          HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{GUID}
rem        所以不需要手动导入 .reg 文件。
rem ============================================================

cd /d "%~dp0"

rem 插件入口类的 GUID，必须和 Addin\SwAddin.cs 里的 [Guid("...")] 一致
set "ADDIN_GUID={8B7E4C2A-9F31-4D6A-B5C8-3E1D7A2F6C94}"

echo ==========================================================
echo    convenient工具箱 —— 插件注册
echo ==========================================================
echo.

rem ---------- 检查 1：是不是管理员 ----------
rem net session 命令只有管理员能执行成功，用它当"权限探针"最省事
rem 两个探针：net session 需要 Server 服务在跑；fltmc 是备用，两个都不行才算没权限
set "IS_ADMIN=0"
net session >nul 2>&1 && set "IS_ADMIN=1"
if "%IS_ADMIN%"=="0" (
    fltmc >nul 2>&1 && set "IS_ADMIN=1"
)
if "%IS_ADMIN%"=="0" (
    echo [失败] 当前不是管理员权限，无法写注册表。
    echo.
    echo        请这样做：
    echo        1. 关闭本窗口
    echo        2. 在「注册插件.bat」上点右键
    echo        3. 选「以管理员身份运行」
    echo        4. 弹窗点「是」
    echo.
    pause
    exit /b 1
)

rem ---------- 检查 2：DLL 在不在 ----------
if not exist "%~dp0ConvenientToolbox.dll" (
    echo [失败] 本文件夹里找不到 ConvenientToolbox.dll
    echo.
    echo        请确认：本 bat 必须和 ConvenientToolbox.dll 放在同一个文件夹里。
    echo        当前文件夹：%~dp0
    echo.
    pause
    exit /b 1
)

rem ---------- 检查 3：找 64 位 RegAsm ----------
rem 插件是 x64 的，必须用 Framework64 里的 RegAsm。
rem 用 32 位那个会注册到 WOW6432Node，SolidWorks（64 位）照样找不到插件。
set "REGASM=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\RegAsm.exe"
if not exist "%REGASM%" (
    echo [失败] 找不到 RegAsm.exe：
    echo        %REGASM%
    echo.
    echo        说明本机没装 .NET Framework 4.x。
    echo        解决：去微软官网下载「.NET Framework 4.8 运行时」装上，再重跑本文件。
    echo.
    pause
    exit /b 1
)

rem ---------- 检查 4：SolidWorks 必须已关闭 ----------
rem 【为什么必须关】DLL 一旦被 SolidWorks 通过 COM 加载，就被它的进程锁住了：
rem RegAsm 写注册表会被拒绝，或者写进去了但 SolidWorks 还用着内存里的旧记录。
rem
rem 【为什么直接问"要不要强制关闭"，而不是"你自己关好了吗"】
rem 旧版问的是"仍然继续注册吗"，用户答"继续"之后脚本照跑 —— 可 DLL 其实还锁着，
rem 于是照样失败，白跑一遍。与其让人猜，不如把代价摆明，给两个清楚的出口：
rem   · 选 Y：这里替他关掉（不保存，没存的修改会丢），然后继续注册；
rem   · 选 N：直接退出，什么都不动，他自己去保存、关闭、重跑。
rem
rem 【为什么用 goto 而不是把整段包在 if (...) 里】
rem 强杀之后要轮询等进程消失，中间有标签。cmd 在解析括号块时会整体读入，
rem 块内的 :label + goto 行为是不可靠的（容易整段被跳过或重复执行），
rem 所以这段必须摊平在顶层写。
set "SW_RUNNING=0"
"%SystemRoot%\System32\tasklist.exe" /fi "imagename eq SLDWORKS.exe" /nh 2>nul | "%SystemRoot%\System32\findstr.exe" /i "SLDWORKS" >nul && set "SW_RUNNING=1"
if "%SW_RUNNING%"=="0" goto sw_ready

echo [注意] 检测到 SolidWorks 正在运行，插件文件正被它占用。
echo.
echo        继续注册需要先关掉 SolidWorks。本程序可以强制关闭它，
echo        但这样**不会保存任何文件** —— 没存的修改会直接丢失。
echo.
echo        建议：先切到 SolidWorks 自己保存好，回来选 N；
echo              确认没有要保存的内容，选 Y 由这里直接关掉。
echo.
choice /c YN /m "是否强制关闭 SolidWorks 全部进程并继续注册"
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

rem 【为什么不吞输出】上一版这里写的是 taskkill ... ^>nul 2^>^&1，
rem 结果界面只剩"没能关闭"，Windows 到底说了什么全被丢进 nul 了，无从排查。
rem 现在让它把话说完：成功会打印"成功: 已终止进程"，失败会打印"拒绝访问"之类的原文。
"%SystemRoot%\System32\taskkill.exe" /f /t /im SLDWORKS.exe

rem 先给它 3 秒自己退：大装配体关闭时要写盘，立刻去查会觉得它没动。
call :wait_sw 3
if "%SW_RUNNING%"=="0" goto sw_is_gone

rem 【第二手：WMI】taskkill 被杀软拦掉、或提示"拒绝访问"时，
rem WMI 的 terminate 走的是另一条调用路径，两个都试过才算试过。
echo 还开着，换一种方式再试一次...
"%SystemRoot%\System32\wbem\wmic.exe" process where "name='SLDWORKS.exe'" call terminate >nul 2>&1

call :wait_sw 8
if "%SW_RUNNING%"=="0" goto sw_is_gone

echo.
echo [失败] 自动关闭没能成功，Windows 拒绝了结束进程的请求。
echo        常见原因：
echo          1. 安全软件（360 / 火绒 / 公司 EDR）拦截了结束进程的操作
echo          2. 组策略禁止了 taskkill / WMI 终止进程
echo          3. SolidWorks 是以更高权限启动的，当前窗口的权限不够
echo.
echo 请手动关掉它，再回到这个窗口按任意键继续：
echo        Ctrl+Shift+Esc 打开任务管理器 -^> 详细信息 -^> 找到 SLDWORKS.exe
echo        右键 -^> 结束任务（有几个结束几个）
echo.
echo 不想继续的话，直接关掉本窗口即可 —— 什么都还没改。
echo.
pause

rem 用户说他关掉了，再确认一次。他没关也没关系：regasm 会失败并给出原因，
rem 但至少不会留下"以为注册了其实没有"的假象。
"%SystemRoot%\System32\tasklist.exe" /fi "imagename eq SLDWORKS.exe" /nh 2>nul | "%SystemRoot%\System32\findstr.exe" /i "SLDWORKS" >nul
if not errorlevel 1 (
    echo.
    echo [停止] SolidWorks 仍在运行。继续下去只会得到「拒绝访问」，
    echo        所以到此为止，注册表一个字节都没动。
    echo.
    pause
    exit /b 1
)

:sw_is_gone
echo        已关闭。

:sw_ready

echo.
echo 正在注册：%~dp0ConvenientToolbox.dll
echo.

"%REGASM%" "%~dp0ConvenientToolbox.dll" /codebase /tlb
if errorlevel 1 (
    echo.
    echo [失败] 注册没有成功，错误码：%errorlevel%
    echo.
    echo        常见原因和解决：
    echo        1. SolidWorks 还开着       - 完全退出 SolidWorks 后重试
    echo        2. 没以管理员身份运行      - 右键「以管理员身份运行」
    echo        3. 被杀毒软件拦截          - 暂时关闭 360/火绒，或加入白名单
    echo        4. 文件路径含特殊字符      - 换到 D:\SWAddin\ 这类纯英文路径重试
    echo        5. .NET Framework 缺失     - 安装 .NET Framework 4.8
    echo.
    pause
    exit /b 1
)

echo.
echo ==========================================================
echo    [成功] 插件已注册
echo ==========================================================
echo.

rem ---------- 验证：注册表里真有这条记录吗 ----------
rem RegAsm 返回 0 不等于 SolidWorks 一定能看到插件：写 HKLM 失败会被插件里的
rem [ComRegisterFunction] 吞掉。所以再查一次注册表，查得到才算真的成。
reg query "HKLM\SOFTWARE\SolidWorks\Addins\%ADDIN_GUID%" >nul 2>&1
if errorlevel 1 (
    echo [警告] 注册表里没查到插件记录，SolidWorks 的插件列表里可能看不到它。
    echo        请确认是以管理员身份运行；仍不行就把本窗口截图发给开发者。
    echo.
    pause
    exit /b 1
)
echo    注册表记录已确认：HKLM\SOFTWARE\SolidWorks\Addins\%ADDIN_GUID%
echo.
echo    接下来这样做：
echo    1. 启动 SolidWorks
echo    2. 顶部菜单「工具」→「插件」
echo    3. 在列表里找到「convenient工具箱」，把「活动插件」和「启动」两列都打勾
echo    4. 点「确定」
echo    5. SolidWorks 顶部多出一个「convenient工具箱」选项卡
echo.
echo    如果第 3 步列表里没有它，看旁边的「安装说明.txt」。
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
