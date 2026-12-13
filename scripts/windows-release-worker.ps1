param(
  [Parameter(Mandatory)][string]$Editor,
  [Parameter(Mandatory)][string]$SigningKeyFile
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$repo = 'Caetas123/TCC'
$remote = "https://github.com/$repo.git"
$checkout = Join-Path $PSScriptRoot 'source'
$log = Join-Path $PSScriptRoot 'worker.log'
$mutex = [Threading.Mutex]::new($false, 'Local\TheLastTeacherReleaseWorker')
$locked = $false

function Checked([string]$Program, [string[]]$Arguments) {
  & $Program @Arguments
  if ($LASTEXITCODE) { throw "$Program exited with code $LASTEXITCODE." }
}
function Log([string]$Message) {
  Add-Content -LiteralPath $log -Value "$([DateTimeOffset]::Now.ToString('o')) $Message" -Encoding utf8
}

try {
  try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
  if (-not $locked) { return }

  $mode = & gh variable get TLT_UNITY_MODE --repo $repo 2>$null
  if ($LASTEXITCODE -ne 0 -or $mode -ne 'workstation') { return }
  $runs = @(Checked gh @('run','list','--repo',$repo,'--workflow','launcher.yml','--branch','main',
      '--event','push','--status','success','--limit','20','--json','number,headSha,databaseId') | ConvertFrom-Json)
  if (-not $runs.Count) { return }
  $main = ((Checked git @('ls-remote','--exit-code',$remote,'refs/heads/main')) -split '\s+')[0]
  $run = $runs | Where-Object { $_.headSha -ceq $main } | Sort-Object number -Descending | Select-Object -First 1
  if (-not $run -or $main -cnotmatch '^[a-f0-9]{40}$') { return }
  $tag = "game-stable-$($run.number)-$($main.Substring(0,12))"
  $live = & gh release view $tag --repo $repo --json isDraft --jq '.isDraft' 2>$null
  if ($LASTEXITCODE -eq 0 -and $live -eq 'false') { return }

  if (-not (Test-Path -LiteralPath (Join-Path $checkout '.git') -PathType Container)) {
    Checked git @('clone','--no-checkout','--filter=blob:none',$remote,$checkout)
  }
  if ((Checked git @('-C',$checkout,'remote','get-url','origin')) -cne $remote) {
    throw 'Worker checkout has an unexpected remote.'
  }
  Checked git @('-C',$checkout,'fetch','--no-tags','origin','refs/heads/main:refs/remotes/origin/main')
  if ((Checked git @('-C',$checkout,'rev-parse','origin/main')) -cne $main) { return }
  # This checkout belongs to the release worker. Its Library is reused across builds.
  Checked git @('-C',$checkout,'switch','--detach','--discard-changes',$main)

  $version = (Select-String -Path (Join-Path $checkout 'ProjectSettings/ProjectVersion.txt') -Pattern '^m_EditorVersion: (.+)$').Matches[0].Groups[1].Value
  if ((Split-Path -Leaf (Split-Path -Parent (Split-Path -Parent $Editor))) -ne $version) {
    throw "The worker needs Unity $version."
  }
  $job = Join-Path $PSScriptRoot "runs\$($run.number)-$($main.Substring(0,12))"
  $installerDir = Join-Path $job 'installer'
  $null = New-Item -ItemType Directory -Path $installerDir -Force
  $installer = Join-Path $installerDir 'TheLastTeacher-Setup-win-x64.exe'
  if (-not (Test-Path -LiteralPath $installer -PathType Leaf)) {
    Checked gh @('run','download',"$($run.databaseId)",'--repo',$repo,'--name','windows-launcher','--dir',$installerDir)
  }

  $stamp = Join-Path $job 'unity-success.txt'
  if (-not (Test-Path -LiteralPath $stamp -PathType Leaf)) {
    $player = Join-Path $job ('player-' + [Guid]::NewGuid().ToString('N'))
    $unityLog = Join-Path $job ('Unity-' + [Guid]::NewGuid().ToString('N') + '.log')
    $env:TLT_UNITY_OUTPUT = $player
    Log "Building $main from GitHub run $($run.databaseId)."
    $arguments = @('-batchmode','-nographics','-quit','-projectPath',('"{0}"' -f $checkout),
      '-buildTarget','StandaloneWindows64','-executeMethod','LauncherWindowsBuild.Build','-logFile',('"{0}"' -f $unityLog))
    $unity = Start-Process -FilePath $Editor -ArgumentList $arguments -WindowStyle Hidden -PassThru -Wait
    if ($unity.ExitCode -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $player 'The Last Teacher.exe'))) {
      throw "Unity failed with exit code $($unity.ExitCode). See $unityLog."
    }
    [IO.File]::WriteAllText($stamp, $player)
  } else {
    $player = [IO.File]::ReadAllText($stamp)
  }
  if (((Checked git @('ls-remote','--exit-code',$remote,'refs/heads/main')) -split '\s+')[0] -cne $main) {
    Log "Skipped superseded commit $main."
    return
  }

  $env:TLT_RELEASE_PRIVATE_KEY = [IO.File]::ReadAllText($SigningKeyFile)
  & (Join-Path $checkout 'launcher/scripts/publish-game.ps1') -Player $player -Installer $installer -Commit $main -Number $run.number -Staging (Join-Path $job 'publish') *> (Join-Path $job 'publish.log')
  Log "Publication verified for $tag."
}
catch {
  Log $_.Exception.Message
  throw
}
finally {
  [Environment]::SetEnvironmentVariable('TLT_RELEASE_PRIVATE_KEY', $null, 'Process')
  [Environment]::SetEnvironmentVariable('TLT_UNITY_OUTPUT', $null, 'Process')
  if ($locked) { $mutex.ReleaseMutex() }
  $mutex.Dispose()
}
