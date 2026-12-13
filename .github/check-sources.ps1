$ErrorActionPreference = 'Stop'
$report = [Collections.Generic.List[string]]::new()
$report.Add("## Sources $(Get-Date -Format yyyy-MM-dd)")
$report.Add('| Source | Reviewed | Current | Status |')
$report.Add('|---|---|---|---|')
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
foreach ($lang in 'en','ru','uk') {
    $hash = git hash-object --no-filters "words/$lang.txt"
    Compare-Upstream "FrequencyWords $lang" $hash "hermitdave/FrequencyWords/contents/content/2018/$lang/${lang}_50k.txt" sha
}
Compare-Upstream Hunspell 7.0.1 'aarondandy/WeCantSpell.Hunspell/releases/latest' tag_name
Compare-Upstream FlaUI v5.0.0 'FlaUI/FlaUI/releases/latest' tag_name
Compare-Upstream OopsLayout a828e79c65a44e1842d3f687bd28ea3af44e0522 'MnimiMi/OopsLayout/commits?per_page=1' sha
Compare-Upstream Switcher3way 49040bef9644abbcb932cda1cb87d34f2a43bca6 'WhisKeySwitch/Switcher3way/commits?per_page=1' sha
Compare-Upstream LibreOffice 79195b017e6d70151337856c59e7d13d311d6630 'LibreOffice/dictionaries/commits?per_page=1' sha
$report | Set-Content sources.md
$report | Add-Content $env:GITHUB_STEP_SUMMARY
if ($script:failed) { throw 'Some upstream checks failed' }
