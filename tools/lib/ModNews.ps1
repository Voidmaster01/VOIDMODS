# ModNews.ps1 - turns release notes into the short plain "news" text of a mod list entry.
#
# HOW TO USE IT
#   It only defines functions. add-mod.ps1 and check-updates.ps1 load it with a "dot":
#       . "$PSScriptRoot\lib\ModNews.ps1"
#   Needs PowerShell 7; Get-ReleaseNotes also needs internet.
#
# WHAT IT IS FOR
#   The Mod Menu shows each entry's "news" at the end of the game's WHAT'S NEW screen. For mods with "autoNews" on,
#   the text is copied from the GitHub release notes. Those are written in Markdown (a simple way of marking up text),
#   so the marks are taken out here, along with links, and the length is limited.

# Plain, short text from a longer one. -Markdown also removes Markdown marks and stops at the "Install" instructions.
function ConvertTo-NewsText {
    param([string]$Text, [switch]$Markdown)
    if (-not $Text) { return '' }
    $t = $Text -replace "`r", ''
    if ($Markdown) {
        # -replace uses "regular expressions" (patterns). (?s) lets . also match line breaks; .*? = as little as possible.
        $t = $t -replace '(?s)<!--.*?-->', ''                  # hidden comments
        $t = $t -replace '<[^>\n]{1,300}>', ''                 # HTML tags
        $t = $t -replace '!\[[^\]\n]*\]\([^)\n]*\)', ''        # pictures: ![name](address)
        $t = $t -replace '\[([^\]\n]*)\]\([^)\n]*\)', '$1'     # links: [words](address) -> words
        $t = $t -replace 'https?://\S+', ''                    # bare web addresses
        $t = $t -replace '\*\*|__|`', ''                       # bold and code marks
        $t = $t -replace '(?m)^[ \t]*#{1,6}[ \t]*', ''         # headings ((?m) = ^ means start of every line)
        $t = $t -replace '(?m)^([ \t]*)[*+][ \t]+', '$1- '     # list dots written as * or +
        $t = $t -replace '(?ms)^[ \t]*(Install|Installation)\b.*\z', ''   # install instructions and everything after
    }
    $t = $t -replace '[\x00-\x09\x0b-\x1f\x7f]', ' '           # no control characters (line breaks stay)
    $t = ($t -replace '[ \t]+(?=\n)', '' -replace '\n{3,}', "`n`n").Trim()
    $lines = $t -split "`n"
    if ($lines.Count -gt 25) { $t = ($lines[0..24] -join "`n") + "`n..." }
    if ($t.Length -gt 1200) { $t = $t.Substring(0, 1200).TrimEnd() + '...' }
    return $t
}

# The notes of the GitHub release a download link belongs to, as news text. '' when the link isn't a GitHub release
# or the release has no notes. Throws when GitHub can't be asked.
function Get-ReleaseNotes([string]$Url) {
    if ($Url -notmatch '^https://github\.com/([A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+)/releases/download/([^/]+)/') { return '' }
    $headers = @{ 'User-Agent' = 'voidmods-update-check'; 'Accept' = 'application/vnd.github+json' }
    if ($env:GITHUB_TOKEN) { $headers['Authorization'] = "Bearer $($env:GITHUB_TOKEN)" }
    $release = Invoke-RestMethod "https://api.github.com/repos/$($Matches[1])/releases/tags/$($Matches[2])" -Headers $headers
    return ConvertTo-NewsText "$($release.body)" -Markdown
}
