param(
    [ValidateSet('build', 'test', 'format', 'run', 'publish', 'installer')]
    [string]$Action = 'run',
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$appProject = Join-Path $projectRoot 'Windows\OpenUsage.Windows\OpenUsage.Windows.csproj'
$cliProject = Join-Path $projectRoot 'Windows\OpenUsage.Cli\OpenUsage.Cli.csproj'
$quotaRouterProject = Join-Path $projectRoot 'Windows\OpenUsage.QuotaRouter\OpenUsage.QuotaRouter.csproj'
$testProject = Join-Path $projectRoot 'Windows\OpenUsage.Windows.Tests\OpenUsage.Windows.Tests.csproj'
$cliTestProject = Join-Path $projectRoot 'Windows\OpenUsage.Cli.Tests\OpenUsage.Cli.Tests.csproj'
$quotaRouterTestProject = Join-Path $projectRoot 'Windows\OpenUsage.QuotaRouter.Tests\OpenUsage.QuotaRouter.Tests.csproj'
$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
$dotnetPath = if ($dotnetCommand) { $dotnetCommand.Source } else { $null }
if (-not $dotnetPath -or -not (& $dotnetPath --list-sdks)) {
    $localSdk = Join-Path $env:USERPROFILE '.codex\tools\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $localSdk) { $dotnetPath = $localSdk }
    else { throw 'Install The .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0' }
}

function Invoke-Dotnet {
    param(
        [Parameter(Mandatory = $true)]
        [string[]]$Arguments
    )

    & $dotnetPath @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Windows $Action Failed (Exit $LASTEXITCODE)."
    }
}

switch ($Action) {
    'build' {
        Invoke-Dotnet @('build', $appProject, '--configuration', 'Release', '--nologo')
        Invoke-Dotnet @('build', $cliProject, '--configuration', 'Release', '--nologo')
        Invoke-Dotnet @('build', $quotaRouterProject, '--configuration', 'Release', '--nologo')
    }
    'test' {
        Invoke-Dotnet @('run', '--project', $testProject, '--configuration', 'Release', '--nologo')
        Invoke-Dotnet @('run', '--project', $cliTestProject, '--configuration', 'Release', '--nologo')
        Invoke-Dotnet @('run', '--project', $quotaRouterTestProject, '--configuration', 'Release', '--nologo')
    }
    'format' {
        foreach ($proj in @($appProject, $cliProject, $quotaRouterProject, $testProject, $cliTestProject, $quotaRouterTestProject)) {
            Invoke-Dotnet @('format', 'whitespace', $proj, '--verify-no-changes')
        }
    }
    'run' { Invoke-Dotnet @('run', '--project', $appProject, '--configuration', 'Release', '--no-launch-profile') }
    'publish' {
        $outputDirectory = Join-Path $projectRoot "dist\windows\$Runtime"
        $cliOutputDirectory = Join-Path $outputDirectory 'bin'
        Invoke-Dotnet @('publish', $appProject, '--configuration', 'Release', '--runtime', $Runtime, '--self-contained', 'true', '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:DebugType=None', '-p:EnableCompressionInSingleFile=true', '-p:SatelliteResourceLanguages=en', '--output', $outputDirectory, '--nologo')
        Invoke-Dotnet @('publish', $cliProject, '--configuration', 'Release', '--runtime', $Runtime, '--self-contained', 'true', '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:DebugType=None', '-p:EnableCompressionInSingleFile=true', '--output', $cliOutputDirectory, '--nologo')
        Write-Output "OpenUsage: $outputDirectory\OpenUsage.exe"
        Write-Output "OpenUsage CLI: $cliOutputDirectory\openusage.exe"
    }
    'installer' {
        if ($Runtime -ne 'win-x64') { throw 'The installer is built for win-x64 only.' }
        & $PSCommandPath publish -Runtime $Runtime
        $iscc = @(
            (Get-Command iscc -ErrorAction SilentlyContinue).Source,
            (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
            (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
            (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
        ) | Where-Object { $_ -and (Test-Path -LiteralPath $_) } | Select-Object -First 1
        if (-not $iscc) { throw 'Install Inno Setup 6: winget install JRSoftware.InnoSetup' }
        $version = ([xml](Get-Content -LiteralPath $appProject -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
        $outputDirectory = Join-Path $projectRoot 'dist\windows'
        & $iscc /Q "/DAppVersion=$version" "/DSourceExe=$(Join-Path $outputDirectory "$Runtime\OpenUsage.exe")" "/DSourceCliExe=$(Join-Path $outputDirectory "$Runtime\bin\openusage.exe")" "/DOutputDir=$outputDirectory" (Join-Path $projectRoot 'Windows\installer\OpenUsage.iss')
        if ($LASTEXITCODE -eq 0) {
            $setupPath = Join-Path $outputDirectory 'OpenUsage-Setup-x64.exe'
            $portableAppPath = Join-Path $outputDirectory "$Runtime\OpenUsage.exe"
            $portableCliPath = Join-Path $outputDirectory "$Runtime\bin\openusage.exe"
            $checksumEntries = @(
                @{ Path = $setupPath; Name = 'OpenUsage-Setup-x64.exe' },
                @{ Path = $portableAppPath; Name = 'OpenUsage.exe' },
                @{ Path = $portableCliPath; Name = 'bin/openusage.exe' }
            )
            $checksumLines = foreach ($entry in $checksumEntries) {
                if (-not (Test-Path -LiteralPath $entry.Path)) { throw "Missing Release Artifact For Checksum: $($entry.Path)" }
                $hash = (Get-FileHash -LiteralPath $entry.Path -Algorithm SHA256).Hash.ToLowerInvariant()
                "$hash  $($entry.Name)"
            }
            $checksumsPath = Join-Path $outputDirectory 'SHA256SUMS.txt'
            [System.IO.File]::WriteAllText($checksumsPath, ($checksumLines -join "`n") + "`n", (New-Object System.Text.UTF8Encoding($false)))
            Write-Output "OpenUsage Setup: $setupPath"
            Write-Output "SHA256SUMS: $checksumsPath"
        }
    }
}
if ($LASTEXITCODE -ne 0) { throw "Windows $Action Failed (Exit $LASTEXITCODE)." }
