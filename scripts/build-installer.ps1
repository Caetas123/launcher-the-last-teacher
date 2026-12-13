param(
  [string]$Output,
  [string]$Compiler,
  [string]$PublicKey,
  [switch]$LocalTest
)
$ErrorActionPreference = 'Stop'
$launcher = Split-Path -Parent $PSScriptRoot
$version = (Get-Content -Raw -LiteralPath (Join-Path $launcher 'launcher-version.txt')).Trim()
if (-not $Output) { $Output = Join-Path $launcher 'artifacts\installer' }
$Output = [IO.Path]::GetFullPath($Output)
$publish = Join-Path $Output 'publish'
$arguments = @('publish', (Join-Path $launcher 'Desktop\Desktop.csproj'), '-c', 'Release',
  '-r', 'win-x64', '--self-contained', 'true', '-o', $publish, '-p:DebugType=None')
if ($LocalTest) { $arguments += '-p:EnableLauncherTestMode=true' }
if ($PublicKey) { $arguments += "-p:LauncherPublicKey=$([IO.Path]::GetFullPath($PublicKey))" }
& dotnet @arguments
if ($LASTEXITCODE) { exit $LASTEXITCODE }

if (-not $Compiler) {
  $fromPath = Get-Command ISCC.exe -ErrorAction SilentlyContinue
  if ($fromPath) { $Compiler = $fromPath.Source }
}
if (-not $Compiler) {
  $Compiler = @(
    (Join-Path "${env:ProgramFiles(x86)}" 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
  ) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}
if (-not $Compiler) { throw 'Install Inno Setup 6 or specify -Compiler.' }
$compilerArgs = @("/DPublishDir=$publish", "/DOutputPath=$Output", "/DLauncherVersion=$version")
if ($LocalTest) { $compilerArgs += '/DLocalTest' }
& $Compiler @compilerArgs (Join-Path $launcher 'installer\Setup.iss')
if ($LASTEXITCODE) { exit $LASTEXITCODE }
Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $Output 'TheLastTeacher-Setup-win-x64.exe')
