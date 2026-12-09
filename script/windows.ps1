param(
    [ValidateSet('build', 'test', 'run', 'publish', 'installer')]
    [string]$Action = 'run',
    [ValidateSet('win-x64', 'win-arm64')]
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$appProject = Join-Path $projectRoot 'Windows\OpenUsage.Windows\OpenUsage.Windows.csproj'
$testProject = Join-Path $projectRoot 'Windows\OpenUsage.Windows.Tests\OpenUsage.Windows.Tests.csproj'
$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue
$dotnetPath = if ($dotnetCommand) { $dotnetCommand.Source } else { $null }
if (-not $dotnetPath -or -not (& $dotnetPath --list-sdks)) {
    $localSdk = Join-Path $env:USERPROFILE '.codex\tools\dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $localSdk) { $dotnetPath = $localSdk }
    else { throw 'Install The .NET 10 SDK: https://dotnet.microsoft.com/download/dotnet/10.0' }
}

switch ($Action) {
    'build' { & $dotnetPath build $appProject --configuration Release --nologo }
    'test' { & $dotnetPath run --project $testProject --configuration Release --nologo }
    'run' { & $dotnetPath run --project $appProject --configuration Release --no-launch-profile }
    'publish' {
        $outputDirectory = Join-Path $projectRoot "dist\windows\$Runtime"
        & $dotnetPath publish $appProject --configuration Release --runtime $Runtime --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:EnableCompressionInSingleFile=true -p:SatelliteResourceLanguages=en --output $outputDirectory --nologo
        if ($LASTEXITCODE -eq 0) { Write-Output "OpenUsage: $outputDirectory\OpenUsage.exe" }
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
        & $iscc /Q "/DAppVersion=$version" "/DSourceExe=$(Join-Path $outputDirectory "$Runtime\OpenUsage.exe")" "/DOutputDir=$outputDirectory" (Join-Path $projectRoot 'Windows\installer\OpenUsage.iss')
        if ($LASTEXITCODE -eq 0) { Write-Output "OpenUsage Setup: $outputDirectory\OpenUsage-Setup-x64.exe" }
    }
}
if ($LASTEXITCODE -ne 0) { throw "Windows $Action Failed (Exit $LASTEXITCODE)." }
