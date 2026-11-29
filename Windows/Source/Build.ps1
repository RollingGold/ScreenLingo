param([string]$OutputDirectory = $PSScriptRoot)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$references = @(
    'System.Runtime.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll',
    'System.Net.Http.dll', 'System.Web.Extensions.dll', 'System.IO.Compression.dll', 'System.IO.Compression.FileSystem.dll'
) | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$sources = @('Program.cs', 'MainForm.cs', 'Overlay.cs', 'AreaPicker.cs', 'ScreenReader.cs',
    'OcrModels.cs', 'TesseractOcr.cs', 'CloudOcr.cs', 'Translator.cs', 'Verification.cs') |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
$null = New-Item $OutputDirectory -ItemType Directory -Force
$output = Join-Path $OutputDirectory 'ScreenLingo.exe'
$manifest = Join-Path $PSScriptRoot 'ScreenLingo.manifest'
$languages = Join-Path $PSScriptRoot 'Languages.txt'
$models = Join-Path $PSScriptRoot 'OcrModels.txt'
$icon = Join-Path $PSScriptRoot 'ScreenLingo.ico'
$options = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', '/codepage:65001',
    "/out:$output", "/win32manifest:$manifest", "/win32icon:$icon",
    "/resource:$languages,ScreenLingo.Languages", "/resource:$models,ScreenLingo.OcrModels")
& (Join-Path $framework 'csc.exe') @options @references @sources
if ($LASTEXITCODE -ne 0) { throw "The C# compiler exited with code $LASTEXITCODE." }
Get-Item $output
