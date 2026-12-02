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
rem DLL 被 SolidWorks 占用时，注册会报「拒绝访问」或「文件被占用」
set "SW_RUNNING=0"
"%SystemRoot%\System32\tasklist.exe" /fi "imagename eq SLDWORKS.exe" /nh 2>nul | "%SystemRoot%\System32\findstr.exe" /i "SLDWORKS" >nul && set "SW_RUNNING=1"
if "%SW_RUNNING%"=="1" (
    echo [注意] 检测到 SolidWorks 正在运行。
    echo        注册会替换 DLL 的登记信息，运行中的 SolidWorks 可能锁住文件导致失败。
    echo        建议先完全退出 SolidWorks（不是最小化），再运行本文件。
    echo.
    choice /c YN /m "仍然继续注册吗"
    if errorlevel 2 (
        echo 已取消。
        pause
        exit /b 1
    )
)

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
