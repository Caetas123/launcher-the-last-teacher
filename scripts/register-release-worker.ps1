param(
  [Parameter(Mandatory)][string]$Editor,
  [Parameter(Mandatory)][string]$SigningKeyFile
)
$ErrorActionPreference = 'Stop'
$editorPath = (Resolve-Path -LiteralPath $Editor).Path
$keyPath = (Resolve-Path -LiteralPath $SigningKeyFile).Path
$root = Join-Path $env:LOCALAPPDATA 'TheLastTeacher\BuildWorker'
$null = New-Item -ItemType Directory -Path $root -Force
$script = Join-Path $root 'windows-release-worker.ps1'
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'windows-release-worker.ps1') -Destination $script -Force
$pwsh = (Get-Command pwsh.exe -ErrorAction Stop).Source
$user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$actionArgs = '-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -File "{0}" -Editor "{1}" -SigningKeyFile "{2}"' -f $script,$editorPath,$keyPath
$action = New-ScheduledTaskAction -Execute $pwsh -Argument $actionArgs -WorkingDirectory $root
$triggers = @(
  (New-ScheduledTaskTrigger -AtLogOn -User $user),
  (New-ScheduledTaskTrigger -Once -At (Get-Date).AddMinutes(3) -RepetitionInterval (New-TimeSpan -Minutes 5))
)
$settings = New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 2)
$principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
Register-ScheduledTask -TaskName 'The Last Teacher Release Worker' -Action $action -Trigger $triggers -Settings $settings -Principal $principal -Description 'Compiles verified Caetas123/TCC main pushes using the licensed Unity editor.' -Force
