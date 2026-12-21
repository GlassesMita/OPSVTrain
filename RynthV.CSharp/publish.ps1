[CmdletBinding()]
param(
    [string]$RuntimeVersion,
    [switch]$Zip
)
$ErrorActionPreference = 'Stop'
$open = (Resolve-Path (Join-Path $PSScriptRoot '..\OpenSV.CSharp')).Path
$outputDir = Join-Path $PSScriptRoot 'publish\win-x64'
$target = $outputDir
if ($Zip) {
    # Never archive a previous installation. It can contain user settings or materials.
    $stageName = 'package-' + [guid]::NewGuid().ToString('N')
    $target = Join-Path $PSScriptRoot "publish\$stageName"
    $null = New-Item -Path $target -ItemType Directory
}
$projects = @(
    (Join-Path $open 'OpenSV.CSharp.csproj'),
    (Join-Path $PSScriptRoot 'Cli\RynthV.Cli.csproj'),
    (Join-Path $PSScriptRoot 'Desktop\RynthV.Desktop.csproj')
)
# All three apphosts share the .NET runtime and engine in a single folder.
$publish = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
             '-p:DebugType=None', '-p:DebugSymbols=false', '-o', $target, '-warnaserror', '--nologo')
if ($RuntimeVersion) { $publish += "-p:RuntimeFrameworkVersion=$RuntimeVersion" }
foreach ($project in $projects) {
    & dotnet publish $project @publish
    if ($LASTEXITCODE -ne 0) { throw "Publish failed for $project" }
}
function Copy-PackageFiles([string]$Root, [string]$Dest, [string[]]$Patterns) {
    [void][System.IO.Directory]::CreateDirectory($Dest)
    foreach ($pattern in $Patterns) {
        Copy-Item -Path (Join-Path $Root $pattern) -Destination $Dest -ErrorAction Stop
    }
}
$readmes = @('README.md', 'README.en.md', 'README.ja.md', 'README.ko.md')
Copy-PackageFiles $PSScriptRoot $target ($readmes + 'LICENSE-*.txt')
# Include corresponding buildable sources, without any experiments, voices or personal settings.
$source = Join-Path $target 'source'
Copy-PackageFiles $open "$source\OpenSV.CSharp" ($readmes + @('*.cs', '*.csproj', 'LICENSE'))
Copy-PackageFiles "$open\Engine" "$source\OpenSV.CSharp\Engine" @('*.csproj')
foreach ($folder in @('Runtime', 'Linguistics', 'Synthesis', 'IO')) {
    Copy-PackageFiles "$open\Engine\$folder" "$source\OpenSV.CSharp\Engine\$folder" @('*.cs')
}
Copy-PackageFiles $PSScriptRoot "$source\RynthV.CSharp" ($readmes + @('*.props', '*.slnx', 'publish.ps1', 'LICENSE-*.txt'))
foreach ($folder in @('Core','Cli','Desktop')) {
    Copy-PackageFiles "$PSScriptRoot\$folder" "$source\RynthV.CSharp\$folder" @('*.cs', '*.csproj')
}
Copy-PackageFiles "$PSScriptRoot\Desktop" "$source\RynthV.CSharp\Desktop" @('*.xaml')
if (Test-Path -LiteralPath "$PSScriptRoot\Examples\tone.json") {
    Copy-PackageFiles "$PSScriptRoot\Examples" "$target\Examples" @('tone.json')
    Copy-PackageFiles "$PSScriptRoot\Examples" "$source\RynthV.CSharp\Examples" @('tone.json')
}
if ($Zip) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = Join-Path $PSScriptRoot 'publish\RynthV-CSharp-win-x64.zip'
    $tmp = "$archive.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        [System.IO.Compression.ZipFile]::CreateFromDirectory($target, $tmp)
        [void][System.IO.Directory]::CreateDirectory($outputDir)
        Copy-Item -Path (Join-Path $target '*') -Destination $outputDir -Recurse -Force
        Move-Item -LiteralPath $tmp -Destination $archive -Force
        Get-FileHash -LiteralPath $archive -Algorithm SHA256
    }
    finally {
        if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp }
        $parent = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'publish')).Path
        $staged = Get-Item -LiteralPath $target
        if ($staged.FullName -eq (Join-Path $parent $stageName) -and
            -not ($staged.Attributes -band [System.IO.FileAttributes]::ReparsePoint)) {
            Remove-Item -LiteralPath $staged.FullName -Recurse -Force
        }
    }
}
Write-Output "Ready: $outputDir\RynthV.exe"
