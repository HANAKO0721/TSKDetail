param(
    [string]$GamePath = (Join-Path $env:USERPROFILE 'Twinkle_StarKnightsX')
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$package = Join-Path $root 'artifacts\publish\TSKDetail v0.1.2\game-reader'
$loader = Join-Path $GamePath 'BepInEx\core\BepInEx.Unity.IL2CPP.dll'
if (-not (Test-Path -LiteralPath $loader -PathType Leaf)) {
    throw "The selected game directory does not contain the BepInEx IL2CPP loader: $GamePath"
}
$destination = Join-Path (Resolve-Path -LiteralPath (Join-Path $GamePath 'BepInEx\plugins')).Path 'TSKDetail.GameReader'
$names = 'TSKDetail.GameReader.dll', 'TSKDetail.Core.dll'
foreach ($name in $names) {
    if (-not (Test-Path -LiteralPath (Join-Path $package $name) -PathType Leaf)) {
        throw "The release is missing $name. Run build.ps1 -Publish -GamePath with this installation."
    }
}
[void][IO.Directory]::CreateDirectory($destination)
foreach ($name in $names) {
    $target = Join-Path $destination $name
    if (Test-Path -LiteralPath $target -PathType Leaf) {
        # Verify the game is not holding the plugin DLL open before overwriting.
        [IO.File]::Open($target, 'Open', 'ReadWrite', 'None').Dispose()
    }
}
foreach ($name in $names) {
    Copy-Item -LiteralPath (Join-Path $package $name) -Destination (Join-Path $destination $name) -Force
}
Write-Output $destination
