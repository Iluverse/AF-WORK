<#
  Construit AF-WORK.
    .\build.ps1   -> publish\AF-WORK.exe (autonome, ~64 Mo, aucun prérequis)
    .\build.ps1 -Light          -> publish-light\AF-WORK.exe (~6 Mo, nécessite le runtime .NET 8 Desktop)
    .\build.ps1 -Installer      -> dist\AF-WORK-Setup-<version>.exe (Inno Setup 6 requis)
    .\build.ps1 -Sign -Pfx cert.pfx -Password ...   -> signe l'exe (et l'installeur) avec signtool
    .\build.ps1 -Test    -> lance les tests (--selftest) avant de publier
#>
param(
    [switch]$Light,
    [switch]$Installer,
    [switch]$Test,
    [switch]$Sign,
    [string]$Pfx,
    [string]$Password,
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'; $env:DOTNET_NOLOGO = '1'
$dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source; if (-not $dotnet) { $dotnet = 'C:\Program Files\dotnet\dotnet.exe' }
$version = ([xml](Get-Content AF-WORK.csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1

if ($Test) {
    & $dotnet build AF-WORK.csproj -c Release -nologo -v q | Out-Null
    $exe = Get-ChildItem bin\Release -Recurse -Filter AF-WORK.exe | Select-Object -First 1
    $rep = Join-Path $env:TEMP 'af-work-tests.txt'
    $p = Start-Process $exe.FullName -ArgumentList '--selftest', (Join-Path $env:TEMP 'af-work-tests'), $rep -PassThru -Wait
    Get-Content $rep | Select-String 'ECHEC|^---'
    if ($p.ExitCode -ne 0) { throw 'Des tests échouent.' }
}

$out = if ($Light) { 'publish-light' } else { 'publish' }
$args = @('publish', 'AF-WORK.csproj', '-c', 'Release', '-r', 'win-x64', '-o', $out, '-nologo', '-v', 'q',
    '-p:PublishSingleFile=true', '-p:DebugType=none', '-p:IncludeTestModes=false')
if ($Light) { $args += @('--self-contained', 'false') }
else { $args += @('--self-contained', 'true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true') }
& $dotnet @args
if ($LASTEXITCODE -ne 0) { throw 'Échec de la publication.' }
Remove-Item "$out\*.xml" -ErrorAction SilentlyContinue
$exePath = Join-Path $out 'AF-WORK.exe'
'{0} : {1:N1} Mo (version {2})' -f $exePath, ((Get-Item $exePath).Length / 1MB), $version

function Invoke-Sign([string]$file) {
    $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
 Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1
    if (-not $signtool) { throw 'signtool introuvable : installe le SDK Windows (winget install Microsoft.WindowsSDK.10.0.22621).' }
    if (-not $Pfx) { throw 'Indique le certificat : -Pfx chemin.pfx -Password motdepasse' }
    & $signtool.FullName sign /f $Pfx /p $Password /fd SHA256 /tr $TimestampUrl /td SHA256 /d 'AF-WORK' $file
    if ($LASTEXITCODE -ne 0) { throw "Signature impossible : $file" }
}
if ($Sign) { Invoke-Sign $exePath }

if ($Installer) {
    $iscc = @("${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw 'Inno Setup 6 introuvable : winget install JRSoftware.InnoSetup' }
    & $iscc "/DAppVersion=$version" "/DSourceDir=..\$out" 'Installer\Installer.iss'
    if ($LASTEXITCODE -ne 0) { throw "Échec de l'installeur." }
    $setup = Get-ChildItem dist -Filter "AF-WORK-Setup-$version.exe" | Select-Object -First 1
    if ($Sign) { Invoke-Sign $setup.FullName }
    '{0} : {1:N1} Mo' -f $setup.FullName, ($setup.Length / 1MB)
}
