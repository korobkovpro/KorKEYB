param([switch]$Run, [switch]$RichText)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$testFolder = Join-Path $env:TEMP ('KorKEYB-test-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $testFolder | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'words') -Destination $testFolder -Recurse
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf = Join-Path (Split-Path $compiler) 'WPF'
$testExe = Join-Path $testFolder 'Integration.exe'
if (!(Test-Path "$root\obj\lexicon.zip")) { & "$root\Morphology\build.ps1" }
& $compiler /nologo /reference:System.IO.Compression.dll "/resource:$root\obj\lexicon.zip,lexicon.zip" /platform:x64 /target:winexe /main:Integration /codepage:65001 /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll "/reference:$wpf\UIAutomationClient.dll" "/reference:$wpf\UIAutomationTypes.dll" "/reference:$wpf\WindowsBase.dll" "/out:$testExe" "$PSScriptRoot\Integration.cs" "$root\Keyboard.cs" "$root\Activity.cs" "$root\Sync.cs" "$root\WordModel.cs" "$root\CaretWord.cs" "$root\Lexicon.cs"
if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed' }
if ($Run) {
    $reportPath = Join-Path $testFolder 'result.txt'
    $process = Start-Process -FilePath $testExe -ArgumentList ('"' + $reportPath + '" ' + $(if ($RichText) { 'rich' } else { 'plain' })) -PassThru
    if (!$process.WaitForExit(35000)) { $process.Kill(); throw 'Test timed out' }
    $report = Get-Content -Raw -LiteralPath $reportPath
    $report
    if (!$report.StartsWith('PASS')) { throw 'Integration test failed' }
} else {
    $testExe
}
