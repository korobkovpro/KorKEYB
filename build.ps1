$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
& "$PSScriptRoot\Morphology\build.ps1"
$wpf = Join-Path (Split-Path $compiler) "WPF"
& $compiler /nologo /target:winexe "/resource:$PSScriptRoot\obj\lexicon.zip,lexicon.zip" /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Net.Http.dll /reference:System.IO.Compression.dll /reference:System.Web.Extensions.dll "/reference:$wpf\UIAutomationClient.dll" "/reference:$wpf\UIAutomationTypes.dll" "/reference:$wpf\WindowsBase.dll" "/out:$PSScriptRoot\KorKEYB.exe" "$PSScriptRoot\Program.cs" "$PSScriptRoot\LocalInstall.cs" "$PSScriptRoot\Activity.cs" "$PSScriptRoot\Sync.cs" "$PSScriptRoot\Diagnostics.cs" "$PSScriptRoot\Keyboard.cs" "$PSScriptRoot\WordModel.cs" "$PSScriptRoot\CaretWord.cs" "$PSScriptRoot\SourceUpdates.cs" "$PSScriptRoot\SourceReport.cs" "$PSScriptRoot\Lexicon.cs"
if ($LASTEXITCODE -ne 0) { throw 'KorKEYB compilation failed.' }
