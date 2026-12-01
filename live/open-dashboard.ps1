$ErrorActionPreference = 'Stop'
$dashboard = 'http://127.0.0.1:8765/'
$server = 'C:\Users\dmahajan\Jay\minipilot\live\server.ps1'

function Test-Dashboard {
  try {
    $response = Invoke-WebRequest $dashboard -UseBasicParsing -TimeoutSec 2
    return $response.StatusCode -eq 200
  } catch {
    return $false
  }
}

if (-not (Test-Dashboard)) {
  Start-Process -FilePath "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -ArgumentList '-NoProfile','-ExecutionPolicy','Bypass','-File',$server
  $deadline = (Get-Date).AddSeconds(30)
  do {
    Start-Sleep -Milliseconds 400
    if (Test-Dashboard) { break }
  } while ((Get-Date) -lt $deadline)
}

if (Test-Dashboard) {
  Start-Process $dashboard
  exit 0
}

Add-Type -AssemblyName System.Windows.Forms
[System.Windows.Forms.MessageBox]::Show(
  "The live dashboard did not start. Ask for help before trying anything else.",
  "Start Live Dashboard"
) | Out-Null
exit 1
