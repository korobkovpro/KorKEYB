
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$testFolder = Join-Path $env:TEMP ('KorKEYB-test-' + [guid]::NewGuid())
New-Item -ItemType Directory -Path $testFolder | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'words') -Destination $testFolder -Recurse
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf = Join-Path (Split-Path $compiler) 'WPF'
$testExe = Join-Path $testFolder 'Replay.exe'
if (!(Test-Path "$root\obj\lexicon.zip")) { & "$root\Morphology\build.ps1" }
& $compiler /nologo /reference:System.IO.Compression.dll "/resource:$root\obj\lexicon.zip,lexicon.zip" /platform:x64 /target:exe /define:REPLAY /main:Keyboard /codepage:65001 /reference:System.Web.Extensions.dll /reference:System.Windows.Forms.dll "/reference:$wpf\UIAutomationClient.dll" "/reference:$wpf\UIAutomationTypes.dll" "/reference:$wpf\WindowsBase.dll" "/out:$testExe" "$PSScriptRoot\Replay.cs" "$root\Keyboard.cs" "$root\Activity.cs" "$root\Sync.cs" "$root\WordModel.cs" "$root\CaretWord.cs" "$root\Lexicon.cs" "$PSScriptRoot\Corpus.cs"
if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed' }
 & $testExe
if ($LASTEXITCODE) { throw "Regression test failed" }
