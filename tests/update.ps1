$ErrorActionPreference = 'Stop'
$root = (New-Item -ItemType Directory (Join-Path $env:TEMP ('KorUpdate-'+[guid]::NewGuid()))).FullName
$exe = (Resolve-Path KorKEYB.exe).Path
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
$install = $assembly.GetType('SourceUpdates').GetMethod('Install',[Reflection.BindingFlags]'Static,NonPublic')
$version = $assembly.GetName().Version
# Exercise the actual .NET Framework runtime even when CI uses PowerShell Core.
if ($PSVersionTable.PSEdition -eq 'Core' -and $IsWindows) {
    & powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File $PSCommandPath
    if ($LASTEXITCODE) { throw 'Framework updater check failed' }
}
if ($PSVersionTable.PSEdition -eq 'Desktop') {
    Add-Type -AssemblyName System.Net.Http
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $compiler /nologo /reference:System.Net.Http.dll "/out:$root\ReportTest.exe" "$PSScriptRoot\ReportTest.cs"
    if ($LASTEXITCODE) { throw 'Report test compilation failed' }
    & "$root\ReportTest.exe" $exe
    if ($LASTEXITCODE) { throw 'Report check failed' }
    $create = $assembly.GetType('SourceUpdates').GetMethod('CreateClient',[Reflection.BindingFlags]'Static,NonPublic')
    $previous = [Net.ServicePointManager]::SecurityProtocol
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::SystemDefault
        $client = $create.Invoke($null,@())
        if ([Net.ServicePointManager]::SecurityProtocol -ne [Net.SecurityProtocolType]::Tls12) { throw 'TLS regression' }
        if ($client.DefaultRequestHeaders.UserAgent.ToString() -ne ('KorKEYB/'+$version.ToString(3))) { throw 'User agent' }
        $client.Dispose()
        Write-Output 'PASS Framework TLS 1.2 and user agent'
    } finally { [Net.ServicePointManager]::SecurityProtocol = $previous }
}
$zip = (Resolve-Path KorKEYB-windows.zip).Path
$bytes = [IO.File]::ReadAllBytes($zip)
$digest = 'sha256:' + (Get-FileHash $zip).Hash.ToLowerInvariant()
New-Item -ItemType Directory "$root/Data","$root/words","$root/Data/Sync","$root/Data/Devices" | Out-Null
$private = 'Data/Sync/base.snapshot','Data/Sync/test.json','Data/Devices/settings.ini','settings.ini','Data/statistics.json','Data/rules.json','Data/history.json','Data/daily.json','Data/undo-counts.json','Data/learning.txt','Data/applications.txt','Data/dictionary.txt'
$files = 'KorKEYB.exe','words/NOTICE.txt','words/ru.txt','words/uk.txt','words/en.txt'
foreach ($file in ($private + $files)) { [IO.File]::WriteAllText("$root/$file",'original') }
$rejected = $false
try { $install.Invoke($null,@($root,$bytes,'sha256:wrong',$version)) }
catch { $rejected = $true }
if (!$rejected) { throw 'Digest mismatch accepted' }
$lock = [IO.File]::Open("$root/words/uk.txt",'Open','Read','None')
$rejected = $false
try { $install.Invoke($null,@($root,$bytes,$digest,$version)) }
catch { $rejected = $true }
finally { $lock.Dispose() }
if (!$rejected) {throw 'Expected locked file failure'}
foreach ($file in $files) {
    if ([IO.File]::ReadAllText("$root/$file") -ne 'original') { throw "Rollback failed: $file" }
}
$install.Invoke($null,@($root,$bytes,$digest,$version))
foreach ($file in $files) {
    if ((Get-FileHash "$root/$file").Hash -ne (Get-FileHash $file).Hash) {throw "Install failed: $file"}
}
foreach ($file in $private) {
    if ([IO.File]::ReadAllText("$root/$file") -ne 'original') { throw "Personal file changed: $file" }
}
Write-Output "PASS $version digest, rollback, install and personal data"
$prepare=$assembly.GetType('LocalInstall').GetMethod('Prepare',[Reflection.BindingFlags]'Static,NonPublic')
$local=[string](Join-Path $root 'Local AppData\App').ToString()
$cloud=[string](Join-Path $root 'OneDrive\KorKEYB').ToString()
New-Item -ItemType Directory "$cloud\Data" | Out-Null
Copy-Item -LiteralPath "$root\words" -Destination $cloud -Recurse
Copy-Item -LiteralPath "$root\KorKEYB.exe" -Destination $cloud
$installed=$prepare.Invoke($null,@($cloud,$local))
if($installed -ne "$local\KorKEYB.exe" -or (Test-Path "$local\Data")) {throw 'Unexpected local copy'}
if([IO.File]::ReadAllText("$local\source.path") -ne $cloud) {throw 'Incorrect origin'}
$handle=[IO.File]::OpenRead($installed)
try {
    $free=[IO.File]::Open("$cloud\KorKEYB.exe",'Open','ReadWrite','None')
    $free.Dispose()
    if($prepare.Invoke($null,@($cloud,$local)) -ne $installed){throw 'Repeated launch'}
} finally {$handle.Dispose()}
$install.Invoke($null,@($local,$bytes,$digest,$version))
if([IO.File]::ReadAllText("$local\source.path") -ne $cloud) {throw 'Lost origin on update'}
$other=[string](Join-Path $root 'Laptop\OneDrive\KorKEYB').ToString()
New-Item -ItemType Directory (Split-Path $other) | Out-Null
Copy-Item -LiteralPath $cloud -Destination $other -Recurse
$null=$prepare.Invoke($null,@($other,$local))
if([IO.File]::ReadAllText("$local\source.path") -ne $other){throw 'Moved data directory'}
Write-Output "PASS local startup, unlocked distribution, independent update and moved OneDrive"
