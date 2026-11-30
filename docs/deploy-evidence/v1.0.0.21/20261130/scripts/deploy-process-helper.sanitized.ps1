param(
    [Parameter(Mandatory = $true)]
    [ValidateSet("IsRunning", "Snapshot", "WaitIds")]
    [string]$Mode,
    [string]$Name = "",
    [string]$TreeFile = ""
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

try {
    switch ($Mode) {
        "IsRunning" {
            if ([string]::IsNullOrWhiteSpace($Name)) { exit 2 }
            $escaped = $Name.Replace("'", "''")
            $process = Get-CimInstance Win32_Process -Filter "Name='$escaped'" -ErrorAction Stop | Select-Object -First 1
            if ($null -eq $process) { exit 1 }
            exit 0
        }
        "Snapshot" {
            if ([string]::IsNullOrWhiteSpace($Name) -or [string]::IsNullOrWhiteSpace($TreeFile)) { exit 2 }
            $escaped = $Name.Replace("'", "''")
            $all = @(Get-CimInstance Win32_Process -ErrorAction Stop)
            $queue = New-Object System.Collections.Generic.Queue[object]
            $seen = @{}
            foreach ($process in $all) {
                if ($process.Name -ieq $Name) {
                    $queue.Enqueue($process)
                    $seen[[int]$process.ProcessId] = $true
                }
            }
            while ($queue.Count -gt 0) {
                $parent = $queue.Dequeue()
                foreach ($child in $all) {
                    if ([int]$child.ParentProcessId -eq [int]$parent.ProcessId -and -not $seen.ContainsKey([int]$child.ProcessId)) {
                        $seen[[int]$child.ProcessId] = $true
                        $queue.Enqueue($child)
                    }
                }
            }
            $ids = @($seen.Keys | Sort-Object)
            Set-Content -LiteralPath $TreeFile -Value $ids -Encoding ASCII -ErrorAction Stop
            exit 0
        }
        "WaitIds" {
            if ([string]::IsNullOrWhiteSpace($TreeFile)) { exit 2 }
            $ids = @(Get-Content -LiteralPath $TreeFile -ErrorAction Stop)
            $alive = @($ids | Where-Object { Get-Process -Id ([int]$_) -ErrorAction SilentlyContinue })
            if ($alive.Count -eq 0) { exit 0 }
            exit 1
        }
    }
}
catch {
    exit 2
}
