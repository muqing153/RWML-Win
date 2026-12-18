param(
    [ValidatePattern('^[A-Fa-f0-9]{40}$')]
    [string]$UpdateSigningCertificateThumbprint
)

$ErrorActionPreference = 'Stop'

$repository = Split-Path -Parent $PSScriptRoot
$staging = Join-Path $repository ('artifacts\installer\' + [Guid]::NewGuid().ToString('N'))
$launcher = Join-Path $staging 'launcher'
$msi = Join-Path $staging 'msi'
$bundle = Join-Path $staging 'bundle'
$output = Join-Path $repository 'public\RWML.Win.Launcher'

Push-Location -LiteralPath $repository
try {
    dotnet publish RWML.Win.Launcher/RWML.Win.Launcher.csproj -c Release -r win-x64 --self-contained false -o $launcher -p:DebugType=None
    if ($LASTEXITCODE -ne 0) { throw "Launcher publish failed (exit code $LASTEXITCODE)." }

    dotnet build installer/Launcher/Launcher.wixproj -c Release -o $msi "-p:LauncherPublishDirectory=$launcher"
    if ($LASTEXITCODE -ne 0) { throw "Launcher MSI packaging failed (exit code $LASTEXITCODE)." }

    if ($UpdateSigningCertificateThumbprint) {
        $launcherPackages = @(Get-ChildItem -LiteralPath $msi -Filter '*.msi' -File)
        if ($launcherPackages.Count -ne 1) { throw "Expected one launcher MSI to sign." }
        $launcherPackage = $launcherPackages[0].FullName
        $signTool = (Get-Command signtool.exe -CommandType Application).Source
        & $signTool sign /sha1 $UpdateSigningCertificateThumbprint /fd SHA256 /tr 'http://timestamp.digicert.com' /td SHA256 $launcherPackage
        if ($LASTEXITCODE -ne 0 -or (Get-AuthenticodeSignature -LiteralPath $launcherPackage).Status -ne 'Valid') {
            throw "Launcher MSI signing or signature verification failed."
        }
        $updatePackage = Join-Path $staging 'RWML-Win-x64.msi'
        Copy-Item -LiteralPath $launcherPackage -Destination $updatePackage
        Write-Host "GitHub Release update package: $updatePackage"
    }

    dotnet build installer/Bundle/Bundle.wixproj -c Release -o $bundle "-p:LauncherMsiDirectory=$msi"
    if ($LASTEXITCODE -ne 0) { throw "Installer bundle packaging failed (exit code $LASTEXITCODE)." }

    New-Item -ItemType Directory -Path $output -Force | Out-Null
    $installer = Join-Path $output 'RWML-Setup.exe'
    Copy-Item -LiteralPath (Join-Path $bundle 'RWML-Setup.exe') -Destination $installer -Force

    # Remove generated ClickOnce files when replacing an earlier publish in this workspace.
    $oldManifest = Join-Path $output 'RWML.Launcher.application'
    if (Test-Path -LiteralPath $oldManifest -PathType Leaf) {
        $oldFiles = Join-Path $output 'Application Files'
        if (Test-Path -LiteralPath $oldFiles -PathType Container) {
            $resolvedOutput = (Resolve-Path -LiteralPath $output).ProviderPath
            $resolvedOldFiles = Get-Item -LiteralPath $oldFiles -Force
            if ($resolvedOldFiles.FullName -ne (Join-Path $resolvedOutput 'Application Files') -or
                ($resolvedOldFiles.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Unexpected ClickOnce output directory: $oldFiles"
            }
            Remove-Item -LiteralPath $resolvedOldFiles.FullName -Recurse -Force
        }
        $oldExe = Join-Path $output 'Launcher.exe'
        if (Test-Path -LiteralPath $oldExe -PathType Leaf) { Remove-Item -LiteralPath $oldExe }
        $oldBootstrapper = Join-Path $output 'setup.exe'
        if (Test-Path -LiteralPath $oldBootstrapper -PathType Leaf) { Remove-Item -LiteralPath $oldBootstrapper }
        Remove-Item -LiteralPath $oldManifest
    }

    $oldArchive = Join-Path $repository 'public\RWML.Win.Launcher-win-x64.zip'
    if (Test-Path -LiteralPath $oldArchive -PathType Leaf) { Remove-Item -LiteralPath $oldArchive }

    Write-Host "Installer: $installer"
}
finally {
    Pop-Location
}
