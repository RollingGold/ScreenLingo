param(
    [Parameter(Mandatory)][string]$Sdk,
    [Parameter(Mandatory)][string]$Jdk,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][string]$Keystore,
    [string]$BuildToolsVersion = '36.0.0',
    [string]$Platform = 'android-36'
)
$ErrorActionPreference = 'Stop'
$buildTools = Join-Path $Sdk "build-tools\$BuildToolsVersion"
$platformJar = Join-Path $Sdk "platforms\$Platform\android.jar"
$java = Join-Path $Jdk 'bin\java.exe'
$javac = Join-Path $Jdk 'bin\javac.exe'
$aapt2 = Join-Path $buildTools 'aapt2.exe'
$zipalign = Join-Path $buildTools 'zipalign.exe'
$dexer = Join-Path $buildTools 'lib\d8.jar'
$signer = Join-Path $buildTools 'lib\apksigner.jar'
$src = Join-Path $PSScriptRoot 'Source'
$catalogs = Join-Path (Split-Path $PSScriptRoot -Parent) 'Windows\Source'
$working = Join-Path $PSScriptRoot ('build-' + [Guid]::NewGuid().ToString('N'))
$assets = Join-Path $working 'assets'
$classes = Join-Path $working 'classes'
$generated = Join-Path $working 'generated'
$dex = Join-Path $working 'dex'
New-Item -ItemType Directory -Path $assets,$classes,$generated,$dex | Out-Null

function Invoke-AndroidBuildTool([string]$Executable, [string[]]$Arguments) {
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$(Split-Path $Executable -Leaf) failed with code $LASTEXITCODE." }
}

Copy-Item -LiteralPath (Join-Path $src 'assets\ocr.html'),(Join-Path $src 'assets\ocr.js'),(Join-Path $src 'assets\language-id.js') -Destination $assets
Copy-Item -LiteralPath (Join-Path $catalogs 'Languages.txt'),(Join-Path $catalogs 'OcrModels.txt') -Destination $assets
$compiled = Join-Path $working 'compiled.zip'
$resources = Join-Path $working 'resources.apk'
Invoke-AndroidBuildTool $aapt2 @('compile','--dir',(Join-Path $src 'res'),'-o',$compiled)
Invoke-AndroidBuildTool $aapt2 @('link','-o',$resources,'-I',$platformJar,'--manifest',(Join-Path $src 'AndroidManifest.xml'),
    '--java',$generated,'-A',$assets,$compiled)
$javaFiles = @((Get-ChildItem -LiteralPath (Join-Path $src 'java'),$generated -Filter '*.java' -Recurse -File).FullName)
Invoke-AndroidBuildTool $javac (@('-encoding','UTF-8','--release','8','-classpath',$platformJar,'-d',$classes) + $javaFiles)
$jar = Join-Path $working 'classes.jar'
Invoke-AndroidBuildTool (Join-Path $Jdk 'bin\jar.exe') @('cf',$jar,'-C',$classes,'.')
Invoke-AndroidBuildTool $java @('-cp',$dexer,'com.android.tools.r8.D8','--lib',$platformJar,'--min-api','26','--output',$dex,$jar)
$apkEntries = [IO.Compression.ZipFile]::Open($resources, [IO.Compression.ZipArchiveMode]::Update)
try {
    foreach ($file in Get-ChildItem -LiteralPath $dex -Filter '*.dex' -File) {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($apkEntries,$file.FullName,$file.Name) | Out-Null
    }
} finally { $apkEntries.Dispose() }
$aligned = Join-Path $working 'aligned.apk'
Invoke-AndroidBuildTool $zipalign @('-f','4',$resources,$aligned)
if (!(Test-Path -LiteralPath $Keystore)) {
    Invoke-AndroidBuildTool (Join-Path $Jdk 'bin\keytool.exe') @('-genkeypair','-v','-keystore',$Keystore,'-storepass','android',
        '-keypass','android','-alias','screenlingo-development','-keyalg','RSA','-keysize','2048','-validity','3650',
        '-dname','CN=ScreenLingo Development,O=ScreenLingo,C=IN')
}
Invoke-AndroidBuildTool $java @('-jar',$signer,'sign','--ks',$Keystore,'--ks-key-alias','screenlingo-development',
    '--ks-pass','pass:android','--key-pass','pass:android','--out',$Output,$aligned)
Invoke-AndroidBuildTool $java @('-jar',$signer,'verify','--verbose',$Output)
Invoke-AndroidBuildTool $aapt2 @('dump','badging',$Output)
