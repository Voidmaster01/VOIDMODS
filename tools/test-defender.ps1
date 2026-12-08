<#
  test-defender.ps1 - downloads a mod file and watches what Windows Defender does with it.

  HOW TO RUN (PowerShell 7, on Windows, from the repo folder)
    pwsh -NoProfile -File tools\test-defender.ps1 -Url https://github.com/.../SomeMod.dll [-Seconds 60]

  WHAT IT ANSWERS (the last line it prints)
    RESULT: BLOCKED       Defender took the file away or logged a detection for it.
    RESULT: NOT BLOCKED   Nothing happened here. This does NOT prove other PCs won't block it: Defender decides partly
                          with Microsoft's online ("cloud") check, and with different virus definitions every day.
    RESULT: CANNOT TEST   Defender's protection is off, or the download failed.

  WHAT IT NEEDS
    Windows with Defender as the antivirus, PowerShell 7 and an internet connection. It never RUNS or loads the file,
    and it never changes a Defender setting. A detection shows the usual Windows alert and stays in its history.

  HOW IT WORKS
    1. Reads Defender's status (is it watching files and downloads? is the cloud check on?).
    2. Downloads the file into a new, empty temporary folder.
    3. Marks it as "came from the internet", like a web browser does. Windows keeps that mark in a hidden extra part
       of the file called Zone.Identifier (zone 3 = internet).
    4. Asks Defender to scan it, then keeps checking: is the file still readable, and did Defender log a detection?
#>
param(
    [Parameter(Mandatory)][string]$Url,
    [int]$Seconds = 60
)
$ErrorActionPreference = 'Stop'
if (-not $Url.StartsWith('https://')) { Write-Output 'RESULT: CANNOT TEST (the link must start with https://)'; exit 2 }

# ---- 1. is there anything to test with? ----
try { $status = Get-MpComputerStatus; $pref = Get-MpPreference }
catch { Write-Output "RESULT: CANNOT TEST (Windows Defender can't be asked: $($_.Exception.Message))"; exit 2 }
if (-not $status.RealTimeProtectionEnabled -or -not $status.IoavProtectionEnabled) {
    Write-Output 'RESULT: CANNOT TEST (Defender is not watching files or downloads right now)'; exit 2
}
# MAPSReporting 0 = "cloud-delivered protection" is switched off.
$cloud = if ($pref.MAPSReporting -eq 0) { 'OFF' } else { 'on' }
Write-Output "Defender: watching files and downloads; cloud check $cloud; definitions from $($status.AntivirusSignatureLastUpdated)."

# ---- 2. download into a folder of its own ----
$name = [Uri]::UnescapeDataString(([Uri]$Url).Segments[-1])
if ($name -notmatch '^[A-Za-z0-9._-]+\.(dll|zip)$') { Write-Output 'RESULT: CANNOT TEST (not a plain .dll or .zip name)'; exit 2 }
$folder = Join-Path ([IO.Path]::GetTempPath()) ('defender-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $folder | Out-Null
$file = Join-Path $folder $name
$start = Get-Date
$blocked = $false
try { Invoke-WebRequest -Uri $Url -OutFile $file -UseBasicParsing }
catch {
    # Defender can stop the file while it is being written; Windows then says it "contains a virus".
    if ($_.Exception.Message -match 'virus|unwanted software') { $blocked = $true }
    else { Write-Output "RESULT: CANNOT TEST (download failed: $($_.Exception.Message))"; exit 2 }
}

# ---- 3. and 4. mark it as downloaded from the internet, scan, and watch ----
if (-not $blocked) {
    try {
        Set-Content -LiteralPath $file -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3`r`nHostUrl=$Url"
        Start-MpScan -ScanType CustomScan -ScanPath $folder
    }
    catch { Write-Output "Note: $($_.Exception.Message)" }
}
$until = (Get-Date).AddSeconds($Seconds)
$threats = @()
do {
    # a detection that names our test folder and happened after we started
    $threats = @(Get-MpThreatDetection -ErrorAction SilentlyContinue | Where-Object { $_.InitialDetectionTime -ge $start -and ($_.Resources -join ' ') -like "*$(Split-Path $folder -Leaf)*" })
    if ($threats.Count) { $blocked = $true }
    if (-not $blocked) {
        # opening the file for reading fails when Defender has removed or locked it
        try { [IO.File]::OpenRead($file).Dispose() } catch { $blocked = $true }
    }
    if (-not $blocked) { Start-Sleep -Seconds 5 }
} while (-not $blocked -and (Get-Date) -lt $until)

# ---- the answer ----
foreach ($t in $threats) {
    $what = (Get-MpThreat -ThreatID $t.ThreatID -ErrorAction SilentlyContinue).ThreatName
    Write-Output "Defender detected: $what"
}
# our own temporary folder: remove it (a file Defender already took is simply gone)
try { Remove-Item -Recurse -Force $folder } catch { Write-Output "Note: couldn't remove $folder" }
if ($blocked) { Write-Output 'RESULT: BLOCKED'; exit 1 }
Write-Output "RESULT: NOT BLOCKED (watched for $Seconds seconds; cloud check $cloud)"
exit 0
