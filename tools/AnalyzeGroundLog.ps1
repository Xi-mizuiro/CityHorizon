#requires -Version 7.0
<#
.SYNOPSIS
    City Horizon 地面采样日志分析器 (ground diagnostics analyzer).

.DESCRIPTION
    Reads a Cities: Skylines output_log.txt and summarises the [CityHorizon] ground lines
    emitted by GameBridge.BuildGroundInfo:

      * per-prefab mesh / node hit rate and plane-vs-lane height delta
      * meshMiss reason breakdown (outOfBounds / noTriangleAtXZ / yOutOfWindow ...)
      * wheel source letters (M=segment mesh, N=node mesh, L/l=lane, R=raycast, T=terrain, C=centre)
      * "ground jump" lines and large planeY steps between nearby samples (bounce candidates)
      * suspicious lines where neither mesh nor node hit and the plane is far from the lane

    Exit codes: 0 = analysed (even if no ground lines were found), 2 = log file missing/unreadable.

.EXAMPLE
    pwsh -File E:\CityHorizon\tools\AnalyzeGroundLog.ps1
    pwsh -File E:\CityHorizon\tools\AnalyzeGroundLog.ps1 -LogPath 'D:\log.txt' -JumpThreshold 0.25 -Top 20
#>
param(
    [string]$LogPath = 'E:\SteamLibrary\steamapps\common\Cities_Skylines\Cities_Data\output_log.txt',
    [double]$JumpThreshold = 0.28,
    [int]$Top = 12,
    [string]$OutFile = ''
)

$ErrorActionPreference = 'Stop'
$inv = [System.Globalization.CultureInfo]::InvariantCulture

if (-not (Test-Path -LiteralPath $LogPath)) {
    Write-Host "找不到日志文件: $LogPath" -ForegroundColor Red
    exit 2
}

try {
    $fs = [System.IO.File]::Open($LogPath, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read,
        ([System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete))
    $sr = [System.IO.StreamReader]::new($fs)
    $text = $sr.ReadToEnd()
    $sr.Dispose()
    $fs.Dispose()
} catch {
    Write-Host "读取日志失败: $($_.Exception.Message)" -ForegroundColor Red
    exit 2
}

$lines = $text -split "`r?`n"
$fileInfo = Get-Item -LiteralPath $LogPath

function ToDouble([string]$s) {
    if ([string]::IsNullOrWhiteSpace($s)) { return [double]::NaN }
    $v = 0.0
    if ([double]::TryParse($s, [System.Globalization.NumberStyles]::Float, $inv, [ref]$v)) { return $v }
    return [double]::NaN
}
function ToMs([string]$s) {
    $n = 0L
    if ([long]::TryParse($s.Replace(',', ''), [ref]$n)) { return $n }
    return 0L
}
function Fmt([double]$v, [string]$f = 'F3') {
    if ([double]::IsNaN($v) || [double]::IsInfinity($v)) { return 'NaN' }
    return $v.ToString($f, $inv)
}

$rxGround = [regex]'^(?<t>[\d,]+)ms \| \[CityHorizon\] ground seg=(?<seg>\d+) node=(?<node>\d+) prefab=''(?<prefab>[^'']*)'' laneY=(?<laneY>\S+) meshY=(?<meshY>\S+) meshUsed=(?<meshUsed>\w+) nodeY=(?<nodeY>\S+) nodeUsed=(?<nodeUsed>\w+) planeY=(?<planeY>\S+) roadWheels=(?<rw>\d+)/4(?: src=\[(?<src>[^\]]*)\])?(?: wY=\[(?<wy>[^\]]*)\])?(?: jump=(?<jump>\S+))?(?: meshMiss=''(?<miss>[^'']*)'')?'
$rxJump   = [regex]'^(?<t>[\d,]+)ms \| \[CityHorizon\] ground jump seg=(?<seg>\d+) prefab=''(?<prefab>[^'']*)'' jump=(?<jump>\S+) planeY=(?<planeY>\S+) laneY=(?<laneY>\S+) meshUsed=(?<meshUsed>\w+) nodeUsed=(?<nodeUsed>\w+) roadWheels=(?<rw>\d+)/4(?: src=\[(?<src>[^\]]*)\])?(?: wY=\[(?<wy>[^\]]*)\])?'

$rows  = [System.Collections.Generic.List[object]]::new()
$jumps = [System.Collections.Generic.List[object]]::new()
$chLines = [System.Collections.Generic.List[string]]::new()

foreach ($line in $lines) {
    if (-not $line.Contains('[CityHorizon]')) { continue }
    if ($chLines.Count -lt 400) { $chLines.Add($line) }

    if ($line.Contains('[CityHorizon] ground jump ')) {
        $m = $rxJump.Match($line)
        if ($m.Success) {
            $jumps.Add([pscustomobject]@{
                TimeMs   = ToMs $m.Groups['t'].Value
                Seg      = [int]$m.Groups['seg'].Value
                Prefab   = $m.Groups['prefab'].Value
                Jump     = ToDouble $m.Groups['jump'].Value
                PlaneY   = ToDouble $m.Groups['planeY'].Value
                LaneY    = ToDouble $m.Groups['laneY'].Value
                MeshUsed = $m.Groups['meshUsed'].Value -eq 'True'
                NodeUsed = $m.Groups['nodeUsed'].Value -eq 'True'
                RoadWheels = [int]$m.Groups['rw'].Value
                Src      = if ($m.Groups['src'].Success) { $m.Groups['src'].Value } else { '' }
                WY       = if ($m.Groups['wy'].Success) { $m.Groups['wy'].Value } else { '' }
            })
        }
        continue
    }

    if ($line.Contains('[CityHorizon] ground seg=')) {
        $m = $rxGround.Match($line)
        if ($m.Success) {
            $laneY  = ToDouble $m.Groups['laneY'].Value
            $planeY = ToDouble $m.Groups['planeY'].Value
            $miss   = if ($m.Groups['miss'].Success) { $m.Groups['miss'].Value } else { '' }
            $missKind = ''
            if ($miss) { $missKind = $miss.Split('(')[0] }
            $rows.Add([pscustomobject]@{
                TimeMs     = ToMs $m.Groups['t'].Value
                Seg        = [int]$m.Groups['seg'].Value
                Node       = [int]$m.Groups['node'].Value
                Prefab     = $m.Groups['prefab'].Value
                LaneY      = $laneY
                MeshY      = ToDouble $m.Groups['meshY'].Value
                MeshUsed   = $m.Groups['meshUsed'].Value -eq 'True'
                NodeY      = ToDouble $m.Groups['nodeY'].Value
                NodeUsed   = $m.Groups['nodeUsed'].Value -eq 'True'
                PlaneY     = $planeY
                RoadWheels = [int]$m.Groups['rw'].Value
                Src        = if ($m.Groups['src'].Success) { $m.Groups['src'].Value } else { '' }
                WY         = if ($m.Groups['wy'].Success) { $m.Groups['wy'].Value } else { '' }
                Jump       = if ($m.Groups['jump'].Success) { ToDouble $m.Groups['jump'].Value } else { [double]::NaN }
                Miss       = $miss
                MissKind   = $missKind
                PlaneDelta = $planeY - $laneY
            })
        }
    }
}

$out = [System.Text.StringBuilder]::new()
function Emit([string]$s = '') {
    Write-Host $s
    [void]$out.AppendLine($s)
}

Emit '================ City Horizon ground log analysis ================'
Emit ("Log: {0}  ({1:N0} bytes, modified {2:yyyy-MM-dd HH:mm:ss})" -f $fileInfo.FullName, $fileInfo.Length, $fileInfo.LastWriteTime)
Emit ("CityHorizon lines: {0}   ground seg lines: {1}   ground jump lines: {2}" -f $chLines.Count, $rows.Count, $jumps.Count)

if ($rows.Count -eq 0 -and $jumps.Count -eq 0) {
    Emit ''
    Emit '日志里没有 ground 采样记录（本次游戏大概只停在主菜单，或者还没进入驾驶）。'
    Emit '最后几条 [CityHorizon] 记录:'
    foreach ($l in ($chLines | Select-Object -Last 8)) { Emit ("  " + $l) }
    Emit '请进入存档 -> F6 召唤车辆 -> 开出问题路段后退出游戏，再运行本脚本。'
    if ($OutFile) { [System.IO.File]::WriteAllText($OutFile, $out.ToString()) }
    exit 0
}

# ---- overall hit rates ----
$n = $rows.Count
$mesh = @($rows | Where-Object MeshUsed).Count
$node = @($rows | Where-Object NodeUsed).Count
$any  = @($rows | Where-Object { $_.MeshUsed -or $_.NodeUsed }).Count
$none = $n - $any
$absDelta = @($rows | ForEach-Object {
    $d = [double]::NaN
    if (-not [double]::IsNaN($_.PlaneDelta)) { $d = [math]::Abs($_.PlaneDelta) }
    $d
} | Where-Object { -not [double]::IsNaN($_) })
$avgD = if ($absDelta.Count) { ($absDelta | Measure-Object -Average).Average } else { 0 }
$maxD = if ($absDelta.Count) { ($absDelta | Measure-Object -Maximum).Maximum } else { 0 }
$p95D = 0.0
if ($absDelta.Count) {
    $sorted = @($absDelta | Sort-Object)
    $p95D = $sorted[[math]::Min($sorted.Count - 1, [int][math]::Floor($sorted.Count * 0.95))]
}
$tsec = ($rows[-1].TimeMs - $rows[0].TimeMs) / 1000.0
Emit ''
Emit ("覆盖时段: {0:F1}s ({1} 条记录)" -f $tsec, $n)
Emit ("meshUsed: {0}/{1} ({2:P0})   nodeUsed: {3}/{1} ({4:P0})   mesh|node: {5}/{1} ({6:P0})   都没有: {7}" -f $mesh, $n, ($mesh / $n), $node, ($node / $n), $any, ($any / $n), $none)
Emit ("|planeY-laneY|: avg={0:F3}m  p95={1:F3}m  max={2:F3}m" -f $avgD, $p95D, $maxD)

# ---- per prefab ----
Emit ''
Emit '---- 按道路 prefab 统计 ----'
$rows | Group-Object Prefab | Sort-Object Count -Descending | ForEach-Object {
    $g = $_.Group
    $c = $g.Count
    $gm = @($g | Where-Object MeshUsed).Count
    $gn = @($g | Where-Object NodeUsed).Count
    $gd = @($g | ForEach-Object { if (-not [double]::IsNaN($_.PlaneDelta)) { [math]::Abs($_.PlaneDelta) } })
    $gAvg = if ($gd.Count) { ($gd | Measure-Object -Average).Average } else { 0 }
    $gMax = if ($gd.Count) { ($gd | Measure-Object -Maximum).Maximum } else { 0 }
    $missTop = ($g | Where-Object { $_.MissKind } | Group-Object MissKind | Sort-Object Count -Descending | Select-Object -First 1)
    [pscustomobject]@{
        Prefab     = $_.Name
        Lines      = $c
        MeshUsed   = '{0} ({1:P0})' -f $gm, ($gm / $c)
        NodeUsed   = '{0} ({1:P0})' -f $gn, ($gn / $c)
        AvgAbsDelta = Fmt $gAvg
        MaxAbsDelta = Fmt $gMax
        TopMiss    = if ($missTop) { '{0} x{1}' -f $missTop.Name, $missTop.Count } else { '' }
    }
} | Format-Table -AutoSize | Out-String -Width 200 | ForEach-Object { Emit $_.TrimEnd() }

# ---- miss reasons ----
Emit ''
Emit '---- meshMiss 原因统计（按段切换时的中心采样）----'
$missRows = @($rows | Where-Object { $_.Miss })
if ($missRows.Count -eq 0) {
    Emit '  无（所有记录 meshUsed=True，或旧版日志没有 meshMiss 字段）'
} else {
    $missRows | Group-Object MissKind | Sort-Object Count -Descending | ForEach-Object {
        Emit ("  {0,-18} x{1}" -f $_.Name, $_.Count)
    }
    Emit '  示例（前 5 条）:'
    $missRows | Select-Object -First 5 | ForEach-Object {
        Emit ("    t={0}ms seg={1} prefab='{2}' laneY={3} meshY={4} nodeUsed={5} planeY={6} miss={7}" -f `
            $_.TimeMs, $_.Seg, $_.Prefab, (Fmt $_.LaneY), (Fmt $_.MeshY), $_.NodeUsed, (Fmt $_.PlaneY), $_.Miss)
    }
}

# ---- wheel source letters ----
$srcRows = @($rows | Where-Object { $_.Src -and $_.Src.Length -ge 4 })
if ($srcRows.Count -gt 0) {
    Emit ''
    Emit '---- 车轮采样来源字母统计 (M=段网格 N=节点网格 L/l=车道 R=射线 T=地形 C=中心) ----'
    $counts = @{}
    foreach ($r in $srcRows) {
        foreach ($ch in $r.Src.ToCharArray()) {
            if (-not $counts.ContainsKey([string]$ch)) { $counts[[string]$ch] = 0 }
            $counts[[string]$ch]++
        }
    }
    Emit ('  ' + (($counts.GetEnumerator() | Sort-Object Name | ForEach-Object { '{0}={1}' -f $_.Key, $_.Value }) -join '  '))
    $tRows = @($srcRows | Where-Object { $_.Src -match 'T' })
    Emit ("  含地形采样(T)的记录: {0}/{1}" -f $tRows.Count, $srcRows.Count)
    foreach ($r in ($tRows | Select-Object -First 5)) {
        Emit ("    t={0}ms seg={1} prefab='{2}' src=[{3}] wY=[{4}] planeY={5} laneY={6}" -f `
            $r.TimeMs, $r.Seg, $r.Prefab, $r.Src, $r.WY, (Fmt $r.PlaneY), (Fmt $r.LaneY))
    }
}

# ---- suspicious plane deltas ----
Emit ''
Emit ("---- 可疑记录: |planeY-laneY| > 0.30m 或 (mesh/node 都没命中且 roadWheels<4) ----")
$susp = @($rows | Where-Object {
    ([double]::IsNaN($_.PlaneDelta) -or [math]::Abs($_.PlaneDelta) -gt 0.30) -or
    ((-not $_.MeshUsed) -and (-not $_.NodeUsed) -and $_.RoadWheels -lt 4)
})
if ($susp.Count -eq 0) {
    Emit '  无'
} else {
    Emit ("  共 {0} 条，按 |planeY-laneY| 最大的 {1} 条:" -f $susp.Count, [math]::Min($Top, $susp.Count))
    $susp | Sort-Object { if ([double]::IsNaN($_.PlaneDelta)) { 9999 } else { [math]::Abs($_.PlaneDelta) } } -Descending |
        Select-Object -First $Top | ForEach-Object {
            $d = if ([double]::IsNaN($_.PlaneDelta)) { 'NaN' } else { Fmt $_.PlaneDelta }
            Emit ("    t={0}ms seg={1} prefab='{2}' laneY={3} mesh={4}/{5} node={6}/{7} planeY={8} d={9} rw={10}/4 src=[{11}] wY=[{12}] miss={13}" -f `
                $_.TimeMs, $_.Seg, $_.Prefab, (Fmt $_.LaneY), (Fmt $_.MeshY), $_.MeshUsed, (Fmt $_.NodeY), $_.NodeUsed,
                (Fmt $_.PlaneY), $d, $_.RoadWheels, $_.Src, $_.WY, $_.Miss)
        }
}

# ---- jumps ----
Emit ''
Emit ("---- 弹跳候选: 显式 ground jump 或相邻采样 |ΔplaneY| > {0:F2}m (间隔 < 1.2s) ----" -f $JumpThreshold)
$cand = [System.Collections.Generic.List[object]]::new()
foreach ($j in $jumps) {
    $cand.Add([pscustomobject]@{
        TimeMs = $j.TimeMs; Seg = $j.Seg; Prefab = $j.Prefab; Delta = $j.Jump
        PlaneY = $j.PlaneY; LaneY = $j.LaneY; MeshUsed = $j.MeshUsed; NodeUsed = $j.NodeUsed
        RoadWheels = $j.RoadWheels; Src = $j.Src; WY = $j.WY; Why = 'ground-jump-line'
    })
}
for ($i = 1; $i -lt $rows.Count; $i++) {
    $a = $rows[$i - 1]; $b = $rows[$i]
    if (($b.TimeMs - $a.TimeMs) -le 1200 -and $a.Seg -eq $b.Seg -and $a.Prefab -eq $b.Prefab) {
        $d = $b.PlaneY - $a.PlaneY
        if (-not [double]::IsNaN($d) -and [math]::Abs($d) -gt $JumpThreshold) {
            $cand.Add([pscustomobject]@{
                TimeMs = $b.TimeMs; Seg = $b.Seg; Prefab = $b.Prefab; Delta = $d
                PlaneY = $b.PlaneY; LaneY = $b.LaneY; MeshUsed = $b.MeshUsed; NodeUsed = $b.NodeUsed
                RoadWheels = $b.RoadWheels; Src = $b.Src; WY = $b.WY; Why = 'consecutive'
            })
        }
    }
}
if ($cand.Count -eq 0) {
    Emit '  无'
} else {
    Emit ("  共 {0} 条，按 |Δ| 最大的 {1} 条:" -f $cand.Count, [math]::Min($Top, $cand.Count))
    $cand | Sort-Object { [math]::Abs($_.Delta) } -Descending | Select-Object -First $Top | ForEach-Object {
        Emit ("    t={0}ms [{1}] seg={2} prefab='{3}' dY={4} planeY={5} laneY={6} mesh={7} node={8} rw={9}/4 src=[{10}] wY=[{11}]" -f `
            $_.TimeMs, $_.Why, $_.Seg, $_.Prefab, (Fmt $_.Delta), (Fmt $_.PlaneY), (Fmt $_.LaneY),
            $_.MeshUsed, $_.NodeUsed, $_.RoadWheels, $_.Src, $_.WY)
    }
}

if ($OutFile) {
    [System.IO.File]::WriteAllText($OutFile, $out.ToString())
    Write-Host "`n已写入: $OutFile"
}
exit 0