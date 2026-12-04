<#
.SYNOPSIS
    管理 CodexSafeTempCleanup 每周安全清理定时任务（仅清理超期且未占用的临时缓存文件，绝不干扰 ChatGPT 桌面端）
#>
[CmdletBinding()]
param(
    [ValidateSet('Status', 'Install', 'Uninstall', 'TestDryRun', 'Interactive')]
    [string]$Action = 'Status',

    [int]$TempMinAgeDays = 7,
    [string]$TaskName = 'CodexSafeTempCleanup',
    [string]$TempRoot = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch {}

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$CleanerPath = Join-Path $ScriptDir 'CodexCleaner.ps1'

function Show-TaskStatus {
    $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if (-not $task) {
        Write-Host "定时任务 [$TaskName]: 未安装" -ForegroundColor Yellow
        return $null
    }
    $info = Get-ScheduledTaskInfo -TaskName $TaskName -ErrorAction SilentlyContinue
    Write-Host "定时任务 [$TaskName]: 已安装 | 状态=$($task.State)" -ForegroundColor Green
    foreach ($a in $task.Actions) {
        Write-Host "  命令: $($a.Execute) $($a.Arguments)" -ForegroundColor DarkGray
    }
    if ($info) {
        Write-Host "  下次运行: $($info.NextRunTime) | 上次运行: $($info.LastRunTime) | 上次结果: $($info.LastTaskResult)" -ForegroundColor DarkGray
    }
    return $task
}

function Install-CleanupTask {
    if (-not (Test-Path -LiteralPath $CleanerPath)) {
        throw "未找到主脚本: $CleanerPath"
    }
    $extraTemp = ''
    if (-not [string]::IsNullOrWhiteSpace($TempRoot)) {
        if ($TempRoot -match '[''"`$;\|\r\n]') {
            throw "TempRoot 包含不安全的脚本元字符，已拒绝注册定时任务。"
        }
        $fullTemp = [System.IO.Path]::GetFullPath($TempRoot.Trim())
        if ($fullTemp.TrimEnd('\', '/').Length -le 3) {
            throw "禁止将盘符根目录设为定时任务 TempRoot。"
        }
        if (Test-Path -LiteralPath $fullTemp) {
            $attr = [System.IO.File]::GetAttributes($fullTemp)
            if (($attr -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "TempRoot 为 NTFS 联接/符号链接，已拒绝注册定时任务。"
            }
        }
        $extraTemp = " -TempRoot `"$fullTemp`""
    }
    $args = "-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -File `"$CleanerPath`" -Mode ScheduledTemp -TempMinAgeDays $TempMinAgeDays$extraTemp -Apply"
    $actionObj = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument $args
    $triggerObj = New-ScheduledTaskTrigger -Weekly -DaysOfWeek Sunday -At '03:30'
    $settingsObj = New-ScheduledTaskSettingsSet `
        -StartWhenAvailable `
        -AllowStartIfOnBatteries `
        -DontStopIfGoingOnBatteries `
        -ExecutionTimeLimit (New-TimeSpan -Minutes 20) `
        -MultipleInstances IgnoreNew
    $principalObj = New-ScheduledTaskPrincipal -UserId $env:USERNAME -LogonType Interactive -RunLevel Limited

    Register-ScheduledTask `
        -TaskName $TaskName `
        -Action $actionObj `
        -Trigger $triggerObj `
        -Settings $settingsObj `
        -Principal $principalObj `
        -Description 'Weekly safe cleanup of unlocked temp files (>7 days) for Codex/ChatGPT Desktop. Never touches active sessions or workspaces.' `
        -Force | Out-Null

    Write-Host "已注册/更新每周安全清理定时任务 [$TaskName]（每周日 03:30，错过开机补跑，仅清 temp >${TempMinAgeDays} 天未占用文件）。" -ForegroundColor Green
    Show-TaskStatus | Out-Null
}

function Uninstall-CleanupTask {
    $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if (-not $task) {
        Write-Host "定时任务 [$TaskName] 本来就不存在。" -ForegroundColor Yellow
        return
    }
    Unregister-ScheduledTask -TaskName $TaskName -Confirm:$false
    Write-Host "已移除定时任务 [$TaskName]（脚本与日志保留）。" -ForegroundColor Green
}

function Invoke-DryRunTest {
    $effectiveDays = $TempMinAgeDays
    $effectiveRoot = $TempRoot
    $task = Get-ScheduledTask -TaskName $TaskName -ErrorAction SilentlyContinue
    if ($task -and $task.Actions) {
        $act = $task.Actions | Select-Object -First 1
        $rawArgs = [string]$act.Arguments
        Write-Host ("正在按已注册计划任务 [$TaskName] 的实际参数执行只读预览 (状态=$($task.State))...") -ForegroundColor Cyan
        Write-Host ("  任务注册参数: $rawArgs") -ForegroundColor DarkGray
        if ($rawArgs -match '-TempMinAgeDays\s+(\d+)') {
            $effectiveDays = [int]$Matches[1]
        }
        if ($rawArgs -match '-TempRoot\s+"([^"]+)"') {
            $effectiveRoot = $Matches[1]
        } elseif ($rawArgs -match "-TempRoot\s+'([^']+)'") {
            $effectiveRoot = $Matches[1]
        } elseif ($rawArgs -match '-TempRoot\s+([^\s]+)') {
            $effectiveRoot = $Matches[1]
        } else {
            $effectiveRoot = ''
        }
    } else {
        Write-Host ("当前尚未注册计划任务 [$TaskName]，以下按拟注册参数执行只读预览 (Dry-Run)...") -ForegroundColor Yellow
    }

    if (-not [string]::IsNullOrWhiteSpace($effectiveRoot)) {
        & $CleanerPath -Mode ScheduledTemp -TempMinAgeDays $effectiveDays -TempRoot $effectiveRoot
    } else {
        & $CleanerPath -Mode ScheduledTemp -TempMinAgeDays $effectiveDays
    }
}

switch ($Action) {
    'Status'     { Show-TaskStatus | Out-Null }
    'Install'    { Install-CleanupTask }
    'Uninstall'  { Uninstall-CleanupTask }
    'TestDryRun' { Invoke-DryRunTest }
    'Interactive' {
        Show-TaskStatus | Out-Null
        Write-Host ''
        Write-Host '请选择操作：' -ForegroundColor Cyan
        Write-Host '  1) 只读预览定时任务将会清理的内容 (Dry-Run)'
        Write-Host '  2) 安装 / 重新启用每周定时任务'
        Write-Host '  3) 卸载每周定时任务'
        Write-Host '  q) 退出'
        $choice = Read-Host '输入选项'
        switch ($choice) {
            '1' { Invoke-DryRunTest }
            '2' { Install-CleanupTask }
            '3' { Uninstall-CleanupTask }
            default { Write-Host '已退出。' }
        }
    }
}
