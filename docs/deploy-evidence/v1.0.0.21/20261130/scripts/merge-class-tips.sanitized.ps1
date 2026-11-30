#requires -Version 5.1
<#
  merge-class-tips.ps1  (ASCII file name, UTF-8 encoded)

  Purpose:
    Backup the "class tips" attached objects (GUID 08f0d9c3-c770-4093-a3d0-02f3d90c24bc)
    from the classroom-side YBH.json BEFORE robocopy, and merge them back AFTER robocopy
    but BEFORE ClassIsland is restarted.

  Modes:
    -Mode Backup     : extract tips -> <timestamp>.tips.json   (call before robocopy)
    -Mode Merge      : object-level merge (DEFAULT, call after robocopy)
    -Mode MergeText  : text-level fragment replacement (alternative, see notes below)

  Design notes:
    * All paths are derived from $PSScriptRoot and the numeric -Room parameter, so the
      batch file never has to pass a non-ASCII path to powershell.exe.
    * Console output and logs are ASCII-only to avoid GBK/UTF-8 codepage issues.
    * Whitelist: only the 13 fields below may be overwritten.
    * IsAttachSettingsEnabled=false is preserved; a backup value of true is NEVER
      written back (it is skipped and logged).
    * Both JSON files must parse and have a hit count > 0, otherwise the target is
      restored from a full-file safety copy and the script exits 1.
    * Output is UTF-8 without BOM.
    * Object-level (default) rewrites the whole file via ConvertTo-Json: semantically
      identical but textual formatting changes (larger file). Use -Mode MergeText to
      keep all other bytes untouched (experimental: pairs tips objects by ordinal).
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Backup', 'Merge', 'MergeText')]
    [string]$Mode,

    [Parameter(Mandatory = $true)]
    [ValidateSet('19', '20')]
    [string]$Room
)

$ErrorActionPreference = 'Stop'

# ---------------- constants ----------------
$TIPS_GUID = '08f0d9c3-c770-4093-a3d0-02f3d90c24bc'
$WHITELIST = @(
    'IsClassOnNotificationEnabled'
    'IsClassOnPreparingNotificationEnabled'
    'IsClassOffNotificationEnabled'
    'ClassPreparingDeltaTime'
    'ClassOnPreparingText'
    'OutdoorClassOnPreparingText'
    'ClassOnPreparingMaskText'
    'OutdoorClassOnPreparingMaskText'
    'ClassOnMaskText'
    'ClassOffMaskText'
    'ClassOffOverlayText'
    'IsAttachSettingsEnabled'
    'IsActive'
)

$ScriptDir = $PSScriptRoot
$TargetJson = "D:\ClassIsland-$Room\data\Profiles\YBH.json"
$StampFile  = Join-Path $ScriptDir "tips-backup-$Room.stamp.txt"
$LogFile    = Join-Path $ScriptDir "tips-merge-$Room.log"
$Utf8NoBom  = New-Object System.Text.UTF8Encoding($false)

# ---------------- helpers ----------------
function Write-TipLog {
    param([string]$Message)
    $line = '[{0}] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $Message
    Write-Output $line
    try {
        [System.IO.File]::AppendAllText($LogFile, $line + "`r`n", $Utf8NoBom)
    } catch {
        # logging must never break deployment
    }
}

function Read-JsonFile {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) { throw "File not found: $Path" }
    $text = [System.IO.File]::ReadAllText($Path, [System.Text.Encoding]::UTF8)
    if ($text.Length -gt 0 -and $text[0] -eq [char]0xFEFF) { $text = $text.Substring(1) }
    $parsed = $null
    try {
        $parsed = $text | ConvertFrom-Json
    } catch {
        throw "JSON parse failed: $Path -- $($_.Exception.Message)"
    }
    return @{ Text = $text; Object = $parsed }
}

# Enumerate tips objects in a deterministic order: Subjects first, then TimeLayouts.Layouts.
# Results are written into $Out['Entries'] to avoid PowerShell's pipeline unrolling.
function Find-TipsEntries {
    param([object]$Root, [hashtable]$Out)
    $entries = New-Object System.Collections.ArrayList

    $subjectsProp = $Root.PSObject.Properties['Subjects']
    if ($null -ne $subjectsProp -and $null -ne $subjectsProp.Value) {
        foreach ($sidProp in $subjectsProp.Value.PSObject.Properties) {
            $sid = $sidProp.Name
            $subject = $sidProp.Value
            if ($null -eq $subject) { continue }
            $aoProp = $subject.PSObject.Properties['AttachedObjects']
            if ($null -eq $aoProp -or $null -eq $aoProp.Value) { continue }
            $guidProp = $aoProp.Value.PSObject.Properties[$TIPS_GUID]
            if ($null -ne $guidProp -and $null -ne $guidProp.Value) {
                [void]$entries.Add([pscustomobject]@{ Key = "S|$sid"; Obj = $guidProp.Value })
            }
        }
    }

    $tlsProp = $Root.PSObject.Properties['TimeLayouts']
    if ($null -ne $tlsProp -and $null -ne $tlsProp.Value) {
        foreach ($tidProp in $tlsProp.Value.PSObject.Properties) {
            $tid = $tidProp.Name
            $layout = $tidProp.Value
            if ($null -eq $layout) { continue }
            $layoutsProp = $layout.PSObject.Properties['Layouts']
            if ($null -eq $layoutsProp -or $null -eq $layoutsProp.Value) { continue }
            $layouts = @($layoutsProp.Value)
            for ($i = 0; $i -lt $layouts.Count; $i++) {
                $one = $layouts[$i]
                if ($null -eq $one) { continue }
                $aoProp = $one.PSObject.Properties['AttachedObjects']
                if ($null -eq $aoProp -or $null -eq $aoProp.Value) { continue }
                $guidProp = $aoProp.Value.PSObject.Properties[$TIPS_GUID]
                if ($null -ne $guidProp -and $null -ne $guidProp.Value) {
                    [void]$entries.Add([pscustomobject]@{ Key = "T|$tid|$i"; Obj = $guidProp.Value })
                }
            }
        }
    }
    $Out['Entries'] = $entries.ToArray()
}

function ConvertTo-JsonLiteral {
    param($Value)
    if ($null -eq $Value) { return 'null' }
    # ConvertTo-Json on a scalar yields a valid JSON literal (string stays quoted, escaping included).
    return (($Value | ConvertTo-Json -Compress -Depth 5).Trim())
}

function Replace-JsonScalar {
    param([string]$Text, [string]$Field, [string]$Literal)
    $pattern = '("' + [regex]::Escape($Field) + '"\s*:\s*)(true|false|null|-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?|"(?:[^"\\]|\\.)*")'
    $m = [regex]::Match($Text, $pattern)
    if (-not $m.Success) { return $Text }
    return $Text.Substring(0, $m.Index) + $m.Groups[1].Value + $Literal + $Text.Substring($m.Index + $m.Length)
}

# ---------------- backup ----------------
function Invoke-Backup {
    Write-TipLog "MODE=Backup ROOM=$Room TARGET=$TargetJson"
    $t = Read-JsonFile -Path $TargetJson
    $ctx = @{}
    Find-TipsEntries -Root $t.Object -Out $ctx
    $entries = $ctx['Entries']
    if ($null -eq $entries -or $entries.Count -eq 0) {
        throw "No tips objects with GUID $TIPS_GUID were found in $TargetJson. Abort."
    }

    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $backupFile = Join-Path $ScriptDir "tips-backup-$Room-$stamp.tips.json"
    $tips = New-Object System.Collections.ArrayList
    $keys = New-Object System.Collections.ArrayList
    foreach ($e in $entries) {
        [void]$tips.Add($e.Obj)
        [void]$keys.Add($e.Key)
    }
    $backupObj = [ordered]@{
        Schema     = 'class-tips-backup-v1'
        Guid       = $TIPS_GUID
        Room       = $Room
        Target     = $TargetJson
        BackupTime = (Get-Date).ToString('o')
        Count      = $tips.Count
        Keys       = $keys.ToArray()
        Tips       = $tips.ToArray()
    }
    $json = $backupObj | ConvertTo-Json -Depth 30
    [System.IO.File]::WriteAllText($backupFile, $json, $Utf8NoBom)
    [System.IO.File]::WriteAllText($StampFile, $stamp, $Utf8NoBom)
    Write-TipLog ('BACKUP_OK count={0} file={1}' -f $entries.Count, (Split-Path -Leaf $backupFile))
}

# ---------------- merge ----------------
function Invoke-Merge {
    param([bool]$UseText)

    $modeName = if ($UseText) { 'MergeText' } else { 'Merge' }
    Write-TipLog "MODE=$modeName ROOM=$Room TARGET=$TargetJson"

    if (-not (Test-Path -LiteralPath $StampFile)) {
        throw "Stamp file not found: $StampFile (run -Mode Backup first)."
    }
    $stamp = ([System.IO.File]::ReadAllText($StampFile, [System.Text.Encoding]::UTF8)).Trim()
    if (-not $stamp) { throw "Stamp file is empty." }
    $backupFile = Join-Path $ScriptDir "tips-backup-$Room-$stamp.tips.json"
    if (-not (Test-Path -LiteralPath $backupFile)) { throw "Backup file not found: $backupFile" }

    # Both sides must be parseable BEFORE any write.
    $t = Read-JsonFile -Path $TargetJson
    $b = Read-JsonFile -Path $backupFile

    # Full-file safety copy for rollback.
    $safety = Join-Path $ScriptDir "YBH-$Room-$stamp.merge-bak"
    [System.IO.File]::Copy($TargetJson, $safety, $true)
    Write-TipLog "SAFETY_BACKUP=$safety"

    $overwritten = 0
    $keptMaster = 0
    $skippedNoTarget = 0
    $skippedField = 0

    try {
        $ctxT = @{}
        Find-TipsEntries -Root $t.Object -Out $ctxT
        $targetEntries = $ctxT['Entries']
        if ($null -eq $targetEntries -or $targetEntries.Count -eq 0) {
            throw "Target tips count is 0; abort."
        }

        $backupTipsProp = $b.Object.PSObject.Properties['Tips']
        if ($null -eq $backupTipsProp -or $null -eq $backupTipsProp.Value) {
            throw "Backup contains no Tips array."
        }
        $backupArr = @($backupTipsProp.Value)
        if ($backupArr.Count -eq 0) { throw "Backup tips count is 0; abort." }

        $backupKeysProp = $b.Object.PSObject.Properties['Keys']
        $backupKeys = if ($null -ne $backupKeysProp -and $null -ne $backupKeysProp.Value) { @($backupKeysProp.Value) } else { @() }

        if ($UseText) {
            # ---- text-level: replace only the 13 scalar values inside each tips object ----
            $pattern = '"' + [regex]::Escape($TIPS_GUID) + '"\s*:\s*\{([^{}]*)\}'
            $regex = New-Object System.Text.RegularExpressions.Regex($pattern, [System.Text.RegularExpressions.RegexOptions]::Singleline)
            $matches = $regex.Matches($t.Text)
            if ($matches.Count -eq 0) { throw "Text-level: no tips object literals found in target." }

            $sb = New-Object System.Text.StringBuilder
            $pos = 0
            $n = [Math]::Min($matches.Count, $backupArr.Count)
            for ($i = 0; $i -lt $n; $i++) {
                $m = $matches[$i]
                [void]$sb.Append($t.Text.Substring($pos, $m.Index - $pos))
                $inner = $m.Groups[1].Value
                $bObj = $backupArr[$i]
                foreach ($field in $WHITELIST) {
                    $bp = $bObj.PSObject.Properties[$field]
                    if ($null -eq $bp) { continue }
                    $val = $bp.Value
                    if ($field -eq 'IsAttachSettingsEnabled' -and $val -eq $true) {
                        $skippedField++
                        Write-TipLog ("WARN IsAttachSettingsEnabled backup=true skipped (index={0})" -f $i)
                        continue
                    }
                    $inner = Replace-JsonScalar -Text $inner -Field $field -Literal (ConvertTo-JsonLiteral $val)
                }
                $off = $m.Groups[1].Index - $m.Index
                $newFull = $m.Value.Substring(0, $off) + $inner + $m.Value.Substring($off + $m.Groups[1].Length)
                [void]$sb.Append($newFull)
                $pos = $m.Index + $m.Length
                $overwritten++
            }
            if ($matches.Count -gt $backupArr.Count) {
                $keptMaster = $matches.Count - $backupArr.Count
                Write-TipLog ("WARN {0} target tips kept master default (no backup counterpart)." -f $keptMaster)
            }
            if ($backupArr.Count -gt $matches.Count) {
                $skippedNoTarget = $backupArr.Count - $matches.Count
                Write-TipLog ("WARN {0} backup tips skipped (no target counterpart)." -f $skippedNoTarget)
            }
            [void]$sb.Append($t.Text.Substring($pos))
            [System.IO.File]::WriteAllText($TargetJson, $sb.ToString(), $Utf8NoBom)
        } else {
            # ---- object-level (default): merge whitelist fields by location key ----
            $targetMap = @{}
            foreach ($e in $targetEntries) { $targetMap[$e.Key] = $e.Obj }
            $backupKeySet = @{}
            for ($i = 0; $i -lt $backupArr.Count; $i++) {
                $key = if ($i -lt $backupKeys.Count) { $backupKeys[$i] } else { "<index:$i>" }
                $backupKeySet[$key] = $true
                $bObj = $backupArr[$i]
                if (-not $targetMap.ContainsKey($key)) {
                    $skippedNoTarget++
                    Write-TipLog ("WARN backup-only tips skipped key={0}" -f $key)
                    continue
                }
                $tObj = $targetMap[$key]
                foreach ($field in $WHITELIST) {
                    $bp = $bObj.PSObject.Properties[$field]
                    if ($null -eq $bp) { continue }
                    $val = $bp.Value
                    if ($field -eq 'IsAttachSettingsEnabled') {
                        if ($val -eq $true) {
                            $skippedField++
                            Write-TipLog ("WARN keep IsAttachSettingsEnabled unchanged (backup=true) key={0}" -f $key)
                            continue
                        }
                        $val = $false
                    }
                    $tObj.$field = $val
                }
                $overwritten++
            }
            foreach ($e in $targetEntries) {
                if (-not $backupKeySet.ContainsKey($e.Key)) { $keptMaster++ }
            }
            if ($keptMaster -gt 0) {
                Write-TipLog ("WARN {0} target tips kept master default (no backup counterpart)." -f $keptMaster)
            }
            $outJson = $t.Object | ConvertTo-Json -Depth 100
            [System.IO.File]::WriteAllText($TargetJson, $outJson, $Utf8NoBom)
        }

        # Post-write verification: parseable and hit count > 0.
        $verify = Read-JsonFile -Path $TargetJson
        $ctxV = @{}
        Find-TipsEntries -Root $verify.Object -Out $ctxV
        $vEntries = $ctxV['Entries']
        if ($null -eq $vEntries -or $vEntries.Count -eq 0) {
            throw 'Post-write verification failed: no tips objects remain.'
        }
        Write-TipLog ('MERGE_OK overwritten={0} keptMaster={1} skippedNoTarget={2} skippedField={3} verifiedCount={4}' -f $overwritten, $keptMaster, $skippedNoTarget, $skippedField, $vEntries.Count)
    } catch {
        [System.IO.File]::Copy($safety, $TargetJson, $true)
        Write-TipLog ("ERROR: {0}; restored YBH.json from {1}" -f $_.Exception.Message, (Split-Path -Leaf $safety))
        exit 1
    }
}

# ---------------- dispatch ----------------
try {
    switch ($Mode) {
        'Backup'    { Invoke-Backup }
        'Merge'     { Invoke-Merge -UseText $false }
        'MergeText' { Invoke-Merge -UseText $true }
    }
} catch {
    Write-TipLog ("FATAL: {0}" -f $_.Exception.Message)
    exit 1
}
exit 0
