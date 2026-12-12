<#
  build.ps1 - builds one VOIDMOD from this repo into the game's Mods folder.

  HOW TO RUN (PowerShell 7, game closed):
    pwsh -NoProfile -File build.ps1 -Mod Voidcons              builds Voidcons\*.cs into <game>\Mods\, named
                                                               Voidcons-<mod version>-<game version>.dll
                                                               (e.g. Voidcons-1.2.1-0.9.73.dll)
    pwsh -NoProfile -File build.ps1 -Mod ModConfigs -Out x.dll  builds somewhere else (a test build)
    pwsh -NoProfile -File build-all.ps1                         builds every mod, in the right order

  WHAT IT NEEDS
    - PowerShell 7 (it ships Roslyn, Microsoft's C# compiler, as a library this script calls).
    - The .NET 6 runtime (C:\Program Files\dotnet\shared\Microsoft.NETCore.App\6.0.x).
    - The game with MelonLoader installed and started once (that generates MelonLoader\Il2CppAssemblies).
    - Where the game is: the -Game option, or the FOMP_GAME environment variable, or a file game-path.txt next to
      this script holding the folder. game-path.txt is in .gitignore, so your own folder names never reach GitHub.

  WHAT IT DOES
    1. Collects the libraries a mod can use: .NET, MelonLoader, the game's generated code, and (for every mod
       except ModConfigs itself) the installed ModConfigs DLL, the shared config hub that VOIDMODS build on.
    2. Parses every .cs file in the mod's folder.
    3. Embeds the files in <Mod>\Resources\ into the DLL (and, for ModConfigs only, branding\voidmod.png: ModConfigs
       shows the logo for every VOIDMOD, so the other mods don't need their own copy).
    4. Compiles in memory and only writes the DLL if the build succeeded (a failed build never breaks a working mod).
    5. When building into Mods: older copies of the same mod under another name go to the Recycle Bin.
#>
param(
    [Parameter(Mandatory)][string]$Mod,
    [string]$Game = '',
    [string]$Out = ''
)
$ErrorActionPreference = 'Stop'

# ---- Find the game folder: -Game, then FOMP_GAME, then game-path.txt ----
if (-not $Game) { $Game = $env:FOMP_GAME }
if (-not $Game -and (Test-Path "$PSScriptRoot\game-path.txt")) { $Game = (Get-Content "$PSScriptRoot\game-path.txt" -Raw).Trim() }
if (-not $Game -or -not (Test-Path "$Game\MelonLoader\Il2CppAssemblies")) {
    Write-Output "Can't find the game. Put the game folder in game-path.txt next to build.ps1 (MelonLoader must have run once)."
    exit 1
}
$modDir = Join-Path $PSScriptRoot $Mod
if (-not (Test-Path $modDir)) { Write-Output "No folder '$Mod' in the repo."; exit 1 }

# ---- The DLL's name: <Mod>-<mod version>-<game version>.dll (Voidmaster01, 2026-11-28; "FOMP" prefix dropped 2026-12-12) ----
# Example: Voidcons-1.2.1-0.9.73.dll. That way anyone can see which mod version a file is and which game build it was
# made for. (Files made before 2026-12-12 still say "-FOMP0.9.71-test2" and keep working everywhere.)
# The mod version is the 3rd text in the mod's [assembly: MelonInfo(typeof(...), "Name", "1.1.0", "Author")] line.
# Regex: MelonInfo\( = the text "MelonInfo(", [^"]*"[^"]*" skips up to and over the name, then ("([^"]+)") captures
# the next quoted text (the version) as group 1.
$version = $null
foreach ($cs in Get-ChildItem "$modDir\*.cs") {
    $m = [regex]::Match((Get-Content $cs.FullName -Raw), 'MelonInfo\([^"]*"[^"]*"\s*,\s*"([^"]+)"')
    if ($m.Success) { $version = $m.Groups[1].Value; break }
}
if (-not $version) { Write-Output "No [assembly: MelonInfo(...)] line with a version in $Mod\*.cs."; exit 1 }

# The game version is stored as plain text inside the game's globalgamemanagers file, e.g. "0.9.71-alpha (test 2)"
# or "0.9.7-alpha". It becomes "0.9.71-test2" / "0.9.71-test" (test 1 says just "(test)") / "0.9.7".
function Get-GameTag([string]$gameDir) {
    $file = Get-ChildItem "$gameDir\*_Data\globalgamemanagers" | Select-Object -First 1
    if (-not $file) { return 'unknown' }
    # Latin1 turns every byte into one character, so the text can be searched like a string.
    $text = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($file.FullName))
    $m = [regex]::Match($text, '(\d+\.\d+(?:\.\d+)?)-alpha(?: \(test(?: (\d+))?\))?')
    if (-not $m.Success) { return 'unknown' }
    $tag = $m.Groups[1].Value
    if ($m.Value -match '\(test') { $tag += '-test' + $m.Groups[2].Value } # "(test 2)" -> -test2, "(test)" -> -test
    return $tag
}
$fileName = "$Mod-$version-$(Get-GameTag $Game).dll"
$intoMods = -not $Out          # building straight into the game's Mods folder (not a test build elsewhere)
if ($intoMods) { $Out = "$Game\Mods\$fileName" }

# The installed ModConfigs, whatever its name: "ModConfigs.dll" (old style) or "ModConfigs-<version>-<game version>.dll" (older ones: "...-FOMP<game version>.dll").
# Regex: ^ModConfigs = starts with it, (-\d[^\\]*)? = optionally "-" + a version and the rest, \.dll$ = ends in .dll.
function Get-ModFiles([string]$dir, [string]$name) {
    Get-ChildItem "$dir\$name*.dll" -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match "^$([regex]::Escape($name))(-\d[^\\]*)?\.dll$" }
}

# ---- 1. Libraries ----
# The newest installed .NET 6 runtime folder (Sort-Object on the version number, then take the last one).
$runtime = Get-ChildItem 'C:\Program Files\dotnet\shared\Microsoft.NETCore.App' -Directory |
    Where-Object { $_.Name -like '6.*' } | Sort-Object { [version]$_.Name } | Select-Object -Last 1
if (-not $runtime) { Write-Output 'The .NET 6 runtime is not installed.'; exit 1 }
$dlls = @(Get-ChildItem "$($runtime.FullName)\*.dll") + @(Get-ChildItem "$Game\MelonLoader\net6\*.dll") + @(Get-ChildItem "$Game\MelonLoader\Il2CppAssemblies\*.dll")
if ($Mod -ne 'ModConfigs') {
    # the newest installed copy (LastWriteTime) if, for some reason, there are several
    $hub = Get-ModFiles "$Game\Mods" 'ModConfigs' | Sort-Object LastWriteTime | Select-Object -Last 1
    if (-not $hub) { Write-Output 'Build ModConfigs first (build-all.ps1 does that).'; exit 1 }
    $dlls += $hub
}
# Keep only real .NET libraries; GetAssemblyName fails on plain Windows DLLs and try/catch skips those.
$managed = foreach ($dll in $dlls) { try { [void][Reflection.AssemblyName]::GetAssemblyName($dll.FullName); $dll.FullName } catch { } }
$references = [Microsoft.CodeAnalysis.MetadataReference[]]@($managed | ForEach-Object { [Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile($_) })

# ---- 2. Source files (the file path is passed along so errors name the file) ----
# Every mod also gets the files in the repo's shared\ folder (the dependency checker, VoidDeps.cs, and WebFetch.cs):
# each mod carries its own copy, because the checker must work even when the mod it needs is missing.
$trees = foreach ($cs in (@(Get-ChildItem "$modDir\*.cs") + @(Get-ChildItem "$PSScriptRoot\shared\*.cs" -ErrorAction SilentlyContinue))) {
    [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText((Get-Content $cs.FullName -Raw), $null, $cs.FullName)
}

# ---- 3. Embedded files ("manifest resources"), read at runtime with Assembly.GetManifestResourceStream(name) ----
# A ResourceDescription needs a function that opens the file; [Func[IO.Stream]] turns a script block into one.
$files = @(Get-ChildItem "$modDir\Resources\*" -File -ErrorAction SilentlyContinue)
if ($Mod -eq 'ModConfigs' -and (Test-Path "$PSScriptRoot\branding\voidmod.png")) { $files += Get-Item "$PSScriptRoot\branding\voidmod.png" }
$resources = [System.Collections.Generic.List[Microsoft.CodeAnalysis.ResourceDescription]]::new()
foreach ($f in $files) {
    $path = $f.FullName
    $open = [Func[IO.Stream]]{ [IO.File]::OpenRead($path) }.GetNewClosure()   # GetNewClosure keeps this loop's $path
    $resources.Add([Microsoft.CodeAnalysis.ResourceDescription]::new($f.Name, $open, $true))
}

# ---- 4. Compile in memory, then write ----
# Settings: a library (DLL), release optimization, and "unsafe" allowed because some game functions in the
# references use raw pointers (byte*).
$options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::DynamicallyLinkedLibrary)
$options = $options.WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release).WithAllowUnsafe($true)
$compilation = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create($Mod, [Microsoft.CodeAnalysis.SyntaxTree[]]@($trees), $references, $options)
$pe = [IO.MemoryStream]::new()
# Emit's 5th setting is the list of embedded files; $null means "default" for the others.
$result = $compilation.Emit($pe, $null, $null, $null, $resources, $null, $null, $null, $null, $null, [Threading.CancellationToken]::None)
$result.Diagnostics | Where-Object { $_.Severity -ge 'Warning' } | ForEach-Object { $_.ToString() }
if (-not $result.Success) { exit 1 }
[IO.File]::WriteAllBytes($Out, $pe.ToArray())
"Built $Out" + $(if ($files.Count) { " (embedded: $(($files | ForEach-Object Name) -join ', '))" } else { '' })

# ---- 5. Only one copy of the mod in Mods ----
# MelonLoader loads EVERY .dll in Mods, so an older copy under another name (ModConfigs.dll,
# ModConfigs-1.0.0-FOMP0.9.7.dll...) would load twice. Those go to the Recycle Bin (not deleted for good).
if ($intoMods) {
    Add-Type -AssemblyName Microsoft.VisualBasic
    foreach ($old in Get-ModFiles "$Game\Mods" $Mod) {
        if ($old.FullName -eq (Get-Item $Out).FullName) { continue }
        [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile($old.FullName, 'OnlyErrorDialogs', 'SendToRecycleBin')
        "Moved the older copy $($old.Name) to the Recycle Bin"
    }
}
