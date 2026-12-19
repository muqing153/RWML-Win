[CmdletBinding()]
param([string]$InnoCompiler)

$ErrorActionPreference = 'Stop'
$repository = Split-Path -Parent $PSScriptRoot
$launcher = Join-Path $repository 'RWML.Win.Launcher\RWML.Win.Launcher.csproj'

if (!$InnoCompiler) {
    $command = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($command) { $InnoCompiler = $command.Source }
    else {
        $InnoCompiler = @(
            (Join-Path $PSScriptRoot 'obj\Inno\ISCC.exe')
            (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
            (Join-Path $env:ProgramFiles 'Inno Setup 7\ISCC.exe')
        ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    }
}
if (!$InnoCompiler) { throw 'Install Inno Setup 6.7 or later, or pass -InnoCompiler with the path to ISCC.exe.' }
$InnoCompiler = (Resolve-Path -LiteralPath $InnoCompiler).Path

Push-Location -LiteralPath $repository
try {
    $version = & dotnet msbuild $launcher -nologo -getProperty:Version
    if ($LASTEXITCODE -ne 0 -or !$version) { throw 'Could not read the launcher version.' }
    $workRoot = Join-Path $PSScriptRoot 'obj'
    $work = Join-Path $workRoot ('setup-' + [guid]::NewGuid().ToString('N'))
    $payload = Join-Path $work 'launcher'
    New-Item -ItemType Directory -Path $work | Out-Null

    try {
        & dotnet publish $launcher -c Release -r win-x64 --self-contained false -p:DebugType=None -o $payload
        if ($LASTEXITCODE -ne 0) { throw 'Launcher publish failed.' }

        & $InnoCompiler "/DAppVersion=$version" "/DPayloadDir=$payload" "/DOutputDir=$work" (Join-Path $PSScriptRoot 'RWML-Win.iss')
        if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }

        $public = Join-Path $repository 'public'
        New-Item -ItemType Directory -Path $public -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $work 'RWML-Win-Setup-x64.exe') -Destination $public -Force
    } finally {
        $resolvedWork = (Resolve-Path -LiteralPath $work).Path
        $resolvedRoot = (Resolve-Path -LiteralPath $workRoot).Path
        if ((Split-Path -Parent $resolvedWork) -eq $resolvedRoot -and
            (Split-Path -Leaf $resolvedWork) -match '^setup-[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $resolvedWork -Recurse -Force
        }
    }
} finally {
    Pop-Location
}
