$ErrorActionPreference = 'Stop'
$report = [Collections.Generic.List[string]]::new()
$report.Add("## Sources $(Get-Date -Format yyyy-MM-dd)")
function Add-Section($title) {
    $report.Add("")
    $report.Add("### $title")
    $report.Add('| Source | Reviewed | Current | Status |')
    $report.Add('|---|---|---|---|')
}
$script:failed = $false
function Compare-Upstream($label, $expected, $path, $field) {
    try {
        $result = Invoke-RestMethod "https://api.github.com/repos/$path" -Headers @{Authorization="Bearer $env:GH_TOKEN";'User-Agent'='KorKEYB-check'}
        $actual = [string](@($result)[0].$field)
        if ($actual -notmatch '^[a-zA-Z0-9.+_-]{1,80}$') {throw "Invalid response"}
        $state = if ($actual -ceq $expected) {'OK'} else {'Review'}
    } catch {
        $actual = '-'; $state = 'Unavailable'; $script:failed = $true
    }
    $report.Add("| $label | $expected | $actual | $state |")
}
Add-Section 'Program'
$version = [regex]::Match((Get-Content SourceUpdates.cs -Raw),'AssemblyVersion\("([0-9]+\.[0-9]+\.[0-9]+)\.0"\)').Groups[1].Value
Compare-Upstream KorKEYB "v$version" 'korobkovpro/KorKEYB/releases/latest' tag_name
Add-Section 'Frequency dictionaries'
foreach ($lang in 'en','ru','uk') {
    $hash = git hash-object --no-filters "words/$lang.txt"
    Compare-Upstream "FrequencyWords $lang" $hash "hermitdave/FrequencyWords/contents/content/2018/$lang/${lang}_50k.txt" sha
}
Add-Section 'Extended dictionaries'
$pin = [regex]::Match((Get-Content Morphology/build.ps1 -Raw),'LibreOffice/dictionaries/([a-f0-9]{40})').Groups[1].Value
if (!$pin) {throw 'Missing dictionary revision'}
foreach ($name in 'en/en_US','ru_RU/ru_RU','uk_UA/uk_UA') {
    foreach ($ext in 'dic','aff') {
        $path = "LibreOffice/dictionaries/contents/$name.$ext"
        try {
            $sha = (Invoke-RestMethod "https://api.github.com/repos/${path}?ref=$pin" -Headers @{Authorization="Bearer $env:GH_TOKEN";'User-Agent'='KorKEYB-check'}).sha
            if ($sha -notmatch '^[0-9a-f]{40}$') {throw 'Missing file'}
            Compare-Upstream "$name.$ext" $sha $path sha
        } catch {
            $report.Add("| $name.$ext | - | - | Unavailable |")
            $script:failed = $true
        }
    }
}
Compare-Upstream Hunspell 7.0.1 'aarondandy/WeCantSpell.Hunspell/releases/latest' tag_name
Add-Section 'Projects under review'
Compare-Upstream FlaUI v5.0.0 'FlaUI/FlaUI/releases/latest' tag_name
Compare-Upstream OopsLayout b3c97ed4b1d2a21b0fe48363e5cc45aa87016a3b 'MnimiMi/OopsLayout/commits?per_page=1' sha
Compare-Upstream Switcher3way b74e03b27c69e3b6c784d96d4de7a886f5d1ce3b 'WhisKeySwitch/Switcher3way/commits?per_page=1' sha

$report | Set-Content sources.md
$report | Add-Content $env:GITHUB_STEP_SUMMARY
if ($script:failed) { throw 'Some upstream checks failed' }
