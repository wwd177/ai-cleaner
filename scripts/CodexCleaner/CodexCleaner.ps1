<#
.SYNOPSIS
    Preview or execute the same in-memory cleanup plan as AI Cleaner.
#>
[CmdletBinding()]
param(
    [ValidateSet('DailySafe','ScheduledTemp','WorkspaceAudit','OfflineBrowserCache')]
    [string]$Mode = 'DailySafe',
    [switch]$Apply, [switch]$Interactive,
    [int]$TempMinAgeDays = -1, [int]$PackageCacheMinAgeDays = 14,
    [int]$WorkspaceMinAgeDays = 7, [int]$MinSizeMB = 200, [int]$DesktopLogsMinAgeDays = 3,
    [string]$ConfigPath = '', [string]$GuiSettingsPath = '', [string]$TempRoot = '',
    [string[]]$PackageCacheRoots = @(), [string[]]$WorkspaceRoots = @(),
    [string]$BrowserCacheRoot = '', [string]$DesktopLogsRoot = '',
    [string]$LogDir = '', [string]$ReportDir = '',
    [string[]]$RecyclePaths = @(), [switch]$SkipWorkspaceScratchInDaily,
    [ValidateRange(1,10000)][int]$MaxLogFiles = 30
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$utf8 = [Text.UTF8Encoding]::new($false)
$base = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$exe = Join-Path $base 'AICleaner.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) {
    throw 'AICleaner.exe must be beside the scripts directory. Use the complete AI Cleaner release package.'
}
if (!$ConfigPath) { $ConfigPath = Join-Path $PSScriptRoot 'config.json' }
if (!$ReportDir) { $ReportDir = Join-Path $env:LOCALAPPDATA 'AICleaner\reports' }
$request = [ordered]@{
    Mode=$Mode; TempRoot=$TempRoot; PackageCacheRoots=$PackageCacheRoots; WorkspaceRoots=$WorkspaceRoots
    BrowserCacheRoot=$BrowserCacheRoot; DesktopLogsRoot=$DesktopLogsRoot; ExtraProtectedSubtrees=@()
    TempMinAgeDays=$TempMinAgeDays; PackageCacheMinAgeDays=$PackageCacheMinAgeDays
    WorkspaceMinAgeDays=$WorkspaceMinAgeDays; DesktopLogsMinAgeDays=$DesktopLogsMinAgeDays; MinSizeMB=$MinSizeMB
    SkipWorkspaceScratchInDaily=[bool]$SkipWorkspaceScratchInDaily
}
function Get-ConfigRevision([string]$Path) {
    if (!$Path -or !(Test-Path -LiteralPath $Path -PathType Leaf)) { return '' }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}
$configRevision = Get-ConfigRevision $ConfigPath
$guiRevision = Get-ConfigRevision $GuiSettingsPath
function Read-Config([string]$Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Configuration file missing: $Path" }
    $cfg = Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($cfg -isnot [pscustomobject]) { throw "Invalid configuration object: $Path" }
    return $cfg
}
if ((Test-Path -LiteralPath $ConfigPath) -or $PSBoundParameters.ContainsKey('ConfigPath')) {
    $cfg = Read-Config $ConfigPath
    foreach ($key in 'TempRoot','PackageCacheRoots','WorkspaceRoots','BrowserCacheRoot','DesktopLogsRoot','ExtraProtectedSubtrees') {
        $prop = $cfg.PSObject.Properties[$key]
        if ($null -ne $prop -and !$PSBoundParameters.ContainsKey($key)) { $request[$key] = $prop.Value }
    }
}
if ($GuiSettingsPath) {
    # Alternate GUI settings can add protected paths but never replace the engine's active settings.
    $cfg = Read-Config $GuiSettingsPath
    foreach ($key in 'WhitelistedPaths','ExtraProtectedSubtrees') {
        $prop = $cfg.PSObject.Properties[$key]
        if ($null -ne $prop -and $null -ne $prop.Value) {
            $request.ExtraProtectedSubtrees = @($request.ExtraProtectedSubtrees) + @($prop.Value)
        }
    }
}
if ($RecyclePaths.Count -and $Mode -ne 'WorkspaceAudit') { throw 'RecyclePaths is supported for WorkspaceAudit only.' }
function Send-Line([string]$Text) {
    $bytes = $utf8.GetBytes($Text + [Environment]::NewLine)
    $proc.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
    $proc.StandardInput.BaseStream.Flush()
}
function Write-Report([string]$Directory,[string]$Name,[string]$Text) {
    $null = [IO.Directory]::CreateDirectory($Directory)
    [IO.File]::WriteAllText((Join-Path $Directory $Name), $Text, $utf8)
}
$psi = [Diagnostics.ProcessStartInfo]::new()
$psi.FileName = $exe
$psi.Arguments = if ($Apply -or $Interactive) { '--automation-apply' } else { '--automation-preview' }
$psi.UseShellExecute = $false
$psi.CreateNoWindow = $true
$psi.RedirectStandardInput = $true
$psi.RedirectStandardOutput = $true
$psi.RedirectStandardError = $true
$psi.StandardOutputEncoding = $utf8
$psi.StandardErrorEncoding = $utf8
$proc = [Diagnostics.Process]::Start($psi)
try {
    $errors = $proc.StandardError.ReadToEndAsync()
    Send-Line (ConvertTo-Json -InputObject $request -Depth 5 -Compress)
    $json = $proc.StandardOutput.ReadLine()
    if ([string]::IsNullOrEmpty($json)) { throw ("Planning failed: " + $errors.GetAwaiter().GetResult()) }
    $plan = $json | ConvertFrom-Json
    foreach ($row in $plan.rows) { Write-Host ('[{0}] {1:N0} bytes  {2}  {3}' -f $row.id,$row.sizeBytes,$row.title,$row.path) }
    Write-Host ("{0}: {1} eligible rows" -f $Mode,$plan.rows.Count)
    if ($Mode -eq 'WorkspaceAudit') {
        Write-Report $ReportDir 'latest-audit.json' $json
        $lines = @("# Codex workspace audit", "", "Selected candidates: $($plan.rows.Count)", "")
        foreach ($row in $plan.rows) { $lines += ('{0}. {1} bytes - {2}' -f $row.id,$row.sizeBytes,$row.path) }
        Write-Report $ReportDir 'latest-audit.md' ($lines -join [Environment]::NewLine)
    }
    $ids = @()
    if ($Apply -or $Interactive) {
        if ($Mode -eq 'WorkspaceAudit') {
            if ($RecyclePaths.Count) {
                foreach ($path in $RecyclePaths) {
                    $full = [IO.Path]::GetFullPath($path).TrimEnd('\')
                    $match = @($plan.rows | Where-Object { $_.path.TrimEnd('\') -ieq $full })
                    if ($match.Count -ne 1) { throw "Path is not in the current plan: $path" }
                    $ids += $match[0].id
                }
            } elseif ($Interactive -and $plan.rows.Count) {
                $answer = Read-Host 'Enter row numbers to recycle, separated by commas (blank to cancel)'
                if (!([string]::IsNullOrWhiteSpace($answer))) {
                    $ids = @($answer -split '[,\s]+' | Where-Object { $_ } | ForEach-Object { [int]$_ })
                }
            }
        } else { $ids = @($plan.rows | ForEach-Object { $_.id }) }
        $ids = @($ids | Select-Object -Unique)
        foreach ($id in $ids) { if ($id -lt 1 -or $id -gt $plan.rows.Count) { throw "Unknown row: $id" } }
        if ($Interactive -and $ids.Count) {
            $confirm = Read-Host ("Apply the {0} selected rows? [y/N]" -f $ids.Count)
            if ($confirm -notmatch '^(y|yes)$') { $ids = @() }
        }
        if ($ids.Count -and ($configRevision -ne (Get-ConfigRevision $ConfigPath) -or
                            $guiRevision -ne (Get-ConfigRevision $GuiSettingsPath))) {
            throw 'Protection configuration changed during review. Preview the new plan.'
        }
        Send-Line (ConvertTo-Json -InputObject $ids -Compress)
    }
    $proc.StandardInput.Close()
    $result = $proc.StandardOutput.ReadToEnd()
    $proc.WaitForExit()
    if ($result) { Write-Host $result }
    $message = $errors.GetAwaiter().GetResult()
    if ($message) { [Console]::Error.WriteLine($message) }
    if ($LogDir -and $ids.Count -gt 0 -and $result) {
        # The engine already owns the primary audit. Keep bounded copies only when explicitly requested.
        $null = [IO.Directory]::CreateDirectory($LogDir)
        $names = @(1..$MaxLogFiles | ForEach-Object { "automation-{0}-{1}.json" -f $Mode,$_ })
        $name = $names | Where-Object { !(Test-Path -LiteralPath (Join-Path $LogDir $_)) } | Select-Object -First 1
        if (!$name) { $name = $names | Sort-Object { [IO.File]::GetLastWriteTimeUtc((Join-Path $LogDir $_)) } | Select-Object -First 1 }
        Write-Report $LogDir $name $result
    }
    $code = $proc.ExitCode
} finally {
    try { $proc.StandardInput.Close() } catch {}
    $proc.Dispose()
}
exit $code
