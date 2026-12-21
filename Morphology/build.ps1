$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$root=Split-Path $PSScriptRoot
$cache=Join-Path $root 'obj'
[void][IO.Directory]::CreateDirectory($cache)
$expected=@{
    'ru_RU/ru_RU.dic' = 'F6047416A0204ADBECF3A451B874EC8A97EE37E2CBC714466EF04D8DBCC0D6FC'
    'ru_RU/ru_RU.aff' = '38CE7D4AF78E211E9BAFE4BF7E3D6A2C420591136CB738EC6648F8FDF6524CD7'
    'uk_UA/uk_UA.dic' = '2E5A9E67BE63BDB089B3459ADDB5D71113319D13768E277BCAE20F3CC1AD5A93'
    'uk_UA/uk_UA.aff' = '2219DD15E9802ADEBC45722C60943B1472640260491AF38DD3E43B07E75585E6'
    'en/en_US.dic' = 'F0B1A234BD178BDD01875B2A392A9647F888B8FE879F79C52AAE62C2759B3647'
    'en/en_US.aff' = 'E746C882DD6F303C2C46E7452804B9201115A6942CFEB15F18F8EDF774D2E24E'
    'ru_RU/README_ru_RU.txt' = '262AF2F6AD70A61E5EE1332FF44FA8EE50EDCA819CF33207D8AD6BA6A0C9BE52'
    'uk_UA/README_uk_UA.txt' = '664436FEE625B4A3E712483947D1711A2F467670F4C389BCF10ABCA2A564E1DC'
    'en/README_en_US.txt' = '168B4C01CB841F766A72F310B065C04D09CFF46376C37A81D799593CE751C371'
}
$repo='https://raw.githubusercontent.com/LibreOffice/dictionaries/79195b017e6d70151337856c59e7d13d311d6630'
[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12
foreach($path in $expected.Keys) {
    $file=Join-Path $cache (Split-Path $path -Leaf)
    if(!(Test-Path $file) -or (Get-FileHash $file).Hash -ne $expected[$path]) {
        Invoke-WebRequest "$repo/$path" -UseBasicParsing -OutFile $file
    }
    if((Get-FileHash $file).Hash -ne $expected[$path]) {throw "Unexpected dictionary: $path"}
}
dotnet restore "$PSScriptRoot/KorLexicon.csproj" --locked-mode --verbosity quiet
if($LASTEXITCODE) {throw 'Hunspell restore failed'}
dotnet build "$PSScriptRoot/KorLexicon.csproj" --no-restore -c Release --verbosity quiet
if($LASTEXITCODE) {throw 'Hunspell build failed'}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=Join-Path $cache 'lexicon.zip'
if(Test-Path $zip) { [IO.File]::WriteAllBytes($zip,[byte[]]@()) }
$archive=[IO.Compression.ZipFile]::Open($zip,'Update')
try {
    foreach($path in $expected.Keys) {
        $name=Split-Path $path -Leaf
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,(Join-Path $cache $name),$name)
    }
    foreach($name in 'KorLexicon','WeCantSpell.Hunspell','System.Memory','System.Numerics.Vectors','System.Buffers','System.Runtime.CompilerServices.Unsafe') {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,"$PSScriptRoot/bin/Release/net48/$name.dll","$name.dll")
    }
} finally { $archive.Dispose() }