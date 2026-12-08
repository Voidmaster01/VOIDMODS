<#
  add-mod.ps1 - approves a mod for the Mod Menu: adds it to (or updates it in) registry\mods.json.

  HOW TO RUN (PowerShell 7, from the repo folder), AFTER you have checked the mod and its source code:
    pwsh -NoProfile -File tools\add-mod.ps1 -Url https://github.com/someone/theirmod/releases/download/v1.0/TheirMod.dll `
         -About "One line about what it does" -Page https://github.com/someone/theirmod
    Then commit registry\mods.json and push it (GitHub Desktop). Players see the change the next time the Mod Menu
    checks the list (GitHub can take up to 5 minutes to show the new file).
  A listed mod's newer releases are normally picked up by the daily check (tools\check-updates.ps1). Run this again
  when that check HOLDS a release (also your own: ModConfigs, Voidcons, ModMenu), or to list it without waiting:
  the list holds the fingerprint of one exact file.

  OPTIONS
    -Url       the direct download link of the .dll or .zip (a GitHub release asset link). Required.
               A .zip may hold the .dll plus readme, default config, pictures and sounds. The tool reads it as data,
               works out where each file goes (lib\ModZip.ps1 explains the rules) and writes that plan into the list.
    -About     one line shown under the mod's name.
    -Page      a web page about the mod (its repo or release page).
    -News:"- text"  (keep the colon, or a text starting with a dash is read as an option) what is new in this version, written by you. Shown in the game under WHAT'S NEW. Wins over -AutoNews.
    -AutoNews  from now on copy this mod's news from its GitHub release notes (also by the daily check). Only for
               mods whose notes you trust: nobody reads them before players see them.
    -NoAutoNews  turn that off again.
    -DefenderBlocks    Windows Defender tries to block this download: FOMPU marks the mod with a warning triangle.
               It stays on for later versions until you turn it off. This tool also tests the download with this PC's Defender
               (tools\test-defender.ps1): a block switches the mark on. A pass never switches it off, because another PC may
               still block the file.
    -DefenderAllows    turn that mark off again.
    -Name -Version -Author -Id -Requires   normally read from the DLL itself; give them only to override.

  WHAT IT NEEDS
    PowerShell 7 and an internet connection. It never RUNS the downloaded mod: it only reads it as data.

  HOW IT WORKS
    1. Downloads the DLL or zip into a new, empty temporary folder.
    2. Computes its SHA-256 fingerprint (Get-FileHash). For a zip: finds the one .dll in it, takes only that out (to
       read it), and makes the install plan; files it won't install are listed as "ignored".
    3. Reads the mod's [MelonInfo] (id, version, author) and [MelonAdditionalDependencies] (what it needs) from the
       DLL's metadata with System.Reflection.Metadata, the .NET library for reading compiled code without loading it.
    4. On Windows, downloads the file once more with tools\test-defender.ps1 to see what Defender does (about a minute).
    5. Writes the entry into registry\mods.json (replacing an older entry with the same id) and shows it.
#>
param(
    [Parameter(Mandatory)][string]$Url,
    [string]$About = '',
    [string]$Page = '',
    [string]$Name = '',
    [string]$Version = '',
    [string]$Author = '',
    [string]$Id = '',
    [string[]]$Requires = $null,
    [string]$News = '',
    [switch]$AutoNews,
    [switch]$NoAutoNews,
    [switch]$DefenderBlocks,
    [switch]$DefenderAllows
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot          # the repo folder is one level above tools\
$listPath = Join-Path $repo 'registry\mods.json'

if (-not $Url.StartsWith('https://')) { Write-Output 'The -Url must start with https://'; exit 1 }
# The file name is the last part of the link ("TheirMod.dll"). Uri.Segments splits the link at each "/".
$fileName = [Uri]::UnescapeDataString(([Uri]$Url).Segments[-1])
if ($fileName -notmatch '^[A-Za-z0-9._-]+\.(dll|zip)$') { Write-Output "The link must end in a plain .dll or .zip file name (got '$fileName')."; exit 1 }
$isZip = $fileName -like '*.zip'      # -like ignores upper/lower case, like the name check above

# ---- 1. Download into a new empty folder (downloaded files are untrusted, so they get their own folder) ----
$tmp = Join-Path ([IO.Path]::GetTempPath()) ('add-mod-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $tmp | Out-Null
$dll = Join-Path $tmp $fileName
Write-Output "Downloading $Url"
Invoke-WebRequest -Uri $Url -OutFile $dll -UseBasicParsing

# ---- 2. Fingerprint (of the downloaded file: the whole zip for a zip) ----
$sha = (Get-FileHash -Algorithm SHA256 $dll).Hash.ToLowerInvariant()

# A zip: find the mod DLL inside and take it out into the temp folder; everything below reads THAT file. The plan needs
# the mod's id (for the installed file name), which is in the DLL, so the zip is read twice: once with a stand-in
# name to get the DLL, once more with the real id.
. (Join-Path $PSScriptRoot 'lib/ModScan.ps1')    # the dot loads the functions from that file
. (Join-Path $PSScriptRoot 'lib/ModZip.ps1')
$plan = $null
$zipAsset = $dll
if ($isZip) {
    $dll = Join-Path $tmp 'the-mod-inside.dll'
    try {
        $null = Get-ModZipPlan -ZipPath $zipAsset -Id 'Mod' -DllOut $dll
        $realId = if ($Id) { $Id } else { (Get-ModScan -Path $dll).Id }
        $plan = Get-ModZipPlan -ZipPath $zipAsset -Id $realId -DllOut $dll
    }
    catch { Write-Output "This zip can't be listed: $($_.Exception.Message)."; exit 1 }
}

# ---- 3. Read [MelonInfo] and [MelonAdditionalDependencies] / [MelonOptionalDependencies] from the metadata ----
# An attribute's arguments are stored as a "blob" of bytes: 01 00 (a marker), then each argument. A text argument is
# its length followed by its UTF-8 bytes (length FF = no text / null). This function reads one such text at $pos
# ([ref] lets the function move the caller's position forward).
function Read-SerString([byte[]]$b, [ref]$pos) {
    $first = $b[$pos.Value]
    if ($first -eq 0xFF) { $pos.Value++; return $null }
    # The length uses 1, 2 or 4 bytes; the top bits of the first byte say which (-band = bitwise AND, -shl = shift left).
    if (($first -band 0x80) -eq 0) { $len = $first; $pos.Value += 1 }
    elseif (($first -band 0xC0) -eq 0x80) { $len = (($first -band 0x3F) -shl 8) -bor $b[$pos.Value + 1]; $pos.Value += 2 }
    else { $len = (($first -band 0x1F) -shl 24) -bor ($b[$pos.Value + 1] -shl 16) -bor ($b[$pos.Value + 2] -shl 8) -bor $b[$pos.Value + 3]; $pos.Value += 4 }
    $s = [Text.Encoding]::UTF8.GetString($b, $pos.Value, $len)
    $pos.Value += $len
    return $s
}

$info = $null; $deps = @(); $game = $null
$stream = [IO.File]::OpenRead($dll)
try {
    $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
    $md = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
    foreach ($h in $md.GetAssemblyDefinition().GetCustomAttributes()) {
        $ca = $md.GetCustomAttribute($h)
        # The attribute's constructor points (through a "member reference") to its type; we only need the type name.
        if ($ca.Constructor.Kind -ne 'MemberReference') { continue }
        $parent = $md.GetMemberReference([Reflection.Metadata.MemberReferenceHandle]$ca.Constructor).Parent
        if ($parent.Kind -ne 'TypeReference') { continue }
        $type = $md.GetString($md.GetTypeReference([Reflection.Metadata.TypeReferenceHandle]$parent).Name)
        $blob = $md.GetBlobBytes($ca.Value)
        $pos = 2   # skip the 01 00 marker
        switch ($type) {
            'MelonInfoAttribute' {
                # MelonInfo(Type, name, version, author, downloadLink): the Type is stored as its name (text too).
                $null = Read-SerString $blob ([ref]$pos)
                $info = [pscustomobject]@{ Name = (Read-SerString $blob ([ref]$pos)); Version = (Read-SerString $blob ([ref]$pos)); Author = (Read-SerString $blob ([ref]$pos)) }
            }
            { $_ -eq 'MelonAdditionalDependenciesAttribute' -or $_ -eq 'MelonOptionalDependenciesAttribute' } {
                # Both kinds count as "needs": VOIDMODS declare theirs as OPTIONAL since the dependency checker (shared\VoidDeps.cs)
                # takes over; an older mod may still use the hard kind. params string[]: a 4-byte count, then that many texts.
                $count = [BitConverter]::ToInt32($blob, $pos); $pos += 4
                $deps = @($deps) + @(for ($i = 0; $i -lt $count; $i++) { Read-SerString $blob ([ref]$pos) })
            }
            'MelonGameAttribute' { $null = Read-SerString $blob ([ref]$pos); $game = Read-SerString $blob ([ref]$pos) }
        }
    }
    $pe.Dispose()
}
catch { Write-Output "Couldn't read the mod's details from the DLL ($($_.Exception.Message)); give -Id -Version -Author yourself." }
finally { $stream.Dispose() }

if (-not $info -and -not ($Id -and $Version)) { Write-Output 'This DLL has no [MelonInfo], so it is probably not a MelonLoader mod. Stopped.'; exit 1 }
if ($game -and $game -ne 'FNAF Online Multiplayer') { Write-Output "WARNING: this mod says it is for the game '$game', not FNAF Online Multiplayer." }

# The -options win over what the DLL says ("if ($Id) { $Id } else { ... }" picks the first one that is set).
$entry = [ordered]@{
    id       = $(if ($Id) { $Id } else { $info.Name })
    name     = $(if ($Name) { $Name } elseif ($Id) { $Id } else { $info.Name })
    author   = $(if ($Author) { $Author } else { "$($info.Author)" })
    version  = $(if ($Version) { $Version } else { $info.Version })
    about    = $About
    file     = $fileName
    url      = $Url
    sha256   = $sha
    zip      = $null
    requires = @($(if ($null -ne $Requires) { $Requires } else { $deps }) | Where-Object { $_ })
    page     = $Page
    autoNews = $false
    news     = ''
    warnings = @()
    defenderBlocks = $false
}

# ---- 4. Note what this approved file can do (before anything is written), for check-updates.ps1 ----
$scan = $null
try { $scan = Get-ModScan -Path $dll }
catch { Write-Output "WARNING: no footprint ($($_.Exception.Message)); every later update of this mod will be held." }
if ($plan) {
    $entry.zip = [ordered]@{ dll = $plan.Dll; extras = @($plan.Extras) }
    # The extra files join the footprint, so a new or renamed extra in a later version is HELD by the daily check.
    if ($scan) { $scan.Footprint = @($scan.Footprint + (Get-ModZipFootprint $plan) | Sort-Object) }
    Write-Output ''
    Write-Output "ZIP: the mod DLL '$($plan.Dll.from)' will be installed as '$($plan.Dll.to)'."
    foreach ($x in $plan.Extras) { Write-Output "     also installed: $($x.from) -> Mods\$($x.to -replace '/', '\')" }
    foreach ($x in $plan.Ignored) { Write-Output "     NOT installed:  $x" }
}
else { $entry.Remove('zip') }    # a plain .dll has no install plan: leave the field out of the list
# Why an antivirus program might warn about this file (shown in FOMPU). See Get-ModWarnings in lib\ModScan.ps1.
$entry.warnings = @(if ($scan) { Get-ModWarnings -Footprint $scan.Footprint -Signed $scan.Signed } else { 'The file could not be inspected.' })

# ---- 5. Write the list ----
if (Test-Path $listPath) { $list = Get-Content $listPath -Raw | ConvertFrom-Json }
else { New-Item -ItemType Directory -Force (Split-Path $listPath) | Out-Null; $list = [pscustomobject]@{ format = 1; mods = @() } }
# Keep every other mod; an entry with the same id is replaced. The new entry keeps the old one's -About/-Page when
# they weren't given this time, so updating a mod only needs -Url.
$old = @($list.mods | Where-Object { $_.id -eq $entry.id })
if ($old.Count) {
    if (-not $About) { $entry.about = $old[0].about }
    if (-not $Page) { $entry.page = $old[0].page }
}

# The Defender mark stays as it was unless -DefenderBlocks / -DefenderAllows says otherwise.
$entry.defenderBlocks = [bool]($DefenderBlocks -or ($old.Count -and $old[0].defenderBlocks -and -not $DefenderAllows))
# Try the download against this PC's Windows Defender. It runs as its own PowerShell, so its "exit" can't end this
# script. Only a block changes anything ($IsWindows is a built-in true/false of PowerShell 7).
if ($IsWindows) {
    Write-Output 'Testing the download with Windows Defender (about a minute)...'
    $test = @(& pwsh -NoProfile -File (Join-Path $PSScriptRoot 'test-defender.ps1') -Url $Url)
    $test | Write-Output
    if ($test -contains 'RESULT: BLOCKED' -and -not $DefenderAllows) { $entry.defenderBlocks = $true }
}

# The news switch stays as it was unless -AutoNews / -NoAutoNews says otherwise.
. (Join-Path $PSScriptRoot 'lib/ModNews.ps1')
$entry.autoNews = [bool]($AutoNews -or ($old.Count -and $old[0].autoNews -and -not $NoAutoNews))
# Which news text: yours (-News); else the old one if this is still the very same file and the switch wasn't just
# turned on; else the release notes if the switch is on; else none (the game then says "Updated to version X.").
# $PSBoundParameters lists the options that were actually typed, so -News '' can clear the text.
if ($PSBoundParameters.ContainsKey('News')) { $entry.news = ConvertTo-NewsText $News }
elseif ($old.Count -and $old[0].sha256 -eq $sha -and $old[0].news -and -not $AutoNews) { $entry.news = $old[0].news }
elseif ($entry.autoNews) {
    try { $entry.news = Get-ReleaseNotes $Url }
    catch { Write-Output "WARNING: couldn't read the release notes ($($_.Exception.Message)); no news text this time." }
}
$mods = @($list.mods | Where-Object { $_.id -ne $entry.id }) + [pscustomobject]$entry
$list.mods = @($mods | Sort-Object id)
# ConvertTo-Json: -Depth 5 so nested lists are written out in full; the file is saved as UTF-8 without a BOM.
[IO.File]::WriteAllText($listPath, ($list | ConvertTo-Json -Depth 8) + "`n", [Text.UTF8Encoding]::new($false))

if ($scan) { Save-ModFootprint -RegistryDir (Join-Path $repo 'registry') -Scan $scan -Id $entry.id -Sha256 $sha }

Remove-Item -Recurse -Force $tmp   # our own temporary folder from step 1
Write-Output ''
Write-Output $(if ($old.Count) { "UPDATED $($entry.id): $($old[0].version) -> $($entry.version)" } else { "ADDED $($entry.id) $($entry.version)" })
[pscustomobject]$entry | Format-List | Out-String | Write-Output
Write-Output "Now commit registry\mods.json and registry\footprints\$(Get-SafeId $entry.id).json and push them."
