# ModScan.ps1 - reads a mod DLL as DATA and lists everything in it that could matter for safety (its "footprint").
#
# HOW TO USE IT
#   It only defines functions. Another script loads it with a "dot" (which runs the file inside that script):
#       . "$PSScriptRoot\lib\ModScan.ps1"
#       $scan = Get-ModScan -Path some\Mod.dll
#   Needs PowerShell 7 (Windows or Linux). Nothing from the DLL is ever loaded or run.
#
# HOW IT WORKS
#   A .NET DLL contains tables ("metadata") naming every outside function it calls, every Windows function it imports,
#   every text constant and every embedded file. System.Reflection.Metadata reads those tables like reading a document.
#   The footprint is a list of short lines such as
#       call: System.IO.File.Delete         (the code can delete files)
#       native: user32.dll!MessageBoxW      (it calls into Windows directly)
#       text: https://example.com/x         (a web address written in the code)
#   Comparing the footprint of a new version with the footprint of the approved one shows what the update ADDS.
#
# WHAT IT CANNOT SEE (important)
#   A footprint says WHICH powerful functions are used, not WHAT FOR. A mod that may already delete files could start
#   deleting different files without any new line. Text can also be built piece by piece to hide it. So a clean
#   comparison lowers the risk; it does not prove a mod is harmless.

# Outside types whose use is worth listing: files, programs, network, Windows itself, and "reflection" (calling
# functions by their name as text, or loading more code, which can hide what a program really does).
# Regex: ^ = start of the name; (a|b) = a or b; (?!x) = "but not followed by x".
$script:SensitiveTypes = @(
    '^(System|Il2CppSystem)\.Diagnostics\.Process',
    '^(System|Il2CppSystem)\.IO\.(?!Path$|MemoryStream$|StringReader$|StringWriter$|TextReader$|TextWriter$)',
    '^(System|Il2CppSystem)\.Net\.',
    '^(System|Il2CppSystem)\.Reflection\.(?!\w+Attribute$)',
    '^(System|Il2CppSystem)\.Runtime\.(InteropServices|Loader)\.(?!\w+Attribute$)',
    '^(System|Il2CppSystem)\.Security\.(?!\w+Attribute$|Permissions\.)',
    '^(System|Il2CppSystem)\.(Activator|AppDomain|Environment|Type|Delegate)$',
    '^Microsoft\.Win32\.',
    '^UnityEngine\.(Networking\..+|Application|WWW)$',
    '^(Il2Cpp)?Unity\.(Netcode|Networking)\.',
    '^MelonLoader\.(MelonAssembly|MelonHandler|NativeLibrary|NativeUtils|Utils\.)',
    '^HarmonyLib\.(AccessTools|Traverse)'
)

# A watch list can't name every powerful class, so EVERY outside type the DLL refers to is listed too ("type: X"),
# except this short list of plainly harmless ones. A type the approved version never used therefore shows up as new.
$script:HarmlessTypes = '^System\.(Object|String|Boolean|Byte|Char|Int16|Int32|Int64|UInt32|UInt64|Single|Double|Decimal|Math|MathF|Array|Enum|ValueType|Void|Nullable`1|DateTime|TimeSpan|Exception|ArgumentException|InvalidOperationException|IDisposable|StringComparison|StringComparer|Action(`\d+)?|Func`\d+|Predicate`1|Collections\..+|Linq\.Enumerable|Text\.StringBuilder)$|Attribute(\+\w+)?$'

# Full name ("Namespace.Type", nested types as "Outer+Inner") of a type the DLL refers to.
function Get-TypeName($md, $handle) {
    if ($handle.Kind -eq 'TypeReference') {
        $t = $md.GetTypeReference([Reflection.Metadata.TypeReferenceHandle]$handle)
        $name = $md.GetString($t.Name)
        if ($t.ResolutionScope.Kind -eq 'TypeReference') { return (Get-TypeName $md $t.ResolutionScope) + '+' + $name }
        $ns = $md.GetString($t.Namespace)
        if ($ns) { return "$ns.$name" }
        return $name
    }
    if ($handle.Kind -eq 'TypeSpecification') {
        # A generic type such as List<string> is stored as a small byte code: 0x15 ("generic"), class/struct, the type.
        $spec = $md.GetTypeSpecification([Reflection.Metadata.TypeSpecificationHandle]$handle)
        $reader = $md.GetBlobReader($spec.Signature)
        if ($reader.ReadByte() -eq 0x15) {
            $null = $reader.ReadByte()
            return Get-TypeName $md $reader.ReadTypeHandle()
        }
    }
    return $null
}

# Makes text from an untrusted file safe to print: one line, no characters that GitHub or a terminal would act on.
function Format-Safe([string]$s) {
    $s = ($s -replace '[\x00-\x1f\x7f`]', ' ') -replace '::', ': :'
    if ($s.Length -gt 160) { $s = $s.Substring(0, 160) + '...' }
    return $s
}

function Get-ShortHash([byte[]]$bytes) {
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).Substring(0, 16).ToLowerInvariant()
}

# Reads the DLL and returns: Id, Version, Author, Game, Requires (from its Melon attributes), Footprint (sorted lines)
# and Blockers (things no automatic approval may ever accept). Throws when the file can't be read as a .NET DLL.
function Get-ModScan {
    param([Parameter(Mandatory)][string]$Path)

    # A HashSet keeps each line only once.
    $foot = [Collections.Generic.HashSet[string]]::new()
    $blockers = [Collections.Generic.List[string]]::new()
    $info = $null; $game = $null; $requires = @(); $signed = $false
    $stream = [IO.File]::OpenRead($Path)
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
        $md = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)

        # Does the file carry a certificate signature at all? (This does not check that the signature is a good one.)
        $signed = $pe.PEHeaders.PEHeader.CertificateTableDirectory.Size -gt 0

        # Code that is not pure .NET (machine code mixed in) can't be inspected this way at all.
        $cor = $pe.PEHeaders.CorHeader
        if (-not ($cor.Flags -band [Reflection.PortableExecutable.CorFlags]::ILOnly)) { $blockers.Add('contains machine code that cannot be inspected') }

        # ---- who it says it is ([MelonInfo], [MelonGame], needed mods) ----
        foreach ($h in $md.GetAssemblyDefinition().GetCustomAttributes()) {
            $ca = $md.GetCustomAttribute($h)
            if ($ca.Constructor.Kind -ne 'MemberReference') { continue }
            $type = Get-TypeName $md $md.GetMemberReference([Reflection.Metadata.MemberReferenceHandle]$ca.Constructor).Parent
            # An attribute's arguments are bytes; BlobReader reads them one by one (2 marker bytes first).
            $r = $md.GetBlobReader($ca.Value)
            if ($r.Length -lt 3) { continue }
            $null = $r.ReadUInt16()
            switch ($type) {
                'MelonLoader.MelonInfoAttribute' {
                    $null = $r.ReadSerializedString()          # the mod's main class
                    $info = [pscustomobject]@{ Id = $r.ReadSerializedString(); Version = $r.ReadSerializedString(); Author = $r.ReadSerializedString() }
                }
                'MelonLoader.MelonGameAttribute' { $null = $r.ReadSerializedString(); $game = $r.ReadSerializedString() }
                { $_ -in 'MelonLoader.MelonAdditionalDependenciesAttribute', 'MelonLoader.MelonOptionalDependenciesAttribute' } {
                    $count = $r.ReadInt32()
                    for ($i = 0; $i -lt $count; $i++) { $requires += $r.ReadSerializedString() }
                }
            }
        }

        # ---- other libraries it links to ----
        foreach ($h in $md.AssemblyReferences) { $null = $foot.Add('library: ' + (Format-Safe $md.GetString($md.GetAssemblyReference($h).Name))) }

        # ---- every outside type it refers to ----
        foreach ($h in $md.TypeReferences) {
            $type = Get-TypeName $md ([Reflection.Metadata.EntityHandle]$h)
            if ($type -cnotmatch $script:HarmlessTypes) { $null = $foot.Add('type: ' + (Format-Safe $type)) }
        }

        # ---- which functions it hooks with [HarmonyPatch(...)] (the target can be written as plain text) ----
        foreach ($h in $md.CustomAttributes) {
            $ca = $md.GetCustomAttribute($h)
            if ($ca.Constructor.Kind -ne 'MemberReference') { continue }
            $type = Get-TypeName $md $md.GetMemberReference([Reflection.Metadata.MemberReferenceHandle]$ca.Constructor).Parent
            if ($type -cne 'HarmonyLib.HarmonyPatch') { continue }
            # The attribute's bytes hold the target's names as text; everything unprintable becomes a space.
            $target = ([Text.Encoding]::UTF8.GetString($md.GetBlobBytes($ca.Value)) -replace '[^\x21-\x7e]+', ' ') -replace ', Version=[^ ]+( Culture=[^ ]+)?( PublicKeyToken=[^ ]+)?', ''
            $null = $foot.Add('patch: ' + (Format-Safe $target.Trim()))
        }

        # ---- sensitive outside functions it calls ----
        foreach ($h in $md.MemberReferences) {
            $member = $md.GetMemberReference($h)
            $type = Get-TypeName $md $member.Parent
            if (-not $type) { continue }
            foreach ($pattern in $script:SensitiveTypes) {
                # -cmatch = case-sensitive regex match
                if ($type -cmatch $pattern) { $null = $foot.Add('call: ' + (Format-Safe ($type + '.' + $md.GetString($member.Name)))); break }
            }
        }

        # ---- direct imports of Windows (native) functions ----
        foreach ($h in $md.MethodDefinitions) {
            $import = $md.GetMethodDefinition($h).GetImport()
            if ($import.Module.IsNil) { continue }
            $dll = $md.GetString($md.GetModuleReference($import.Module).Name)
            $null = $foot.Add('native: ' + (Format-Safe ($dll.ToLowerInvariant() + '!' + $md.GetString($import.Name))))
        }

        # ---- "calli": calling a raw memory address, a way to reach functions without naming them ----
        $rows = [Reflection.Metadata.Ecma335.MetadataReaderExtensions]::GetTableRowCount($md, [Reflection.Metadata.Ecma335.TableIndex]::StandAloneSig)
        for ($i = 1; $i -le $rows; $i++) {
            $sig = $md.GetStandaloneSignature([Reflection.Metadata.Ecma335.MetadataTokens]::StandaloneSignatureHandle($i))
            if ($sig.GetKind() -eq 'Method') { $null = $foot.Add('raw call (calli) used') }
        }

        # ---- text written in the code: web addresses, programs, sensitive folders, long encoded blocks ----
        $text = [Reflection.Metadata.Ecma335.MetadataTokens]::UserStringHandle(1)
        while (-not $text.IsNil) {
            $s = $md.GetUserString($text)
            if ($s -match '(https?|ftp|file|wss?)://|\b\d{1,3}(\.\d{1,3}){3}\b|powershell|cmd\.exe|\.(exe|bat|cmd|ps1|vbs|scr)\b|appdata|\\windows\\|startup|webhook|password|token|cookie|wallet') {
                $null = $foot.Add('text: ' + (Format-Safe $s))
            }
            elseif ($s.Length -ge 200 -and $s -match '^[A-Za-z0-9+/=\s]+$') {
                $null = $foot.Add('encoded block: ' + (Get-ShortHash ([Text.Encoding]::UTF8.GetBytes($s))))
            }
            $text = [Reflection.Metadata.Ecma335.MetadataReaderExtensions]::GetNextHandle($md, $text)
        }

        # ---- embedded files ----
        foreach ($h in $md.ManifestResources) {
            $res = $md.GetManifestResource($h)
            $name = Format-Safe $md.GetString($res.Name)
            if (-not $res.Implementation.IsNil) { $blockers.Add("resource $name lives in another file"); continue }
            $section = $pe.GetSectionData($cor.ResourcesDirectory.RelativeVirtualAddress)
            $reader = $section.GetReader([int]$res.Offset, $section.Length - [int]$res.Offset)
            $bytes = $reader.ReadBytes($reader.ReadInt32())          # a length, then the file's bytes
            $magic = if ($bytes.Length -ge 4) { [Convert]::ToHexString($bytes, 0, 4) } else { '' }
            if ($magic.StartsWith('4D5A')) { $blockers.Add("embedded program inside the DLL: $name") }
            # Pictures may change freely; any other embedded file is listed with its fingerprint, so a change shows.
            if ($magic -eq '89504E47' -or $magic.StartsWith('FFD8FF')) { $null = $foot.Add("picture: $name") }
            else { $null = $foot.Add("file: $name " + (Get-ShortHash $bytes)) }
        }
        $pe.Dispose()
    }
    finally { $stream.Dispose() }

    if (-not $info) { throw 'no [MelonInfo]: this is not a MelonLoader mod' }
    return [pscustomobject]@{
        Id = $info.Id; Version = $info.Version; Author = "$($info.Author)"; Game = $game
        Requires = @($requires | Where-Object { $_ })
        Footprint = @($foot | Sort-Object)
        Blockers = @($blockers)
        Signed = $signed
    }
}

# Turns a footprint into the short plain reasons an antivirus program might warn about the file. They go into the mod's
# entry in the list ("warnings"). FOMPU shows them for mods marked "defenderBlocks" (see add-mod.ps1). They say what the code CAN do, never that it is safe or harmful.
# It only READS footprint lines: adding a new kind of line there would make the daily check hold every next update.
function Get-ModWarnings {
    param([string[]]$Footprint, [bool]$Signed)
    $why = [Collections.Generic.List[string]]::new()
    # Windows functions the mod calls directly: name the system files they live in ("native: user32.dll!X" -> "user32").
    # -cmatch on a list keeps the matching lines; the regex captures the text between "native: " and ".dll!".
    $native = @($Footprint -cmatch '^native: ' | ForEach-Object { ($_ -replace '^native: ([^!]+?)(\.dll)?!.*$', '$1') } | Sort-Object -Unique)
    if ($native.Count) { $why.Add("Calls Windows directly ($($native -join ', ')).") }
    if ($Footprint -cmatch '^call: .*(UnityWebRequest(Texture|Multimedia)?\.(Get|Post|Put|GetTexture|GetAudioClip|\.ctor)|System\.Net\.|UnityEngine\.WWW\.)') { $why.Add('Can download from or send data to the internet.') }
    if ($Footprint -cmatch '^call: .*(LoadMelonAssembly|System\.Reflection\.Assembly\.Load|System\.Runtime\.Loader\.)') { $why.Add('Can load more program code while the game runs.') }
    if ($Footprint -cmatch '^call: .*System\.Diagnostics\.Process\.Start') { $why.Add('Can start other programs.') }
    if ($Footprint -cmatch '^call: Microsoft\.Win32\.') { $why.Add('Can use the Windows registry.') }
    if ($Footprint -ccontains 'raw call (calli) used') { $why.Add('Calls code by memory address, which hides what is called.') }
    if ($Footprint -cmatch '^call: .*System\.IO\.(File|Directory|FileSystemInfo|FileInfo|DirectoryInfo)\.Delete') { $why.Add('Can delete files.') }
    if (-not $Signed) { $why.Add('Not code-signed: no certificate says who made it (most mods are not).') }
    return @($why)
}

# The mod's id as a name that is safe for a file or folder on Windows (letters, digits . _ - only): "Who's There?" becomes
# "WhosThere". Used for the footprint file here, and for a zip mod's installed DLL and folders (lib\ModZip.ps1).
function Get-SafeId([string]$id) {
    return (($id -replace '[^A-Za-z0-9._-]', '') -replace '^[.\-]+', '')
}

# Saves the footprint of an APPROVED file next to the list. It must be saved at approval time: when a release asset is
# replaced later, the old file is gone and can't be scanned any more.
function Save-ModFootprint {
    param([Parameter(Mandatory)][string]$RegistryDir, [Parameter(Mandatory)]$Scan, [Parameter(Mandatory)][string]$Id, [Parameter(Mandatory)][string]$Sha256)
    $dir = Join-Path $RegistryDir 'footprints'
    New-Item -ItemType Directory -Force $dir | Out-Null
    $record = [ordered]@{ id = $Id; version = $Scan.Version; sha256 = $Sha256; footprint = @($Scan.Footprint) }
    [IO.File]::WriteAllText((Join-Path $dir "$(Get-SafeId $Id).json"), ($record | ConvertTo-Json -Depth 4) + "`n", [Text.UTF8Encoding]::new($false))
}
