param(
  [Parameter(Mandatory)][string]$Player,
  [Parameter(Mandatory)][string]$Installer,
  [Parameter(Mandatory)][string]$Commit,
  [Parameter(Mandatory)][long]$Number,
  [Parameter(Mandatory)][string]$Staging
)
$ErrorActionPreference = 'Stop'
$repo = 'Caetas123/TCC'
$source = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$publicKey = Join-Path $source 'launcher/Desktop/release-public.pem'
$tag = "game-stable-$Number-$($Commit.Substring(0,12))"
$manifest = 'game-win-x64.json'
if ($Commit -cnotmatch '^[a-f0-9]{40}$' -or $Number -lt 1) { throw 'Invalid publish identity.' }
if ((git -C $source rev-parse HEAD) -ne $Commit) { throw 'The checkout does not match the requested build.' }
if (-not (Test-Path -LiteralPath $Installer -PathType Leaf)) { throw 'The verified installer is missing.' }

function Invoke-Checked {
  param([string]$Program, [string[]]$Arguments)
  & $Program @Arguments
  if ($LASTEXITCODE -ne 0) { throw "$Program exited with code $LASTEXITCODE." }
}
function Read-Release([string]$releaseTag) {
  $filter = '.[] | select(.tag_name == "' + $releaseTag + '") | { databaseId: .id, isDraft: .draft }'
  $response = Invoke-Checked gh @('api', "repos/$repo/releases?per_page=100", '--paginate', '--jq', $filter)
  if ($response) { return $response | ConvertFrom-Json }
  return $null
}
function Get-Assets([long]$ReleaseId) {
  $pages = Invoke-Checked gh @('api', "repos/$repo/releases/$ReleaseId/assets?per_page=100", '--paginate', '--slurp') |
    ConvertFrom-Json -NoEnumerate
  foreach ($page in $pages) { foreach ($asset in $page) { $asset } }
}

$existing = Read-Release $tag
if ($existing -and -not $existing.isDraft) {
  Write-Host "$tag is already published."
  return
}
$null = New-Item -ItemType Directory -Path $Staging -Force
$package = Join-Path $Staging 'package'
$previous = Join-Path $Staging 'previous.json'
$tool = Join-Path $source 'launcher/ReleaseTool/ReleaseTool.csproj'
$toolOutput = Join-Path $Staging 'tool'
$null = Invoke-Checked dotnet @('publish', $tool, '-c', 'Release', '-o', $toolOutput)
$toolDll = Join-Path $toolOutput 'ReleaseTool.dll'
$previousRelease = $null
& gh release download --repo $repo --pattern $manifest --output $previous --clobber 2>$null
$previousArg = '-'
if ($LASTEXITCODE -eq 0) {
  $previousRelease = Invoke-Checked dotnet @($toolDll, 'verify', $previous, $publicKey, 'stable') | ConvertFrom-Json
  if ($previousRelease.number -ge $Number) {
    Write-Host "A release at or above $Number is already live."
    return
  }
  $previousArg = $previous
} elseif ($LASTEXITCODE -ne 0) {
  $null = Invoke-Checked gh @('api', "repos/$repo/releases?per_page=100")
  $stableReleases = Invoke-Checked gh @('api', "repos/$repo/releases?per_page=100", '--paginate',
      '--jq', '.[] | select(.draft == false and .prerelease == false) | .tag_name')
  if ($stableReleases) { throw 'A stable release exists, but its signed manifest could not be fetched.' }
}

$notesFile = Join-Path $source 'launcher/patch-notes/initial.json'
if ($previousRelease) {
  $changed = @(Invoke-Checked git @('-C', $source, 'diff', '--name-only', $previousRelease.commit, $Commit))
  $editorial = 'launcher/patch-notes/current.json'
  if ($changed -contains $editorial -and (Test-Path -LiteralPath (Join-Path $source $editorial))) {
    $notesFile = Join-Path $source $editorial
  } else {
    $pt = @()
    $en = @()
    if ($changed -match '^Assets/(Personagens/|Prefabs/|Scenes/|Scripts/)') {
      $pt += 'Atualização de conteúdo ou código do jogo.'
      $en += 'Game content or code was updated.'
    }
    if ($changed -match '^Assets/(Sprites/|Images/|Fonts/|Audio/)') {
      $pt += 'Recursos visuais ou de áudio do jogo foram atualizados.'
      $en += 'Game art or audio assets were updated.'
    }
    if ($changed -match '^(ProjectSettings|Packages)/') {
      $pt += 'Configurações ou dependências do projeto foram atualizadas.'
      $en += 'Project settings or dependencies were updated.'
    }
    if ($changed -match '^launcher/') {
      $pt += 'O instalador, o launcher ou suas ferramentas de distribuição foram atualizados.'
      $en += 'The installer, launcher, or its distribution tooling was updated.'
    }
    if (-not $pt.Count) {
      $pt += 'Nova compilação da branch main. Nenhuma mudança de jogo foi destacada.'
      $en += 'New build from main. No gameplay changes were highlighted.'
    }
    $notesFile = Join-Path $Staging 'notes.json'
    @{ 'pt-BR' = $pt; en = $en } | ConvertTo-Json | Set-Content -LiteralPath $notesFile -Encoding utf8
  }
}

$signed = Join-Path $package $manifest
if (-not (Test-Path -LiteralPath $signed)) {
  $pendingPackage = Join-Path $Staging ('packing-' + [Guid]::NewGuid().ToString('N'))
  Invoke-Checked dotnet @($toolDll, 'pack', $Player, $pendingPackage, 'stable', "$Number", $Commit,
      $notesFile, $publicKey, $previousArg)
  Move-Item -LiteralPath $pendingPackage -Destination $package
}
$identity = Invoke-Checked dotnet @($toolDll, 'verify', $signed, $publicKey, 'stable') | ConvertFrom-Json
if ($identity.tag -ne $tag -or $identity.commit -ne $Commit) { throw 'Signed package identity does not match this release.' }
$envelope = Get-Content -Raw -LiteralPath $signed | ConvertFrom-Json
$releaseBody = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($envelope.manifest)) | ConvertFrom-Json
$installerName = 'TheLastTeacher-Setup-win-x64.exe'
$installerInfo = Get-Item -LiteralPath $Installer
if ($installerInfo.Name -cne $installerName) { throw 'Unexpected installer filename.' }

$checksum = Join-Path $Staging 'SHA256SUMS.txt'
$installerSha = (Get-FileHash -Algorithm SHA256 -LiteralPath $Installer).Hash.ToLowerInvariant()
"$installerSha  $installerName" | Set-Content -LiteralPath $checksum -Encoding ascii
$notes = Join-Path $Staging 'release.md'
@(
    '## Português (Brasil)'
    $releaseBody.notes.portuguese | ForEach-Object { "- $_" }
    ''
    '## English'
    $releaseBody.notes.english | ForEach-Object { "- $_" }
    ''
    "Commit do jogo / Game commit: $Commit"
    ''
    "Windows x64: $installerName"
) | Set-Content -LiteralPath $notes -Encoding utf8

if (-not $existing) {
  Invoke-Checked gh @('release', 'create', $tag, '--repo', $repo, '--draft', '--target', $Commit,
    '--title', "The Last Teacher #$Number", '--notes-file', $notes, '--latest=false')
  for ($attempt = 0; $attempt -lt 6 -and -not $existing; $attempt++) {
    if ($attempt) { Start-Sleep -Seconds 2 }
    $existing = Read-Release $tag
  }
}
if (-not $existing -or -not $existing.isDraft) { throw 'Expected a private draft before uploading.' }

$files = @((Get-ChildItem -LiteralPath $package -Filter 'block-*.br' -File))
$files += @(Get-Item -LiteralPath $signed,$Installer,$checksum)
$expected = @{}
foreach ($file in $files) {
  $expected[$file.Name] = 'sha256:' + (Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash.ToLowerInvariant()
}
$saved = @{}
foreach ($asset in (Get-Assets $existing.databaseId)) { $saved[$asset.name] = $asset.digest }
$missing = @($files | Where-Object { $saved[$_.Name] -ne $expected[$_.Name] } | ForEach-Object FullName)
for ($offset = 0; $offset -lt $missing.Count; $offset += 24) {
  $last = [Math]::Min($offset + 23, $missing.Count - 1)
  Invoke-Checked gh (@('release', 'upload', $tag, '--repo', $repo, '--clobber') + $missing[$offset..$last])
}
$verified = @{}
foreach ($asset in (Get-Assets $existing.databaseId)) { $verified[$asset.name] = $asset.digest }
foreach ($name in $expected.Keys) {
  if ($verified[$name] -ne $expected[$name]) { throw "Remote hash failed verification: $name" }
}
if ($verified.Count -ne $expected.Count) { throw 'Unexpected files in the release draft.' }
$latest = Invoke-Checked gh @('api', "repos/$repo/releases?per_page=100", '--paginate',
  '--jq', '.[] | select(.draft == false and .prerelease == false) | .tag_name')
foreach ($publishedTag in $latest) {
  if ($publishedTag -match '^game-stable-(\d+)-[a-f0-9]{12}$' -and [long]$Matches[1] -ge $Number) {
    throw 'A stable release was published concurrently. The older package remains a draft.'
  }
}
Invoke-Checked gh @('release', 'edit', $tag, '--repo', $repo, '--draft=false', '--latest', '--target', $Commit)
