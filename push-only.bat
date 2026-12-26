@echo off
chcp 65001 >nul
set "_SELF=%~f0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "$m='__PS__';$c=[IO.File]::ReadAllText($env:_SELF);& ([ScriptBlock]::Create($c.Substring($c.LastIndexOf($m)+$m.Length)))"
exit /b %errorlevel%

__PS__
[Console]::OutputEncoding = [Text.Encoding]::UTF8

# --- API Key 只从环境变量读取，不要写进本文件（会随提交推到远端）---
#   设置一次即可（设完重新打开窗口）：
#   setx PF_NUGET_API_KEY  "私服 Key"
$API_KEY    = $env:PF_NUGET_API_KEY
$PUSH_URL   = "https://nuget.powerfocus.com.cn:8443/api/v2/package"

# --- 查询已发布版本用的服务索引 ---
$INDEX_URL  = "https://nuget.powerfocus.com.cn:8443/v3/index.json"

if ([string]::IsNullOrWhiteSpace($API_KEY)) {
    Write-Host "[错误] 未设置环境变量 PF_NUGET_API_KEY，无法推送到 PowerFocus 私服。" -ForegroundColor Red
    Write-Host "       请运行 setx PF_NUGET_API_KEY ""你的 Key""，然后重新打开窗口再试。" -ForegroundColor Red
    Read-Host "按回车键退出"; exit 1
}

$SCRIPT_DIR = Split-Path $env:_SELF
$NUPKG_DIR  = Join-Path $SCRIPT_DIR "nupkg"

# --- 缺失时自动生成 nuget.config ---
$nugetConfig = Join-Path $SCRIPT_DIR "nuget.config"
if (-not (Test-Path $nugetConfig)) {
    $xml = @'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3" />
    <add key="PowerFocus_NuGet" value="https://nuget.powerfocus.com.cn:8443/v3/index.json" />
  </packageSources>
  <packageRestore>
    <add key="enabled" value="True" />
    <add key="automatic" value="False" />
  </packageRestore>
</configuration>
'@
    [IO.File]::WriteAllText($nugetConfig, $xml, [Text.Encoding]::UTF8)
    Write-Host "[配置] 已自动生成 nuget.config：$nugetConfig" -ForegroundColor Yellow
} else {
    Write-Host "[配置] nuget.config 已存在" -ForegroundColor DarkGray
}

function Format-Size($b) {
    if ($b -ge 1MB) { return "{0:F2} MB  ({1:F0} KB)" -f ($b/1MB),($b/1KB) }
    return "{0:F1} KB" -f ($b/1KB)
}
function Format-Speed($bps) {
    if ($bps -ge 1MB) { return "{0:F2} MB/s  ({1:F0} KB/s)" -f ($bps/1MB),($bps/1KB) }
    return "{0:F0} KB/s" -f ($bps/1KB)
}

# 安全落笔：目标行钳制在缓冲区范围内，杜绝 SetCursorPosition 越界异常
function Set-Cursor([int]$x, [int]$y) {
    $maxY = [Console]::BufferHeight - 1
    if ($y -gt $maxY) { $y = $maxY }
    if ($y -lt 0)     { $y = 0 }
    [Console]::SetCursorPosition($x, $y)
}

# 整行输出：按显示宽度截断（中文/全角按 2 列计）并右补空格到窗口宽度以内，
# 保证每次调用恰好占一行——不折行、不留残影，重绘区行数才不会错位
function Write-Line([string]$text, [string]$color = "Gray") {
    $max = [Console]::WindowWidth - 1
    $sb  = New-Object Text.StringBuilder
    $w   = 0
    foreach ($ch in $text.ToCharArray()) {
        $cw = 1
        if ([int]$ch -gt 0x2E7F) { $cw = 2 }
        if ($w + $cw -gt $max) { break }
        [void]$sb.Append($ch)
        $w += $cw
    }
    [void]$sb.Append(' ' * ($max - $w))
    Write-Host $sb.ToString() -ForegroundColor $color
}

Write-Host "========================================================"
Write-Host "  PF.AutoFramework NuGet 包推送工具  (PowerFocus)"
Write-Host "========================================================"
Write-Host ""

$vpnOk = [bool](Test-Connection -ComputerName "10.0.0.1" -Count 1 -Quiet -ErrorAction SilentlyContinue)
# --resolve 的端口必须与 URL 端口一致；本机设了代理时 --resolve 会被绕过，所以 VPN 模式同时 --noproxy
$resolveArg = if ($vpnOk) { '--noproxy "*" --resolve "nuget.powerfocus.com.cn:8443:10.0.0.1"' } else { "" }
if ($vpnOk) {
    Write-Host "[VPN]  WireGuard 已连接 —— 私服通过内网隧道推送" -ForegroundColor Green
} else {
    Write-Host "[直连] 未检测到 VPN —— 通过公网线路推送" -ForegroundColor Yellow
}

# --- 推送目标：框架包只发私服 ---
$targets = @(
    [pscustomobject]@{ Name = "PowerFocus"; Url = $PUSH_URL; ApiKey = $API_KEY; ResolveArg = $resolveArg; IndexUrl = $INDEX_URL }
)
Write-Host "推送目标: $($targets.Name -join ', ')"
Write-Host ""

# ================================================================
#  解析本地包的 Id / Version（读 nupkg 内部 .nuspec，不猜文件名）
# ================================================================
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Get-NupkgIdVersion([string]$path) {
    try {
        $zip = [System.IO.Compression.ZipFile]::OpenRead($path)
        try {
            $entry = $zip.Entries | Where-Object { $_.FullName -match '\.nuspec$' } | Select-Object -First 1
            if (-not $entry) { return $null }
            $sr = New-Object IO.StreamReader($entry.Open())
            try { $text = $sr.ReadToEnd() } finally { $sr.Close() }
            [xml]$xmlDoc = $text
            [pscustomobject]@{ Id = $xmlDoc.package.metadata.id; Version = $xmlDoc.package.metadata.version }
        } finally { $zip.Dispose() }
    } catch { return $null }
}

# 同一行原地刷新的进度：列出还没完成的，超出窗口宽度的部分截掉
function Write-Status([string]$text) {
    $max = 100
    try { if ([Console]::WindowWidth -gt 20) { $max = [Console]::WindowWidth - 1 } } catch { }
    $sb = New-Object Text.StringBuilder
    $w  = 0
    foreach ($ch in $text.ToCharArray()) {
        $cw = 1
        if ([int]$ch -gt 0x2E7F) { $cw = 2 }
        if ($w + $cw -gt $max) { break }
        [void]$sb.Append($ch)
        $w += $cw
    }
    Write-Host ("`r" + $sb.ToString() + (' ' * ($max - $w)) + "`r") -NoNewline -ForegroundColor DarkGray
}

function Start-Curl([string]$arguments) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName               = "curl.exe"
    $psi.Arguments              = $arguments
    $psi.UseShellExecute        = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError  = $true
    $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
    $proc = [System.Diagnostics.Process]::Start($psi)
    # 启动后马上开始读两个输出：等进程结束再读的话，返回内容一长缓冲区写满，curl 会一直卡着不退出
    $proc | Add-Member -NotePropertyName OutTask -NotePropertyValue $proc.StandardOutput.ReadToEndAsync()
    $proc | Add-Member -NotePropertyName ErrTask -NotePropertyValue $proc.StandardError.ReadToEndAsync()
    return $proc
}

# 等一批 curl 完成：完成一个就调一次 $onDone（参数：任务、第几个），底部一行实时列出还没完成的
function Wait-Jobs($jobs, [string]$title, [scriptblock]$onDone) {
    $jobs    = @($jobs)
    $pending = $jobs
    $n = 0
    while ($pending.Count -gt 0) {
        $finished = @($pending | Where-Object { $_.Process.HasExited })
        if ($finished.Count -gt 0) {
            Write-Status ""
            foreach ($j in $finished) { $n++; & $onDone $j $n }
            $pending = @($pending | Where-Object { $finished -notcontains $_ })
        }
        if ($pending.Count -gt 0) {
            Write-Status "  $title $n/$($jobs.Count)，还没好：$(($pending | ForEach-Object { $_.Label }) -join '、')"
            Start-Sleep -Milliseconds 150
        }
    }
    Write-Status ""
}

# ================================================================
#  扫描 nupkg 目录并查询各个源上的已有版本（NuGet v3 flat container），
#  走 curl.exe，与推送用同一条线路。菜单 [0] 会重新执行一遍
# ================================================================
function Get-PackageInfo {
    $packages = @(Get-ChildItem -Path $NUPKG_DIR -Filter "*.nupkg" -ErrorAction SilentlyContinue | Sort-Object Name)
    if ($packages.Count -eq 0) {
        Write-Host "[错误] 目录下没有找到任何 .nupkg 包：$NUPKG_DIR" -ForegroundColor Red
        Write-Host "       请先运行 publish-only.bat 完成编译打包。" -ForegroundColor Red
        [void](Read-Host "按回车键退出"); exit 1
    }

    # State：每个目标各记一项 —— missing（没有这个版本）/ exists（已存在）/ unknown（查不到）
    $pkgInfo = @(foreach ($pkg in $packages) {
        $info = Get-NupkgIdVersion $pkg.FullName
        [pscustomobject]@{
            Name         = $pkg.Name
            FullName     = $pkg.FullName
            Length       = $pkg.Length
            Id           = $(if ($info) { $info.Id } else { $null })
            Version      = $(if ($info) { $info.Version } else { "" })
            State        = @{}
            Latest       = @{}
            RemoteStatus = ""
            NeedsPush    = $false
            IsOld        = $false
        }
    })

    # nupkg 目录里同一个包有几个版本时，只有最新的参与自动推送和预选；旧版本要推请手动勾选
    foreach ($g in ($pkgInfo | Where-Object { $_.Id } | Group-Object Id | Where-Object { $_.Count -gt 1 })) {
        $g.Group | Sort-Object -Descending `
            @{ Expression = { $v = $null; [void][version]::TryParse(($_.Version -replace '[-+].*$', ''), [ref]$v); $v } },
            @{ Expression = { $_.Version -notmatch '-' } },
            @{ Expression = { $_.Version } } | Select-Object -Skip 1 | ForEach-Object { $_.IsOld = $true }
    }

    Write-Host "[检测] 正在查询已发布的版本（$($pkgInfo.Count) 个包）..." -ForegroundColor Cyan
    # 私服线路偶尔握手失败或超时：没查到的自动再查，最多补查两轮，查到的不重复查
    $maxRound = 3
    for ($round = 1; $round -le $maxRound; $round++) {
        $verJobs = @(foreach ($target in $targets) {
            $todo = @($pkgInfo | Where-Object { $_.Id -and (-not $_.State[$target.Name] -or $_.State[$target.Name] -eq "unknown") })
            if ($todo.Count -eq 0) { continue }
            if ($round -gt 1) { Write-Host "  $($target.Name) 还有 $($todo.Count) 个没查到，自动补查（第 $($round - 1) 次）..." -ForegroundColor Yellow }
            $baseUrl = $null
            $reason  = ""
            Write-Status "  正在连接 $($target.Name) ..."
            try {
                $proc = Start-Curl "$($target.ResolveArg) -s -S --fail --max-time 15 `"$($target.IndexUrl)`""
                $out  = $proc.OutTask.Result
                $proc.WaitForExit()
                $reason = $proc.ErrTask.Result.Trim()
                if ($proc.ExitCode -eq 0 -and $out) {
                    $res = ($out | ConvertFrom-Json).resources | Where-Object { $_.'@type' -eq 'PackageBaseAddress/3.0.0' } | Select-Object -First 1
                    if ($res) { $baseUrl = $res.'@id'.TrimEnd('/') }
                }
            } catch { $baseUrl = $null }
            Write-Status ""
            if (-not $baseUrl) {
                Write-Host "  [警告] 连不上 $($target.Name)。$reason" -ForegroundColor Yellow
                continue
            }
            foreach ($p in $todo) {
                $url = "$baseUrl/$($p.Id.ToLowerInvariant())/index.json"
                [pscustomobject]@{
                    Target = $target.Name; Pkg = $p; Label = "$($p.Id) $($p.Version)"; StartTime = [datetime]::UtcNow
                    Process = (Start-Curl "$($target.ResolveArg) -s -S -L --max-time 15 `"$url`" -w `"\n%{http_code}`"")
                }
            }
        })

        $total = $verJobs.Count
        Wait-Jobs $verJobs "正在检测" {
            param($j, $n)
            $lines = $j.Process.OutTask.Result.Trim().Split("`n")
            $code  = $lines[-1].Trim()
            $state = "unknown"
            $text  = ""
            if ($code -eq "404") {
                $state = "missing"; $text = "还没发布过"
            } elseif ($code -eq "200") {
                try {
                    $list = @((($lines[0..($lines.Count - 2)] -join "`n") | ConvertFrom-Json).versions)
                    if ($list -contains ($j.Pkg.Version -replace '\+.*$', '')) { $state = "exists"; $text = "已存在" }
                    else { $state = "missing"; $text = "没有这个版本" }
                    if ($list.Count -gt 0) { $j.Pkg.Latest[$j.Target] = $list[-1]; $text += "，最新 $($list[-1])" }
                } catch { $state = "unknown"; $text = "返回内容无法解析" }
            }
            if ($state -eq "unknown" -and -not $text) {
                $text = "没查到：HTTP $code $($j.Process.ErrTask.Result.Trim())"
            }
            $j.Pkg.State[$j.Target] = $state
            $color = switch ($state) { "exists" { "DarkGray" } "missing" { "Green" } default { "Yellow" } }
            $sec   = ($j.Process.ExitTime.ToUniversalTime() - $j.StartTime).TotalSeconds
            Write-Host ("  [{0,2}/{1}] {2,-10} {3,-30} {4,-8} {5}  ({6:F1} 秒)" -f $n, $total, $j.Target, $j.Pkg.Id, $j.Pkg.Version, $text, $sec) -ForegroundColor $color
        }
    }

    foreach ($p in $pkgInfo) {
        $parts = foreach ($t in $targets) {
            if (-not $p.State[$t.Name]) { $p.State[$t.Name] = "unknown" }
            $old = $p.Latest[$t.Name]
            switch ($p.State[$t.Name]) {
                "missing" { $p.NeedsPush = -not $p.IsOld; if ($old) { "$($t.Name) 需推送（最新 $old）" } else { "$($t.Name) 需推送（无此包）" } }
                "exists"  { "$($t.Name) 已存在" }
                default   { "$($t.Name) 未知" }
            }
        }
        $p.RemoteStatus = $parts -join "；"
        if (-not $p.Id) { $p.RemoteStatus = "本地解析失败" }
        if ($p.IsOld)   { $p.RemoteStatus += "；本地有更新版本，不自动推" }
    }

    # 合计；只再列一遍需要留意的，已存在的上面都显示过了
    $need  = @($pkgInfo | Where-Object { $_.NeedsPush })
    $unk   = @($pkgInfo | Where-Object { $_.RemoteStatus -match "未知|解析失败" })
    Write-Host ""
    Write-Host ("检测合计：{0} 个包，需推送 {1} 个，没查到 {2} 个" -f $pkgInfo.Count, $need.Count, $unk.Count) -ForegroundColor Cyan
    foreach ($p in $pkgInfo) {
        if ($need -notcontains $p -and $unk -notcontains $p) { continue }
        $color  = if ($p.NeedsPush) { "Green" } else { "Yellow" }
        $idDisp = if ($p.Id) { $p.Id } else { $p.Name }
        Write-Host ("  {0,-30} 本地 {1,-8} [{2}]" -f $idDisp, $p.Version, $p.RemoteStatus) -ForegroundColor $color
    }
    if ($unk.Count -gt 0) { Write-Host "  没查到的可以在菜单里按 [0] 重新检测。" -ForegroundColor Yellow }
    Write-Host ""

    return $pkgInfo
}

$pkgInfo = @(Get-PackageInfo)

# 生成上传清单（包 x 目标）。$states 限定只推处于这些状态的目标，已存在的不重复传
function Get-Uploads($items, [string[]]$states) {
    foreach ($p in $items) {
        foreach ($t in $targets) {
            if ($states -contains $p.State[$t.Name]) { [pscustomobject]@{ Pkg = $p; Target = $t } }
        }
    }
}
function Confirm-Uploads($uploads) {
    Write-Host ""
    Write-Host "即将上传 $($uploads.Count) 次：" -ForegroundColor Cyan
    foreach ($x in $uploads) { Write-Host "  + $($x.Pkg.Name)  ->  $($x.Target.Name)" -ForegroundColor White }
    Write-Host ""
    Write-Host "按回车确认推送，其他键返回菜单" -ForegroundColor DarkGray
    $k = [Console]::ReadKey($true)
    Write-Host ""
    return ($k.Key -eq "Enter")
}

# ================================================================
#  手动勾选列表
#  [↑/↓] 移动  [空格] 勾选  [A] 全选  [N] 清空  [回车] 确认  [Esc] 退出
# ================================================================
function Select-PackagesManually($items) {
    Write-Host "请选择要推送的包（共 $($items.Count) 个，已按检测结果预选）：" -ForegroundColor Cyan
    Write-Host "  [↑/↓] 移动   [空格] 勾选   [A] 全选   [N] 清空   [回车] 确认   [Esc] 退出" -ForegroundColor DarkGray
    Write-Host ""

    $selected  = New-Object bool[] $items.Count
    for ($i = 0; $i -lt $items.Count; $i++) { $selected[$i] = $items[$i].NeedsPush }
    $cursorIdx = 0
    $viewTop   = 0

    $maxVisible = [Math]::Max(3, [Console]::WindowHeight - 8)
    if ($maxVisible -gt $items.Count) { $maxVisible = $items.Count }
    $reserve = $maxVisible + 2

    for ($i = 0; $i -lt $reserve; $i++) { Write-Host "" }
    $listStart = [Console]::CursorTop - $reserve
    if ($listStart -lt 0) { $listStart = 0 }

    function Draw-List {
        Set-Cursor 0 $listStart
        $lastVisible = $viewTop + $maxVisible - 1
        for ($row = 0; $row -lt $maxVisible; $row++) {
            $i     = $viewTop + $row
            $pkg   = $items[$i]
            $check = "[ ]"
            if ($selected[$i]) { $check = "[X]" }
            $arrow = " "
            if ($i -eq $cursorIdx) { $arrow = ">" }
            $tail  = ""
            if ($row -eq 0 -and $viewTop -gt 0) {
                $tail = "  ↑ 上面还有 $viewTop 个"
            } elseif ($row -eq $maxVisible - 1 -and $lastVisible -lt $items.Count - 1) {
                $tail = "  ↓ 下面还有 $($items.Count - 1 - $lastVisible) 个"
            }
            $line = "  $arrow $check  $($pkg.Name.PadRight(45))  $(Format-Size $pkg.Length)  [$($pkg.RemoteStatus)]$tail"
            if ($i -eq $cursorIdx)  { Write-Line $line "White" }
            elseif ($selected[$i])  { Write-Line $line "Cyan" }
            else                    { Write-Line $line "DarkGray" }
        }
        $cnt = 0
        foreach ($v in $selected) { if ($v) { $cnt++ } }
        $statusColor = "DarkYellow"
        if ($cnt -gt 0) { $statusColor = "Green" }
        Write-Line ("  已选择: {0} / {1} 个包" -f $cnt, $items.Count) $statusColor
        Write-Line ""
    }

    [Console]::CursorVisible = $false
    Draw-List

    $confirmed = $false
    while (-not $confirmed) {
        $key = [Console]::ReadKey($true)

        switch ($key.Key) {
            "UpArrow"   { if ($cursorIdx -gt 0) { $cursorIdx-- } }
            "DownArrow" { if ($cursorIdx -lt $items.Count - 1) { $cursorIdx++ } }
            "Home"      { $cursorIdx = 0 }
            "End"       { $cursorIdx = $items.Count - 1 }
            "PageUp"    { $cursorIdx = [Math]::Max(0, $cursorIdx - $maxVisible) }
            "PageDown"  { $cursorIdx = [Math]::Min($items.Count - 1, $cursorIdx + $maxVisible) }
            "Spacebar"  { $selected[$cursorIdx] = -not $selected[$cursorIdx] }
            "Enter" {
                $selCount = 0
                foreach ($v in $selected) { if ($v) { $selCount++ } }
                if ($selCount -gt 0) {
                    $confirmed = $true
                } else {
                    Set-Cursor 0 ($listStart + $maxVisible + 1)
                    Write-Line "  [!] 请至少勾选一个包再按回车。" "Red"
                    Start-Sleep -Milliseconds 800
                }
            }
            "Escape" {
                [Console]::CursorVisible = $true
                Set-Cursor 0 ($listStart + $reserve)
                Write-Host ""
                Write-Host "  已取消，未推送任何包。" -ForegroundColor Yellow
                Read-Host "按回车键退出"; exit 0
            }
        }

        if (-not $confirmed) {
            $ch = [char]::ToUpper($key.KeyChar)
            if ($ch -eq 'A') {
                for ($i = 0; $i -lt $selected.Length; $i++) { $selected[$i] = $true }
            } elseif ($ch -eq 'N') {
                for ($i = 0; $i -lt $selected.Length; $i++) { $selected[$i] = $false }
            }
            if ($cursorIdx -lt $viewTop) { $viewTop = $cursorIdx }
            if ($cursorIdx -gt $viewTop + $maxVisible - 1) { $viewTop = $cursorIdx - $maxVisible + 1 }
            Draw-List
        }
    }

    [Console]::CursorVisible = $true
    Set-Cursor 0 ($listStart + $reserve)
    Write-Host ""

    $result = @()
    for ($i = 0; $i -lt $items.Count; $i++) {
        if ($selected[$i]) { $result += $items[$i] }
    }
    return $result
}

# ================================================================
#  顶层菜单：推送有更新的包 / 推送全部 / 手动勾选
# ================================================================
$toPush = $null
while ($null -eq $toPush) {
    $autoUploads = @(Get-Uploads @($pkgInfo | Where-Object { $_.NeedsPush }) @("missing"))
    $autoCount   = @($pkgInfo | Where-Object { $_.NeedsPush }).Count
    Write-Host "--------------------------------------------------------"
    $col1 = if ($autoUploads.Count -gt 0) { "White" } else { "DarkGray" }
    Write-Host ("  [1] 推送有更新的包（{0} 个包）" -f $autoCount) -ForegroundColor $col1
    Write-Host ("  [2] 推送全部（{0} 个包）" -f $pkgInfo.Count)
    Write-Host "  [3] 手动勾选（已存在的版本自动跳过）"
    Write-Host "  [0] 重新检测版本号（重新扫描 nupkg 目录）"
    Write-Host "  [Esc] 退出"
    Write-Host "--------------------------------------------------------"
    $topKey = [Console]::ReadKey($true)

    if ($topKey.Key -eq "Escape") {
        Write-Host ""
        Write-Host "已取消，未推送任何包。" -ForegroundColor Yellow
        Read-Host "按回车键退出"; exit 0
    }

    if ($topKey.KeyChar -eq '0') {
        Write-Host ""
        $pkgInfo = @(Get-PackageInfo)
        continue
    }

    $list = $null
    switch ($topKey.KeyChar) {
        '1' { $list = $autoUploads }
        '2' { $list = @(Get-Uploads $pkgInfo @("missing", "exists", "unknown")) }
        '3' { $list = @(Get-Uploads @(Select-PackagesManually $pkgInfo) @("missing", "unknown")) }
    }
    if ($null -eq $list) { continue }
    if ($list.Count -eq 0) {
        Write-Host "  [!] 没有需要推送的：这些版本在私服上都已存在，或者没查到（没查到的可按 [0] 重新检测，或用 [3] 勾选）。" -ForegroundColor Yellow
        Write-Host ""
        continue
    }
    if (Confirm-Uploads $list) { $toPush = $list }
}

# --- 并行推送：一起上传，完成一个显示一个 ---
$totalSize = 0
foreach ($x in $toPush) { $totalSize += $x.Pkg.Length }

$beginTime = [datetime]::UtcNow
Write-Host "开始上传 $($toPush.Count) 个，共 $(Format-Size $totalSize)：" -ForegroundColor Cyan
$jobs = @(foreach ($x in $toPush) {
    $startTime = [datetime]::UtcNow
    $proc = Start-Curl "$($x.Target.ResolveArg) -s -S --connect-timeout 15 --max-time 1800 -X PUT `"$($x.Target.Url)`" -H `"X-NuGet-ApiKey: $($x.Target.ApiKey)`" -H `"X-NuGet-Client-Version: 4.1.0`" -F `"package=@$($x.Pkg.FullName)`" -w `"\n%{http_code}`""
    [pscustomobject]@{
        Target = $x.Target.Name; Name = $x.Pkg.Name; Label = "$($x.Pkg.Name) -> $($x.Target.Name)"; Length = $x.Pkg.Length
        Process = $proc; StartTime = $startTime; Success = $false; Result = ""
    }
})

$jobTotal = $jobs.Count
Wait-Jobs $jobs "正在上传" {
    param($j, $n)
    $elapsed = ($j.Process.ExitTime.ToUniversalTime() - $j.StartTime).TotalSeconds
    $lines   = $j.Process.OutTask.Result.Trim().Split("`n")
    $status  = $lines[-1].Trim()
    $j.Success = [bool]($status -match "^2")
    $col = "Red"
    $j.Result = "失败（HTTP $status）"
    if ($j.Success) {
        $col = "Green"; $j.Result = "成功"
    } elseif ($status -eq "409") {
        $col = "Yellow"; $j.Result = "版本冲突（服务器上已存在同名同版本包）"
    } elseif (-not $status -or $status -eq "000") {
        $j.Result = "无响应（网络或服务器异常）"
    }
    Write-Host ("  [{0,2}/{1}] {2}  {3}" -f $n, $jobTotal, $j.Label, $j.Result) -ForegroundColor $col
    Write-Host ("          {0}，{1:F2} 秒，{2}" -f (Format-Size $j.Length), $elapsed, (Format-Speed ($j.Length / [Math]::Max($elapsed, 0.001)))) -ForegroundColor DarkGray
    if (-not $j.Success) {
        # 服务器返回的说明和 curl 自己的报错，各取前几行
        $detail = @($lines | Select-Object -SkipLast 1) + @($j.Process.ErrTask.Result.Trim().Split("`n"))
        $detail | ForEach-Object { $_.Trim() } | Where-Object { $_ } | Select-Object -First 6 | ForEach-Object {
            Write-Host "          说明 : $($_.Substring(0, [Math]::Min(200, $_.Length)))" -ForegroundColor DarkGray
        }
    }
}

$totalTime = ([datetime]::UtcNow - $beginTime).TotalSeconds
$failed    = @($jobs | Where-Object { -not $_.Success })
Write-Host ""
Write-Host "========================================================"
Write-Host "  推送合计"
foreach ($target in $targets) {
    $tJobs = @($jobs | Where-Object { $_.Target -eq $target.Name })
    if ($tJobs.Count -eq 0) { continue }
    Write-Host ("  [{0,-10}] 成功 {1} / {2}" -f $target.Name, @($tJobs | Where-Object { $_.Success }).Count, $tJobs.Count)
}
Write-Host ("  总计     : 成功 {0}，失败 {1}，共 {2} 次上传" -f ($jobs.Count - $failed.Count), $failed.Count, $jobs.Count) -ForegroundColor $(if ($failed.Count) { "Yellow" } else { "Green" })
Write-Host "  总大小   : $(Format-Size $totalSize)"
Write-Host "  总耗时   : $("{0:F2}" -f $totalTime) 秒"
if ($failed.Count -gt 0) {
    Write-Host "  没成功的 :" -ForegroundColor Red
    foreach ($j in $failed) { Write-Host "    - $($j.Label)  $($j.Result)" -ForegroundColor Red }
}
Write-Host "========================================================"
Read-Host "按回车键退出"
