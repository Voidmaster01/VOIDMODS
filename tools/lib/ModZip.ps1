# ModZip.ps1 - reads a mod's .zip release as DATA and works out where each file would go (the "install plan").
#
# HOW TO USE IT
#   It only defines functions. Another script loads it with a "dot" (which runs the file inside that script):
#       . "$PSScriptRoot\lib\ModZip.ps1"
#       $plan = Get-ModZipPlan -ZipPath .\Mod.zip -Id 'WhosThere' -DllOut .\scratch\the-mod.dll
#   Needs PowerShell 7 and lib\ModScan.ps1 loaded first (it provides Get-SafeId and Format-Safe).
#   Nothing in the zip is ever run, and nothing is unpacked except the one mod DLL, which is written to -DllOut so
#   lib\ModScan.ps1 can read it.
#
# WHY THE TOOLS WORK THE PLAN OUT, NOT THE GAME
#   Mod authors pack their zips in different ways ("Mods/Thing.dll", "Thing-1.0/Thing.dll", a loose Thing.dll with a
#   readme next to it...). This file looks at the zip ONCE, when Voidmaster01 approves it (add-mod.ps1) or when the daily
#   check finds an update, and writes the result into registry\mods.json as a list of "from this name in the zip, to
#   that place in the Mods folder". The game's Mod Menu (ModMenu\ZipInstall.cs) only FOLLOWS that list and re-checks every
#   path in it, so what was approved is exactly what is installed. The rules below are the same ones ZipInstall.cs enforces.
#
# THE RULES (void, 2026-12-06: find the DLL, put it in Mods, readme and defaults next to it, drop everything else)
#   1. Only files count. A file whose type is not on the allowed list (programs, scripts, archives, .pdb ...) is DROPPED
#      and listed as ignored. A name with ".." or ":" or a path starting with "/" makes the whole zip refused.
#   2. If every file sits in one top folder ("Thing-1.0/..."), that wrapper folder is removed. A leading folder called
#      "Mods" is removed too: it means "this goes in the Mods folder", never "extract into the game's main folder"
#      (that folder holds the loader and the game itself, so nothing is ever written there).
#   3. Exactly ONE .dll in the zip: the mod. It is installed as <safe id>.dll, whatever it is called inside the zip.
#   4. Every other kept file goes under the Mods folder: a loose file (readme.md) goes into Mods\<safe id>\, a file in a
#      folder keeps its folder (ConnectionAudio\connect.wav -> Mods\ConnectionAudio\connect.wav, next to the mod).
#      Nothing is ever placed directly in Mods\ except the mod DLL, and never in Mods\Disabled. The folder names
#      Disabled, UserData, UserLibs, Plugins and MelonLoader are reserved: files there are dropped, not installed.
#      If the zip has a top-level "Mods" folder, a folder BESIDE it (a layout meant for the game's main folder, e.g.
#      "ConnectionAudio/" next to "Mods/") is dropped too, with the reason shown, instead of being moved into Mods
#      where the mod would not look for it. The author should put such folders inside Mods/ in the zip.
#   5. Size limits: 200 files, 50 MB per file, 100 MB in all (counted as unpacked).
#   When a player already has a file of the same name (a changed sound, a config) the game keeps THEIR file; only
#   readme and text files (.md .txt) are replaced. That is a game-side rule (ZipInstall.cs), noted here for completeness.

# File types that may come out of a zip besides the mod DLL: documents, settings and pictures/sounds. No programs.
$script:ZipExtraTypes = @('.md', '.txt', '.json', '.cfg', '.ini', '.toml', '.xml', '.wav', '.ogg', '.mp3', '.flac', '.png', '.jpg', '.jpeg', '.gif', '.bmp')

# Windows' reserved device names: a file or folder called CON, NUL, COM1 ... (with or without an extension) is trouble.
$script:ZipReserved = '^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(\..*)?$'

# True when one name part (a file or folder name) is plain and safe: starts with a letter/digit/_, then letters,
# digits . _ - and spaces, at most 100 characters, doesn't end in "." or space, isn't a reserved device name.
# Regex: ^ = start, [..] = one allowed character, {0,99} = up to 99 more, $ = end; -cnotmatch = "does not match".
function Test-SafeSegment([string]$s) {
    if ($s -cnotmatch '^[A-Za-z0-9_][A-Za-z0-9._ -]{0,99}$') { return $false }
    if ($s -match '[. ]$') { return $false }
    if ($s -match $script:ZipReserved) { return $false }
    return $true
}

# Reads the zip and returns the plan, or THROWS a plain sentence saying why the zip is refused.
#   -DllOut  where to write the one mod DLL (so it can be scanned); the plan holds its fingerprint.
# The plan: Dll = @{ from; to; sha256 }, Extras = @( @{ from; to } ... ), Ignored = @( 'name (why)' ... ).
function Get-ModZipPlan {
    param([Parameter(Mandatory)][string]$ZipPath, [Parameter(Mandatory)][string]$Id, [Parameter(Mandatory)][string]$DllOut)

    $safeId = Get-SafeId $Id
    if (-not $safeId -or -not (Test-SafeSegment $safeId)) { throw "the mod name '$Id' can't be turned into a safe file name" }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($ZipPath)    # opens the zip for READING only
    try {
        $ignored = [Collections.Generic.List[string]]::new()
        $files = [Collections.Generic.List[object]]::new()   # kept files: from (name in zip), parts (path pieces), entry
        $seen = @{}
        foreach ($e in $zip.Entries) {
            $from = $e.FullName -replace '\\', '/'          # zip names may use \ or /; treat both as folder marks
            if ($from.EndsWith('/')) { continue }            # a folder entry: nothing to install
            if ($from.StartsWith('/') -or $from.Contains(':') -or ($from -split '/') -contains '..' -or ($from -split '/') -contains '.' -or $from -match '[\x00-\x1f]') {
                throw "the zip holds a suspicious file name ('$(Format-Safe $from)')"
            }
            if ($seen.ContainsKey($from.ToLowerInvariant())) { throw "the zip holds two files that differ only in upper/lower case ('$(Format-Safe $from)')" }
            $seen[$from.ToLowerInvariant()] = $true
            $ext = [IO.Path]::GetExtension($from).ToLowerInvariant()
            if ($ext -ne '.dll' -and $script:ZipExtraTypes -notcontains $ext) { $ignored.Add("$(Format-Safe $from) (file type not allowed)"); continue }
            $files.Add([pscustomobject]@{ From = $from; Parts = @($from -split '/'); Entry = $e; Ext = $ext; InMods = $false })
        }

        # Rule 2: remove one wrapper folder shared by every file, then a leading "Mods" folder.
        if ($files.Count -and -not ($files | Where-Object { $_.Parts.Count -lt 2 })) {
            $first = $files[0].Parts[0]
            if (-not ($files | Where-Object { $_.Parts[0] -cne $first })) { foreach ($f in $files) { $f.Parts = @($f.Parts[1..($f.Parts.Count - 1)]) } }
        }
        $hasModsFolder = [bool]($files | Where-Object { $_.Parts.Count -ge 2 -and $_.Parts[0] -ieq 'Mods' })
        foreach ($f in $files) {
            if ($f.Parts.Count -ge 2 -and $f.Parts[0] -ieq 'Mods') { $f.Parts = @($f.Parts[1..($f.Parts.Count - 1)]); $f.InMods = $true }
        }

        # Rule 3: exactly one DLL.
        $dlls = @($files | Where-Object { $_.Ext -eq '.dll' })
        if ($dlls.Count -eq 0) { throw 'the zip holds no .dll, so there is no mod in it' }
        if ($dlls.Count -gt 1) { throw "the zip holds $($dlls.Count) .dll files ($((($dlls | ForEach-Object { Format-Safe $_.From }) -join ', '))); a mod zip may hold only one" }

        # Rule 5 (count): 200 files at most.
        if ($files.Count -gt 200) { throw "the zip holds $($files.Count) usable files (the limit is 200)" }

        # Rule 4: where every other file goes.
        $extras = [Collections.Generic.List[object]]::new()
        $targets = @{ "$safeId.dll".ToLowerInvariant() = $true }
        foreach ($f in $files) {
            if ($f.Ext -eq '.dll') { continue }
            $parts = $f.Parts
            # A folder beside a top-level Mods/ folder was meant for somewhere else, so it is not guessed into Mods.
            if ($hasModsFolder -and -not $f.InMods -and $parts.Count -ge 2) { $ignored.Add("$(Format-Safe $f.From) (outside the Mods folder in the zip; put it inside Mods/)"); continue }
            if ($parts.Count -eq 1) { $parts = @($safeId, $parts[0]) }        # a loose file goes into its own folder
            $bad = @($parts | Where-Object { -not (Test-SafeSegment $_) })
            if ($bad.Count) { $ignored.Add("$(Format-Safe $f.From) (name not allowed: $(Format-Safe $bad[0]))"); continue }
            if (@('Disabled', 'UserData', 'UserLibs', 'Plugins', 'MelonLoader') -contains $parts[0]) { $ignored.Add("$(Format-Safe $f.From) (the folder name $(Format-Safe $parts[0]) is reserved)"); continue }
            $to = $parts -join '/'
            if ($targets.ContainsKey($to.ToLowerInvariant())) { throw "two files in the zip would go to the same place ('$(Format-Safe $to)')" }
            $targets[$to.ToLowerInvariant()] = $true
            $extras.Add([pscustomobject]@{ from = $f.From; to = $to; entry = $f.Entry })
        }

        # Rule 5 (sizes): counted as unpacked; the header's size is checked here, the game counts real bytes again.
        $total = [int64]$dlls[0].Entry.Length
        if ($dlls[0].Entry.Length -gt 50MB) { throw 'the mod .dll is bigger than 50 MB' }
        foreach ($x in $extras) {
            if ($x.entry.Length -gt 50MB) { throw "$(Format-Safe $x.from) is bigger than 50 MB" }
            $total += $x.entry.Length
        }
        if ($total -gt 100MB) { throw 'the zip unpacks to more than 100 MB' }

        # Unpack only the DLL, to read it. Entry.Open() gives a stream of the file's bytes.
        $in = $dlls[0].Entry.Open()
        try { $outFile = [IO.File]::Create($DllOut); try { $in.CopyTo($outFile) } finally { $outFile.Dispose() } } finally { $in.Dispose() }
        $sha = (Get-FileHash -Algorithm SHA256 $DllOut).Hash.ToLowerInvariant()
        if ((Get-Item $DllOut).Length -gt 50MB) { throw 'the mod .dll is bigger than 50 MB' }   # the real size, in case the header lied

        return [pscustomobject]@{
            Dll     = [ordered]@{ from = $dlls[0].From; to = "$safeId.dll"; sha256 = $sha }
            Extras  = @($extras | Sort-Object to | ForEach-Object { [ordered]@{ from = $_.from; to = $_.to } })
            Ignored = @($ignored)
        }
    }
    finally { $zip.Dispose() }
}

# The footprint lines for a plan's extra files, so a changed or added extra file HOLDS an automatic update
# (lib\ModScan.ps1 footprints work the same way: a line the approved version didn't have counts as new).
function Get-ModZipFootprint($plan) {
    return @($plan.Extras | ForEach-Object { "extra: $($_.to)" })
}
