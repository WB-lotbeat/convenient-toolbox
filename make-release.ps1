# ============================================================
#  convenient工具箱 —— 一键打发布包
# ------------------------------------------------------------
#  用法（任选一种）：
#    1. 在本文件夹空白处右键 →「在终端中打开」→ 输入
#         powershell -ExecutionPolicy Bypass -File .\make-release.ps1
#    2. 右键本文件 →「使用 PowerShell 运行」
#
#  它做的事：
#    ① 从 Core\AppVersion.cs 读出当前版本号（不用手填）
#    ② 三个地方交叉校验：AppVersion / AssemblyInfo / 编译出的 DLL
#    ③ 拷 5 个 dll + 3 个安装文件到临时目录（自动剔除 pdb、tlb）
#    ④ 压成 convenient-toolbox-v版本.zip（英文名、平铺结构）
#    ⑤ 打开压缩包核对内部结构，最后列出清单
#
#  任何一步不对就红字报错并停下 —— 宁可不出包，也不出错包。
# ============================================================

$ErrorActionPreference = "Stop"

# 出错时停一下，让人看清红字；在非交互环境（如被别的程序调用）下静默跳过
function Stop-Here { try { $null = Read-Host "按 Enter 键关闭" } catch { } }

# ---------- 0. 定位目录 ----------
$src = $PSScriptRoot
if ([string]::IsNullOrEmpty($src)) { $src = Split-Path -Parent $MyInvocation.MyCommand.Path }
$root     = Split-Path -Parent $src          # D:\SWAddin
$outDir   = Join-Path $root "发布"            # D:\SWAddin\发布
$binDir   = Join-Path $src  "bin\x64\Release"

Write-Host ""
Write-Host "===== convenient工具箱 打包 =====" -ForegroundColor Cyan
Write-Host "工程目录：$src"

# ---------- 1. 读版本号 ----------
$appVerFile = Join-Path $src "Core\AppVersion.cs"
if (-not (Test-Path $appVerFile)) { Write-Host "[错误] 找不到 $appVerFile" -ForegroundColor Red; Stop-Here; exit 1 }

$hits = Select-String -Path $appVerFile -Pattern 'Value\s*=\s*"([0-9]+(\.[0-9]+){1,3})"'
if ($hits.Count -ne 1) {
    Write-Host "[错误] AppVersion.cs 里匹配到 $($hits.Count) 个 Value = \"x.y.z\"，应该只有 1 个" -ForegroundColor Red
    Stop-Here; exit 1
}
$v = $hits.Matches[0].Groups[1].Value
Write-Host "代码版本：$v" -ForegroundColor Cyan

# ---------- 2. 交叉校验 ----------
# 2.1 AssemblyInfo
$asmFile = Join-Path $src "Properties\AssemblyInfo.cs"
$asmHit  = Select-String -Path $asmFile -Pattern 'AssemblyVersion\("([0-9\.]+)"\)'
$asmVer  = $asmHit.Matches[0].Groups[1].Value
Write-Host "AssemblyInfo：$asmVer"
if ($asmVer -ne "$v.0") {
    Write-Host "[错误] AssemblyInfo 是 $asmVer，应为 $v.0（和 AppVersion 对不上）" -ForegroundColor Red
    Stop-Here; exit 1
}

# 2.2 编译产物
$dll = Join-Path $binDir "ConvenientToolbox.dll"
if (-not (Test-Path $dll)) {
    Write-Host "[错误] 找不到 $dll —— 先在 VS 里选 Release + x64 生成一次" -ForegroundColor Red
    Stop-Here; exit 1
}
$dllVer = (Get-Item $dll).VersionInfo.FileVersion
Write-Host "编译产物：$dllVer   （$((Get-Item $dll).LastWriteTime)）"
if ($dllVer -ne "$v.0") {
    Write-Host "[错误] DLL 版本是 $dllVer，应为 $v.0" -ForegroundColor Red
    Write-Host "       说明改完版本号后没有「重新生成解决方案」。" -ForegroundColor Yellow
    Write-Host "       改代码版本号 → 改 AssemblyInfo → 重新生成，三步缺一不可。" -ForegroundColor Yellow
    Stop-Here; exit 1
}

# ---------- 3. 准备临时目录 ----------
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }
$stage = Join-Path $outDir "convenient-toolbox-v$v"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null

Copy-Item "$binDir\*.dll" $stage -Force
Copy-Item (Join-Path $src "release\*") $stage -Force

# 带界面的更新/卸载执行器（Runner\bin\UpdateRunner.exe）。
# 必须放进包：第一次更新时安装目录里还没有它，插件会直接从解压目录启动它。
$runner = Join-Path $src "Runner\bin\UpdateRunner.exe"
if (-not (Test-Path $runner)) {
    Write-Host "[错误] 找不到 $runner —— 先编译 Runner\UpdateRunner.csproj" -ForegroundColor Red
    Stop-Here; exit 1
}
Copy-Item $runner (Join-Path $stage "UpdateRunner.exe") -Force
Copy-Item $runner (Join-Path $stage "卸载插件.exe") -Force

# 双保险：万一混进 pdb/tlb 就删掉。只删"确实存在"的，
# 不对不存在的路径调用 Remove-Item（有的安全策略会因此直接报错）
$junk = @("ConvenientToolbox.pdb", "ConvenientToolbox.tlb") |
        ForEach-Object { Join-Path $stage $_ } |
        Where-Object { Test-Path $_ }
if ($junk) { Remove-Item $junk -Force }

# ---------- 4. 必备文件检查 ----------
$must = @(
    "ConvenientToolbox.dll",
    "SolidWorks.Interop.sldworks.dll",
    "SolidWorks.Interop.swconst.dll",
    "SolidWorks.Interop.swpublished.dll",
    "solidworkstools.dll",
    "UpdateRunner.exe",
    "卸载插件.exe",
    "注册插件.bat",
    "卸载插件.bat",
    "安装说明.txt"
)
$missing = @()
foreach ($f in $must) { if (-not (Test-Path (Join-Path $stage $f))) { $missing += $f } }
if ($missing.Count -gt 0) {
    Write-Host "[错误] 包里缺少这些文件：" -ForegroundColor Red
    $missing | ForEach-Object { Write-Host "       - $_" -ForegroundColor Red }
    Stop-Here; exit 1
}

# ---------- 5. 压包 ----------
$zip = Join-Path $outDir "convenient-toolbox-v$v.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path "$stage\*" -DestinationPath $zip -Force

# ---------- 6. 核对 zip 内部结构 ----------
Add-Type -AssemblyName System.IO.Compression.FileSystem
$entries = [System.IO.Compression.ZipFile]::OpenRead($zip).Entries
$nested  = $entries | Where-Object { $_.FullName -like "*/*" -and $_.FullName -notlike "*/*/*" }
if ($nested) {
    Write-Host "[警告] 压缩包里出现了子目录，可能是文件夹套文件夹：" -ForegroundColor Yellow
    $nested | ForEach-Object { Write-Host "       $($_.FullName)" -ForegroundColor Yellow }
}

# ---------- 7. 完成 ----------
$sizeMB = [math]::Round((Get-Item $zip).Length / 1MB, 2)
Write-Host ""
Write-Host "===== 打包完成 =====" -ForegroundColor Green
Write-Host "文件：$zip  ($sizeMB MB)" -ForegroundColor Green
Write-Host ""
Write-Host "包内 $($entries.Count) 个文件：" -ForegroundColor Cyan
Get-ChildItem $stage | Sort-Object Name | ForEach-Object {
    Write-Host ("  {0,-38} {1,8:N0} 字节" -f $_.Name, $_.Length)
}
Write-Host ""
Write-Host "接下来：" -ForegroundColor Cyan
Write-Host "  1) git add . && git commit -m ""feat: v$v ..."" && git push"
Write-Host "  2) git tag v$v && git push origin v$v"
Write-Host "  3) 浏览器打开 Releases → Draft a new release → 选 tag v$v"
Write-Host "  4) 把这个 zip 拖进 Attach binaries → 不要勾 pre-release → Publish"
Write-Host ""
Stop-Here
