<#
  build-fompu.ps1 - builds FOMPU (the Mod Menu as a separate Windows app) into FOMPU\bin\FOMPU.exe.

  HOW TO RUN (PowerShell 7):   pwsh -NoProfile -File build-fompu.ps1 [-Out some\place\FOMPU.exe]

  WHAT IT NEEDS
    PowerShell 7 (it ships Roslyn, Microsoft's C# compiler, as a library this script calls). No game and no .NET SDK:
    the app is built against the .NET Framework 4.x that every Windows 10/11 PC already has, so players install nothing.

  WHAT IT DOES
    1. Collects the .NET Framework libraries the app uses (windows, drawing, zip, JSON).
    2. Compiles every FOMPU\*.cs together with ModMenu\ZipInstall.cs. That last file is the SAME one the in-game Mod Menu
       uses, so the zip rules exist in one copy only.
    3. Writes the .exe only if the build succeeded (a failed build never overwrites a working app).
#>
param([string]$Out = '')
$ErrorActionPreference = 'Stop'
$fw = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path "$fw\System.Windows.Forms.dll")) { Write-Output 'The .NET Framework 4.x was not found.'; exit 1 }
if (-not $Out) { $Out = Join-Path $PSScriptRoot 'FOMPU\bin\FOMPU.exe' }

# 1. libraries (the framework's own files; Roslyn only reads them to know what exists)
$names = 'mscorlib', 'System', 'System.Core', 'System.Windows.Forms', 'System.Drawing', 'System.IO.Compression', 'System.IO.Compression.FileSystem', 'System.Web.Extensions'
$refs = [Microsoft.CodeAnalysis.MetadataReference[]]@($names | ForEach-Object { [Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile("$fw\$_.dll") })

# 2. sources: the app's files plus the shared zip rules from the game's Mod Menu
$files = @(Get-ChildItem "$PSScriptRoot\FOMPU\*.cs") + @(Get-Item "$PSScriptRoot\ModMenu\ZipInstall.cs")
$trees = foreach ($f in $files) { [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($f.FullName), $null, $f.FullName) }
$options = [Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::WindowsApplication)   # a window app: no console box
$compilation = [Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('FOMPU', [Microsoft.CodeAnalysis.SyntaxTree[]]@($trees), $refs, $options)

# 3. write only on success
$ms = [IO.MemoryStream]::new()
$result = $compilation.Emit($ms, $null, $null, $null, $null, $null, $null, $null, $null, $null, [Threading.CancellationToken]::None)
if (-not $result.Success) {
    $result.Diagnostics | Where-Object { $_.Severity -eq 'Error' } | ForEach-Object { Write-Output $_.ToString() }
    exit 1
}
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
[IO.File]::WriteAllBytes($Out, $ms.ToArray())
Write-Output "Built $Out"
