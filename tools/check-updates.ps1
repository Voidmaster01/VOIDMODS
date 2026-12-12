<#
  check-updates.ps1 - looks for new versions of the mods in registry\mods.json and checks them for new risky code.

  HOW TO RUN (PowerShell 7, from the repo folder)
    pwsh -NoProfile -File tools\check-updates.ps1                 report only: changes nothing
    pwsh -NoProfile -File tools\check-updates.ps1 -Publish        also writes passing updates into the list (files only)
    pwsh -NoProfile -File tools\check-updates.ps1 -Id Voidcons -Candidate .\New.dll     check one local file
  GitHub runs the -Publish form every day by itself (.github\workflows\check-updates.yml), on a throw-away
  machine of GitHub's, so downloaded mods never touch your PC. The workflow then commits and pushes the list.

  WHAT IT NEEDS
    PowerShell 7 and internet. On GitHub it uses the GITHUB_TOKEN variable, so GitHub doesn't limit its questions.

  HOW IT WORKS, per listed mod
    1. Asks GitHub for the releases of the SAME repository the approved download comes from.
    2. Looks for a .dll or .zip of this mod whose fingerprint differs from the approved one, and downloads it into a
       new, empty temporary folder. The file is only READ (lib\ModScan.ps1), never run. From a zip only the one mod
       DLL is taken out, and the install plan is made again (lib\ModZip.ps1): a new or renamed extra file in the zip
       counts as "new" and HOLDS the update. A mod listed as a .dll that now comes as a .zip (or the other way round)
       is HELD too, because the files an installed copy needs would change.
    3. The update PASSES only if all of this is true:
         same mod name and author, a higher version, made for this game, same game build in the file name,
         no new needed mods, nothing that can't be inspected, and its footprint contains nothing new.
       Anything else - also any error - is HELD for Voidmaster01 to look at. Nothing is published for a held update.

  EXIT CODE (the number a script ends with): 0 = nothing needs you, 2 = something was held or a check failed.
  GitHub marks a run with exit code 2 as failed and sends a mail about it.

  WHAT A PASS DOES NOT MEAN
    It does not prove the new version is harmless (see the notes in lib\ModScan.ps1) and nobody has tried it in
    the game.
#>
param(
    [switch]$Publish,
    [string]$Id = '',
    [string]$Candidate = '',
    [string]$RegistryDir = ''
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib/ModScan.ps1')
. (Join-Path $PSScriptRoot 'lib/ModNews.ps1')
. (Join-Path $PSScriptRoot 'lib/ModZip.ps1')
if (-not $RegistryDir) { $RegistryDir = Join-Path (Split-Path -Parent $PSScriptRoot) 'registry' }
$listPath = Join-Path $RegistryDir 'mods.json'
$list = Get-Content $listPath -Raw | ConvertFrom-Json

$report = [Collections.Generic.List[string]]::new()
$held = 0
function Add-Line([string]$s) { $script:report.Add($s); Write-Output $s }

# Questions to GitHub's API. @{...} is a "hashtable" (name = value pairs), here the request's headers.
function Get-Releases([string]$repo) {
    $headers = @{ 'User-Agent' = 'voidmods-update-check'; 'Accept' = 'application/vnd.github+json' }
    if ($env:GITHUB_TOKEN) { $headers['Authorization'] = "Bearer $($env:GITHUB_TOKEN)" }
    return @(Invoke-RestMethod "https://api.github.com/repos/$repo/releases?per_page=50" -Headers $headers | ForEach-Object { $_ })
}

# The game build in a file name, always written "FOMP<game>" so old and new names compare equal:
# "FOMP0.9.71-test2" out of "Mod-1.2.0-FOMP0.9.71-test2.dll" (old style) AND out of "Mod-1.2.0-0.9.71-test2.dll" (new style,
# void 2026-12-12); '' when the name says nothing about the game build (e.g. "WhosThere.zip").
# Regex: -\d+(\.\d+)+ = the mod version, then "-", an optional FOMP, then the game version (2 or 3 numbers, maybe -test2)
# captured as group 1, and (?=\.(dll|zip)$) = it must be the end of the name (a look-ahead: checked, not consumed).
function Get-GameBuild([string]$file) {
    $m = [regex]::Match($file, '-\d+(?:\.\d+)+-(?:FOMP)?(\d+\.\d+(?:\.\d+)?(?:-test\d*)?)(?=\.(?:dll|zip)$)')
    if ($m.Success) { return 'FOMP' + $m.Groups[1].Value } else { return '' }
}

# Version text -> [version] object that can be compared; $null when it isn't a plain number version.
function ConvertTo-Ver([string]$s) {
    $v = $null
    if ([version]::TryParse(($s -replace '[-+ ].*$', '').TrimStart('v', 'V'), [ref]$v)) { return $v }
    return $null
}

# The gate: returns the list of reasons to HOLD (an empty list = pass).
function Test-Update($entry, $record, $scan, [string]$fileName) {
    $why = @()
    if (-not $record -or $record.sha256 -ne $entry.sha256) { $why += 'no saved footprint for the approved file, so there is nothing to compare with' }
    if ($scan.Id -cne $entry.id) { $why += "it calls itself '$(Format-Safe $scan.Id)', not '$($entry.id)'" }
    if ($scan.Author -cne $entry.author) { $why += "author changed to '$(Format-Safe $scan.Author)'" }
    if ($scan.Game -cne 'FNAF Online Multiplayer') { $why += "made for another game: '$(Format-Safe "$($scan.Game)")'" }
    $new = ConvertTo-Ver $scan.Version; $old = ConvertTo-Ver $entry.version
    if (-not $new -or -not $old -or $new -le $old) { $why += "version '$(Format-Safe $scan.Version)' is not higher than $($entry.version)" }
    if ((Get-GameBuild $fileName) -ne (Get-GameBuild $entry.file)) { $why += "the game build in the file name changed ('$(Get-GameBuild $entry.file)' -> '$(Get-GameBuild $fileName)')" }
    foreach ($r in $scan.Requires) { if (@($entry.requires) -notcontains $r) { $why += "needs a new mod: $(Format-Safe $r)" } }
    $why += $scan.Blockers
    if ($record) {
        # -cnotcontains = "the old list does not contain this exact line"
        foreach ($line in $scan.Footprint) { if (@($record.footprint) -cnotcontains $line) { $why += "new: $line" } }
    }
    return @($why)
}

# Checks one downloaded or local file against its list entry, reports it, and publishes it if asked and clean.
# $path = the downloaded file (the whole zip for a zip); $scanPath = the mod DLL to read (the same file, or the one
# taken out of the zip); $plan = the zip's install plan, or $null for a plain .dll.
function Invoke-Check($entry, [string]$path, [string]$scanPath, $plan, [string]$fileName, [string]$url, [string]$notes) {
    $recordPath = Join-Path $RegistryDir "footprints/$(Get-SafeId $entry.id).json"
    $record = if (Test-Path $recordPath) { Get-Content $recordPath -Raw | ConvertFrom-Json } else { $null }
    $scan = Get-ModScan -Path $scanPath
    if ($plan) { $scan.Footprint = @($scan.Footprint + (Get-ModZipFootprint $plan) | Sort-Object) }
    $why = @(Test-Update $entry $record $scan $fileName)
    if ($why.Count) {
        $script:held++
        Add-Line "- **HELD** $($entry.id) $($entry.version) -> $(Format-Safe $scan.Version) ($(Format-Safe $fileName)):"
        foreach ($w in $why) { Add-Line "    - ``$(Format-Safe $w)``" }
        return
    }
    Add-Line "- **PASSED** $($entry.id) $($entry.version) -> $($scan.Version): nothing new compared with the approved version."
    if ($Publish -and $url) {
        $sha = (Get-FileHash -Algorithm SHA256 $path).Hash.ToLowerInvariant()   # of the very file that was scanned
        $entry.version = $scan.Version; $entry.file = $fileName; $entry.url = $url; $entry.sha256 = $sha
        $entry.requires = @($scan.Requires)
        # The install plan belongs to the zip: set for a zip, removed for a plain .dll.
        if ($plan) { $entry | Add-Member -NotePropertyName zip -NotePropertyValue ([pscustomobject]@{ dll = [pscustomobject]$plan.Dll; extras = @($plan.Extras | ForEach-Object { [pscustomobject]$_ }) }) -Force }
        else { $entry.PSObject.Properties.Remove('zip') }
        # The old news described the old version. Mods with the autoNews switch get the new release's notes; others get
        # none, and the game says "Updated to version X." (Add-Member -Force adds the field if the entry lacks it.)
        $news = if ($entry.autoNews -eq $true) { ConvertTo-NewsText $notes -Markdown } else { '' }
        $entry | Add-Member -NotePropertyName news -NotePropertyValue $news -Force
        # The reasons belong to the new file, so they are worked out again.
        $entry | Add-Member -NotePropertyName warnings -NotePropertyValue @(Get-ModWarnings -Footprint $scan.Footprint -Signed $scan.Signed) -Force
        $entry.page = $url -replace '/releases/download/([^/]+)/.*$', '/releases/tag/$1'
        [IO.File]::WriteAllText($listPath, ($list | ConvertTo-Json -Depth 8) + "`n", [Text.UTF8Encoding]::new($false))
        Save-ModFootprint -RegistryDir $RegistryDir -Scan $scan -Id $entry.id -Sha256 $sha
        Add-Line "    - written into the list"
    }
}

Add-Line "## Mod update check ($(if ($Publish) { 'publishing passes' } else { 'report only' }))"

if ($Candidate) {
    $entry = $list.mods | Where-Object { $_.id -eq $Id }
    if (-not $entry) { Write-Output "No mod '$Id' in the list."; exit 1 }
    $cand = (Resolve-Path $Candidate).Path
    $plan = $null; $scanPath = $cand
    if ($cand -like '*.zip') {
        # A local zip: take the DLL out into a new empty folder of its own and make the plan from it.
        $candDir = Join-Path ([IO.Path]::GetTempPath()) ('modcand-' + [guid]::NewGuid().ToString('N')); New-Item -ItemType Directory $candDir | Out-Null
        $scanPath = Join-Path $candDir 'the-mod-inside.dll'
        try { $plan = Get-ModZipPlan -ZipPath $cand -Id $entry.id -DllOut $scanPath }
        catch { Add-Line "- **HELD** $($entry.id): the zip can't be used: $(Format-Safe $_.Exception.Message)"; $held++ }
    }
    if ($scanPath -ne $cand -and -not $plan) { }   # the zip was refused above; nothing more to check
    else { Invoke-Check $entry $cand $scanPath $plan (Split-Path $Candidate -Leaf) '' '' }
}
else {
    $tmpRoot = Join-Path ([IO.Path]::GetTempPath()) ('modcheck-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory $tmpRoot | Out-Null
    foreach ($entry in @($list.mods | Where-Object { -not $Id -or $_.id -eq $Id })) {
        try {
            # The repository is part of the approved link: https://github.com/<owner>/<repo>/releases/download/<tag>/<file>
            if ($entry.url -notmatch '^https://github\.com/([A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+)/releases/download/([^/]+)/') {
                $held++; Add-Line "- **HELD** $($entry.id): its link isn't a GitHub release, so updates can't be looked up."; continue
            }
            $repo = $Matches[1]; $tag = $Matches[2]
            $listedZip = $entry.file -like '*.zip'
            $releases = Get-Releases $repo
            $current = $releases | Where-Object { $_.tag_name -eq $tag } | Select-Object -First 1
            # The same file can sit in several releases (ModMenu-Beta and FULL-Beta). Look at the release the mod is
            # listed from FIRST, so the duplicate check below keeps that release's link.
            $releases = @($releases | Where-Object { $_.tag_name -eq $tag }) + @($releases | Where-Object { $_.tag_name -ne $tag })
            $seen = @{}; $found = @()
            foreach ($rel in $releases) {
                # Pre-releases (betas) only count when the approved version is itself a pre-release.
                if ($rel.draft -or ($rel.prerelease -and -not $current.prerelease)) { continue }
                foreach ($a in $rel.assets) {
                    if ($a.name -notmatch ('^' + [regex]::Escape((Get-SafeId $entry.id)) + '(-\d[A-Za-z0-9.\-_]*)?\.(dll|zip)$')) { continue }
                    if ($a.digest -eq "sha256:$($entry.sha256)" -or ($a.digest -and $seen[$a.digest])) { continue }
                    if ($a.digest) { $seen[$a.digest] = $true }
                    if ($a.size -gt 50MB) { $held++; Add-Line "- **HELD** $($entry.id): $(Format-Safe $a.name) is bigger than 50 MB."; continue }
                    $dir = Join-Path $tmpRoot ([guid]::NewGuid().ToString('N')); New-Item -ItemType Directory $dir | Out-Null
                    $path = Join-Path $dir $a.name
                    Invoke-WebRequest $a.browser_download_url -OutFile $path -UseBasicParsing
                    # A zip: only the one mod DLL is taken out (to read it) and the install plan is made; a zip that can't
                    # be used makes the whole check for this mod fail, which is HELD below.
                    $plan = $null; $scanPath = $path
                    if ($a.name -like '*.zip') {
                        $scanPath = Join-Path $dir 'the-mod-inside.dll'
                        try { $plan = Get-ModZipPlan -ZipPath $path -Id $entry.id -DllOut $scanPath }
                        catch {
                            # A zip that can't be used only matters when the approved kind IS a zip; next to a good .dll
                            # of a .dll mod it is just noted, so it can't stop that .dll from being judged.
                            if ($listedZip) { $held++; Add-Line "- **HELD** $($entry.id): $(Format-Safe $a.name) can't be used: $(Format-Safe $_.Exception.Message)." }
                            else { Add-Line "- $($entry.id): ignoring $(Format-Safe $a.name) (a zip that can't be used: $(Format-Safe $_.Exception.Message))." }
                            continue
                        }
                    }
                    $scan = Get-ModScan -Path $scanPath
                    $v = ConvertTo-Ver $scan.Version; $have = ConvertTo-Ver $entry.version
                    if ($v -and $have -and $v -le $have) {
                        # An old release is simply old. But a DIFFERENT file at the approved link is worth a look.
                        if ($a.browser_download_url -eq $entry.url) { $held++; Add-Line "- **HELD** $($entry.id): the file at the approved link was replaced without a higher version." }
                        continue
                    }
                    $found += [pscustomobject]@{ Version = $v; Path = $path; ScanPath = $scanPath; Plan = $plan; Zip = [bool]$plan; Name = $a.name; Url = $a.browser_download_url; Notes = "$($rel.body)" }
                }
            }
            if (-not $found.Count) { Add-Line "- $($entry.id) $($entry.version): no newer version."; continue }
            # Only the newest candidate of the SAME kind (.dll or .zip) as the approved one counts; a release that has
            # both is fine, the listed kind wins. A newer version that only comes in the other kind is HELD.
            $same = @($found | Where-Object { $_.Zip -eq $listedZip })
            if (-not $same.Count) {
                $held++; Add-Line "- **HELD** $($entry.id): a newer version exists, but only as a $(if ($listedZip) { '.dll' } else { '.zip' }) while the approved one is a $(if ($listedZip) { '.zip' } else { '.dll' }). Approve it by hand (tools\add-mod.ps1)."
                continue
            }
            $best = $same | Sort-Object Version -Descending | Select-Object -First 1
            Invoke-Check $entry $best.Path $best.ScanPath $best.Plan $best.Name $best.Url $best.Notes
        }
        catch { $held++; Add-Line "- **CHECK FAILED** $($entry.id): $(Format-Safe $_.Exception.Message)" }
    }
    Remove-Item -Recurse -Force $tmpRoot    # our own temporary folder
}

# On GitHub this variable names a file; text written there is shown on the run's page.
if ($env:GITHUB_STEP_SUMMARY) { Add-Content $env:GITHUB_STEP_SUMMARY ($report -join "`n") }
if ($held) { exit 2 }
exit 0
