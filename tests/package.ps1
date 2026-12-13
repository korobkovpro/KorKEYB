$ErrorActionPreference = 'Stop'
$expected = @{
    en='5351FF405B1126EF555791DD4D9798A48E3E9A501A9FC481A9DA957752CFB458'
    ru='6095F507CC167488EC66ADA5A85AC50433503A08AD24A07C6EABDF54352C4E7F'
    uk='881686FE66A168B79F6A9EE2F6CBBF944CFB12BFB7040913EF535CB29BD86EC9'
}
foreach($name in $expected.Keys) {
    $file = (Resolve-Path "words/$name.txt").Path
    if ((Get-FileHash $file).Hash -ne $expected[$name]) {throw "Unreviewed dictionary: $name"}
    $lines = [IO.File]::ReadAllLines($file,[Text.UTF8Encoding]::new($false,$true))
    if ($lines.Length -ne 50000 -or ($lines -notmatch '^\S+ [0-9]+$')) {throw "Invalid dictionary: $name"}
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open((Join-Path $PWD 'KorKEYB-windows.zip'), 'Create')
try {
    foreach ($file in 'KorKEYB.exe','words/en.txt','words/ru.txt','words/uk.txt','words/NOTICE.txt','README.md') {
        if (!(Get-Item $file).Length) {throw "Empty: $file"}
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,(Resolve-Path $file).Path,$file)
    }
} finally { $archive.Dispose() }
