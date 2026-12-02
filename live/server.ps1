$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot -Parent
if (-not $env:LABDROP) {
  if (Test-Path 'C:\LabDrop') { $env:LABDROP = 'C:\LabDrop' }
  else { $env:LABDROP = Join-Path $repoRoot 'labdrop' }
}
Add-Type -Path (Join-Path $PSScriptRoot 'Trend.cs')
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$htmlPath = Join-Path $PSScriptRoot 'index.html'
$pathsFile = Join-Path $PSScriptRoot 'paths.json'
$script:locations = [ordered]@{
  specview = Join-Path $env:LABDROP (Join-Path 'SpecViewShareddata' 'CopyLogsSpecViewData')
  cole = Join-Path $env:LABDROP 'ColePalmerSharedData'
  gc = Join-Path $env:LABDROP (Join-Path 'TotalChromSharedData' 'CopyLogsToSharedLabDrop')
  calibration = Join-Path $env:LABDROP 'livedashboardvariables'
  injectionTable = Join-Path (Join-Path $env:LABDROP 'InjectionTables') 'injection-table.csv'
}
$knownLab = @{
  specview = 'C:\SV32\4871-913861-3zTubeRx&StirredRx'
  cole = 'C:\Users\SUNY\Desktop\ColePalmer_gasflowmeter\ColePalmerData'
  gc = 'C:\Users\Mahajan\Desktop\TotalChrom_Files\Data'
}
foreach ($key in @($knownLab.Keys)) {
  if (Test-Path -LiteralPath $knownLab[$key]) { $script:locations[$key] = $knownLab[$key] }
}
if (Test-Path $pathsFile) {
  $saved = Get-Content -Raw -Path $pathsFile | ConvertFrom-Json
  foreach ($key in @($script:locations.Keys)) {
    $value = [string]$saved.$key
    if (-not [string]::IsNullOrWhiteSpace($value)) { $script:locations[$key] = $value }
  }
}
$devNotesFile = Join-Path $PSScriptRoot 'dev-notes.json'
$script:devNotesMax = 20000
function Read-JsonStrings($text) {
  # ConvertFrom-Json turns ISO timestamps into DateTime and rewrites them.
  $doc = [System.Text.Json.JsonDocument]::Parse([string]$text)
  try {
    $map = @{}
    foreach ($prop in $doc.RootElement.EnumerateObject()) {
      if ($prop.Value.ValueKind -eq [System.Text.Json.JsonValueKind]::String) {
        $map[$prop.Name] = $prop.Value.GetString()
      } elseif ($prop.Value.ValueKind -eq [System.Text.Json.JsonValueKind]::Null) {
        $map[$prop.Name] = $null
      } else {
        $map[$prop.Name] = $prop.Value.GetRawText()
      }
    }
    return $map
  } finally { $doc.Dispose() }
}
function Read-DevNotes {
  if (-not (Test-Path -LiteralPath $devNotesFile)) {
    return [pscustomobject]@{ content = ''; updatedAt = '' }
  }
  try {
    $map = Read-JsonStrings ([IO.File]::ReadAllText($devNotesFile))
  } catch {
    return [pscustomobject]@{ content = ''; updatedAt = '' }
  }
  $content = ''
  if ($null -ne $map['content']) { $content = [string]$map['content'] }
  if ($content.Length -gt $script:devNotesMax) { $content = $content.Substring(0, $script:devNotesMax) }
  $updatedAt = ''
  if ($null -ne $map['updatedAt']) { $updatedAt = [string]$map['updatedAt'] }
  return [pscustomobject]@{ content = $content; updatedAt = $updatedAt }
}
function Write-DevNotes([string]$content) {
  if ($null -eq $content) { $content = '' }
  if ($content.Length -gt $script:devNotesMax) { $content = $content.Substring(0, $script:devNotesMax) }
  $updatedAt = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ss.fffZ')
  $json = ([pscustomobject]@{ content = $content; updatedAt = $updatedAt } | ConvertTo-Json -Compress) + "`n"
  $tmp = '{0}.{1}.{2}.tmp' -f $devNotesFile, $PID, [DateTime]::UtcNow.Ticks
  $utf8 = New-Object System.Text.UTF8Encoding $false
  [IO.File]::WriteAllText($tmp, $json, $utf8)
  if (Test-Path -LiteralPath $devNotesFile) {
    try { [IO.File]::Move($tmp, $devNotesFile, $true) }
    catch {
      $bak = "$devNotesFile.bak"
      [IO.File]::Replace($tmp, $devNotesFile, $bak, $true)
      Remove-Item -LiteralPath $bak -Force -ErrorAction SilentlyContinue
    }
  } else {
    [IO.File]::Move($tmp, $devNotesFile)
  }
  return [pscustomobject]@{ content = $content; updatedAt = $updatedAt }
}
function Test-StreamKind([string]$dir, [string]$kind) {
  if ([string]::IsNullOrWhiteSpace($dir) -or -not (Test-Path -LiteralPath $dir -PathType Container)) { return $false }
  foreach ($f in @(Get-ChildItem -LiteralPath $dir -File -ErrorAction SilentlyContinue)) {
    $n = $f.Name
    if ($kind -eq 'specview' -and ((($n -like '*.LOG') -and ($n -notlike 'flowlog-*')) -or $n -eq 'livelog.csv')) { return $true }
    if ($kind -eq 'cole' -and ($n -like 'flowlog-*.log' -or $n -like 'flowlog-*.csv')) { return $true }
    if ($kind -eq 'gc' -and $n -like '*.rst') { return $true }
  }
  return $false
}
function Find-DataStreams([string]$root) {
  $none = [pscustomobject]@{ specview = ''; cole = ''; gc = ''; score = 0 }
  if ([string]::IsNullOrWhiteSpace($root) -or -not (Test-Path -LiteralPath $root -PathType Container)) { return $none }
  $groups = @{}
  $pending = New-Object 'System.Collections.Generic.Queue[string]'
  $pending.Enqueue($root)
  while ($pending.Count -gt 0) {
    $dir = $pending.Dequeue()
    $parent = Split-Path -Parent $dir
    if ([string]::IsNullOrWhiteSpace($parent)) { $parent = $dir }
    foreach ($kind in @('specview', 'cole', 'gc')) {
      if (-not (Test-StreamKind $dir $kind)) { continue }
      if (-not $groups.ContainsKey($parent)) {
        $groups[$parent] = @{ specview = ''; cole = ''; gc = ''; time = [datetime]::MinValue }
      }
      if ([string]::IsNullOrWhiteSpace($groups[$parent][$kind])) { $groups[$parent][$kind] = $dir }
      $wrote = (Get-Item -LiteralPath $dir).LastWriteTime
      if ($wrote -gt $groups[$parent].time) { $groups[$parent].time = $wrote }
    }
    foreach ($child in @(Get-ChildItem -LiteralPath $dir -Directory -ErrorAction SilentlyContinue)) {
      $pending.Enqueue($child.FullName)
    }
  }
  $bestSpec = ''; $bestCole = ''; $bestGc = ''
  $bestScore = 0
  $bestTime = [datetime]::MinValue
  foreach ($key in @($groups.Keys)) {
    $g = $groups[$key]
    $score = 0
    foreach ($kind in @('specview', 'cole', 'gc')) {
      if (-not [string]::IsNullOrWhiteSpace($g[$kind])) { $score++ }
    }
    if ($score -gt $bestScore -or ($score -eq $bestScore -and $score -gt 0 -and $g.time -gt $bestTime)) {
      $bestScore = $score
      $bestTime = $g.time
      $bestSpec = $g.specview
      $bestCole = $g.cole
      $bestGc = $g.gc
    }
  }
  return [pscustomobject]@{ specview = $bestSpec; cole = $bestCole; gc = $bestGc; score = $bestScore }
}
function Find-ResultsZip {
  $places = New-Object System.Collections.Generic.List[string]
  foreach ($home in @($HOME, $env:USERPROFILE, $env:HOME)) {
    if ([string]::IsNullOrWhiteSpace($home)) { continue }
    [void]$places.Add((Join-Path $home 'Downloads'))
    [void]$places.Add((Join-Path $home 'Desktop'))
  }
  [void]$places.Add($repoRoot)
  [void]$places.Add((Join-Path $repoRoot 'Data'))
  $newest = $null
  $seen = @{}
  foreach ($dir in $places) {
    if ($seen.ContainsKey($dir)) { continue }
    $seen[$dir] = $true
    if (-not (Test-Path -LiteralPath $dir -PathType Container)) { continue }
    foreach ($f in @(Get-ChildItem -LiteralPath $dir -File -Filter 'minipilot-results-*.zip' -ErrorAction SilentlyContinue)) {
      if ($null -eq $newest -or $f.LastWriteTimeUtc -gt $newest.LastWriteTimeUtc) { $newest = $f }
    }
  }
  return $newest
}
function Import-DownloadedResults {
  # Download all results writes minipilot-results-*.zip. When Data/ has no
  # stream folders yet, unpack the newest of those zips into Data/.
  $dataRoot = Join-Path $repoRoot 'Data'
  if ((Find-DataStreams $dataRoot).score -gt 0) { return $dataRoot }
  $zip = Find-ResultsZip
  if ($null -eq $zip) { return $dataRoot }
  if (-not (Test-Path -LiteralPath $dataRoot)) { New-Item -ItemType Directory -Path $dataRoot | Out-Null }
  $staging = Join-Path ([IO.Path]::GetTempPath()) ('minipilot-data-' + [guid]::NewGuid().ToString('N'))
  New-Item -ItemType Directory -Path $staging | Out-Null
  try {
    [IO.Compression.ZipFile]::ExtractToDirectory($zip.FullName, $staging)
    foreach ($item in @(Get-ChildItem -LiteralPath $staging -Force)) {
      $dest = Join-Path $dataRoot $item.Name
      if (Test-Path -LiteralPath $dest) { Remove-Item -LiteralPath $dest -Recurse -Force }
      Move-Item -LiteralPath $item.FullName -Destination $dest
    }
  } finally {
    if (Test-Path -LiteralPath $staging) { Remove-Item -LiteralPath $staging -Recurse -Force -ErrorAction SilentlyContinue }
  }
  return $dataRoot
}
function Save-Locations {
  $obj = [pscustomobject]@{
    specview = $script:locations.specview
    cole = $script:locations.cole
    gc = $script:locations.gc
    calibration = $script:locations.calibration
    injectionTable = $script:locations.injectionTable
  }
  [IO.File]::WriteAllText($pathsFile, ($obj | ConvertTo-Json -Compress))
  $sampleRoot = Join-Path $repoRoot 'sample'
  $dataRoot = Import-DownloadedResults
  $found = Find-DataStreams $dataRoot
  $spec = Join-Path $sampleRoot (Join-Path 'SpecViewShareddata' 'CopyLogsSpecViewData')
  $cole = Join-Path $sampleRoot 'ColePalmerSharedData'
  $gc = Join-Path $sampleRoot (Join-Path 'TotalChromSharedData' 'CopyLogsToSharedLabDrop')
  if ($found.score -gt 0) {
    if (-not [string]::IsNullOrWhiteSpace($found.specview)) { $spec = [string]$found.specview }
    if (-not [string]::IsNullOrWhiteSpace($found.cole)) { $cole = [string]$found.cole }
    if (-not [string]::IsNullOrWhiteSpace($found.gc)) { $gc = [string]$found.gc }
  }
  if (-not (Test-Path -LiteralPath $script:locations.calibration -PathType Container)) {
    $cal = $null
    if (Test-Path -LiteralPath $dataRoot -PathType Container) {
      $cal = Get-ChildItem -LiteralPath $dataRoot -Recurse -File -Filter 'calibration-*.json' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    }
    if ($null -ne $cal) {
      $dir = Join-Path $dataRoot 'run-variables'
      if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
      $dest = Join-Path $dir 'run.json'
      if (-not (Test-Path -LiteralPath $dest)) { Copy-Item -LiteralPath $cal.FullName -Destination $dest }
      $script:locations.calibration = $dir
    } else {
      $script:locations.calibration = Join-Path $sampleRoot 'livedashboardvariables'
    }
  }
  if (-not (Test-Path -LiteralPath $script:locations.injectionTable -PathType Leaf)) {
    $csv = $null
    if (Test-Path -LiteralPath $dataRoot -PathType Container) {
      $csv = Get-ChildItem -LiteralPath $dataRoot -Recurse -File -Filter 'results-table-*.csv' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending | Select-Object -First 1
    }
    if ($null -ne $csv) { $script:locations.injectionTable = $csv.FullName }
    else { $script:locations.injectionTable = Join-Path (Join-Path $sampleRoot 'InjectionTables') 'injection-table.csv' }
  }
  $script:varDir = $script:locations.calibration
  if (-not (Test-Path -LiteralPath $script:varDir)) { New-Item -ItemType Directory -Path $script:varDir | Out-Null }
  [Trend]::UseLocations($script:locations.specview, $script:locations.cole, $script:locations.gc)
  Apply-TrendFeed $spec $cole $gc
  if ($script:pub) {
    $script:pub.Specview = [string]$script:locations.specview
    $script:pub.Cole = [string]$script:locations.cole
    $script:pub.Gc = [string]$script:locations.gc
  }
}
$script:trendGate = New-Object object
$script:pub = [hashtable]::Synchronized(@{
  Enabled = $false
  Kick = $false
  Disconnect = $false
  VarsJson = ''
  Url = 'https://minipilot.jayhasty.com/api/ingest'
  Token = ''
  LastError = ''
  LastAt = ''
  Specview = ''
  Cole = ''
  Gc = ''
  Notes = ''
  NotesAt = ''
  NotesPath = ''
  Gate = $script:trendGate
  TrendJson = ''
  TrendVars = ''
  TrendAt = [datetime]::MinValue
  PointsJson = ''
  PointsVars = ''
  PointsAt = [datetime]::MinValue
})
function Import-PublishConfig {
  $candidates = @(Join-Path $PSScriptRoot 'publish.json')
  if ($env:USERPROFILE) { $candidates += (Join-Path $env:USERPROFILE '.minipilot-publish.json') }
  foreach ($file in $candidates) {
    if (-not (Test-Path -LiteralPath $file)) { continue }
    try {
      $doc = Get-Content -Raw -LiteralPath $file | ConvertFrom-Json
      if ($doc.url) { $script:pub.Url = [string]$doc.url }
      if ($doc.token) { $script:pub.Token = [string]$doc.token }
      break
    } catch {
      $script:pub.LastError = "Could not read $file"
    }
  }
  if ($env:MINIPILOT_PUBLISH_URL) { $script:pub.Url = [string]$env:MINIPILOT_PUBLISH_URL }
  if ($env:MINIPILOT_PUBLISH_TOKEN) { $script:pub.Token = [string]$env:MINIPILOT_PUBLISH_TOKEN }
}
function Invoke-Trend([scriptblock]$Action) {
  [System.Threading.Monitor]::Enter($script:trendGate)
  try { return & $Action }
  finally { [System.Threading.Monitor]::Exit($script:trendGate) }
}
$script:previousFile = Join-Path $PSScriptRoot 'previous.json'
$script:storedSpec = ''
$script:storedCole = ''
$script:storedGc = ''
$script:previous = [pscustomobject]@{
  active = $false
  source = ''
  specview = ''
  cole = ''
  gc = ''
  varsFile = ''
}
function Write-Previous {
  $json = ($script:previous | ConvertTo-Json -Compress) + "`n"
  $utf8 = New-Object System.Text.UTF8Encoding $false
  [IO.File]::WriteAllText($script:previousFile, $json, $utf8)
}
function Read-Previous {
  if (-not (Test-Path -LiteralPath $script:previousFile)) { return }
  try {
    $doc = Get-Content -Raw -LiteralPath $script:previousFile | ConvertFrom-Json
  } catch { return }
  $script:previous.active = [bool]$doc.active
  $script:previous.source = [string]$doc.source
  $script:previous.specview = [string]$doc.specview
  $script:previous.cole = [string]$doc.cole
  $script:previous.gc = [string]$doc.gc
  $script:previous.varsFile = [string]$doc.varsFile
}
function Test-PreviousDirs {
  foreach ($p in @($script:previous.specview, $script:previous.cole, $script:previous.gc)) {
    if (-not [string]::IsNullOrWhiteSpace($p) -and (Test-Path -LiteralPath $p -PathType Container)) { return $true }
  }
  return $false
}
function Clear-PreviousFields {
  $script:previous.active = $false
  $script:previous.source = ''
  $script:previous.specview = ''
  $script:previous.cole = ''
  $script:previous.gc = ''
  $script:previous.varsFile = ''
}
function Apply-TrendFeed([string]$spec, [string]$cole, [string]$gc) {
  if (-not [string]::IsNullOrWhiteSpace($spec)) { $script:storedSpec = $spec }
  if (-not [string]::IsNullOrWhiteSpace($cole)) { $script:storedCole = $cole }
  if (-not [string]::IsNullOrWhiteSpace($gc)) { $script:storedGc = $gc }
  $force = [bool]$script:previous.active
  if ($force) {
    Invoke-Trend {
      [Trend]::UsePrevious($true, [string]$script:previous.specview, [string]$script:previous.cole, [string]$script:previous.gc)
    } | Out-Null
  } else {
    Invoke-Trend {
      [Trend]::UsePrevious($false, [string]$script:storedSpec, [string]$script:storedCole, [string]$script:storedGc)
    } | Out-Null
  }
}
function Get-LocationsResponse {
  return [pscustomobject]@{
    specview = [string]$script:locations.specview
    cole = [string]$script:locations.cole
    gc = [string]$script:locations.gc
    calibration = [string]$script:locations.calibration
    injectionTable = [string]$script:locations.injectionTable
    previous = [pscustomobject]@{
      active = [bool]$script:previous.active
      source = [string]$script:previous.source
      specview = [string]$script:previous.specview
      cole = [string]$script:previous.cole
      gc = [string]$script:previous.gc
    }
  }
}
function Find-RunCalibration([string]$root) {
  if ([string]::IsNullOrWhiteSpace($root) -or -not (Test-Path -LiteralPath $root -PathType Container)) { return '' }
  $cal = Get-ChildItem -LiteralPath $root -Recurse -File -Filter 'calibration-*.json' -ErrorAction SilentlyContinue |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
  if ($null -eq $cal) { return '' }
  return [string]$cal.FullName
}
function Expand-ZipSafe([string]$zipPath, [string]$dest) {
  if (-not (Test-Path -LiteralPath $dest)) { New-Item -ItemType Directory -Path $dest | Out-Null }
  $fullRoot = [IO.Path]::GetFullPath($dest)
  $prefix = $fullRoot.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
  $zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
  try {
    foreach ($entry in $zip.Entries) {
      $name = ([string]$entry.FullName).Replace('\', '/').TrimStart('/')
      if ([string]::IsNullOrWhiteSpace($name)) { continue }
      if ($name -match '(^|/)\.\.(/|$)') { continue }
      $rel = $name.Replace('/', [IO.Path]::DirectorySeparatorChar)
      $target = [IO.Path]::GetFullPath((Join-Path $dest $rel))
      $inside = $target.Equals($fullRoot, [StringComparison]::OrdinalIgnoreCase) -or $target.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)
      if (-not $inside) { continue }
      if ($name.EndsWith('/')) {
        if (-not (Test-Path -LiteralPath $target)) { New-Item -ItemType Directory -Path $target | Out-Null }
        continue
      }
      $parent = Split-Path -Parent $target
      if (-not (Test-Path -LiteralPath $parent)) { New-Item -ItemType Directory -Path $parent -Force | Out-Null }
      [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
    }
  } finally { $zip.Dispose() }
}
function Use-FoundRun([string]$root, [string]$source) {
  $found = Find-DataStreams $root
  if ($found.score -lt 1) { throw 'No .log, .rst, or .csv stream files were found inside' }
  $script:previous.active = $true
  $script:previous.source = $source
  $script:previous.specview = [string]$found.specview
  $script:previous.cole = [string]$found.cole
  $script:previous.gc = [string]$found.gc
  $script:previous.varsFile = Find-RunCalibration $root
  Write-Previous
  Apply-TrendFeed $script:storedSpec $script:storedCole $script:storedGc
}
function Import-PreviousSource([string]$path) {
  $path = ([string]$path).Trim()
  if ([string]::IsNullOrWhiteSpace($path)) { throw 'Choose a zip file or a folder' }
  if (-not (Test-Path -LiteralPath $path)) { throw 'That path was not found' }
  $item = Get-Item -LiteralPath $path
  if ($item.PSIsContainer) {
    Use-FoundRun $item.FullName $item.FullName
    return
  }
  if ($item.Extension -notmatch '^\.zip$') { throw 'Choose the results zip, or a folder of .log, .rst, and .csv files' }
  $safe = [IO.Path]::GetFileNameWithoutExtension($item.Name)
  $safe = [regex]::Replace($safe, '[^\w .\-]+', '').Trim()
  if ([string]::IsNullOrWhiteSpace($safe)) { $safe = 'previous-run' }
  $dest = Join-Path (Join-Path (Join-Path $repoRoot 'Data') 'runs') $safe
  if (Test-Path -LiteralPath $dest) { Remove-Item -LiteralPath $dest -Recurse -Force }
  Expand-ZipSafe $item.FullName $dest
  Use-FoundRun $dest $item.FullName
}
function Import-PreviousUpload([string]$name, [byte[]]$bytes) {
  if ($null -eq $bytes -or $bytes.Length -lt 4 -or $bytes[0] -ne 0x50 -or $bytes[1] -ne 0x4B) { throw 'That file is not a zip' }
  if ($bytes.Length -gt 80MB) { throw 'That zip is larger than 80 MB' }
  $leaf = [IO.Path]::GetFileName($name)
  if ([string]::IsNullOrWhiteSpace($leaf)) { $leaf = 'previous-run.zip' }
  if (-not $leaf.EndsWith('.zip')) { $leaf = $leaf + '.zip' }
  $tmp = Join-Path ([IO.Path]::GetTempPath()) ('minipilot-prev-' + [guid]::NewGuid().ToString('N') + '.zip')
  [IO.File]::WriteAllBytes($tmp, $bytes)
  try {
    $safe = [IO.Path]::GetFileNameWithoutExtension($leaf)
    $safe = [regex]::Replace($safe, '[^\w .\-]+', '').Trim()
    if ([string]::IsNullOrWhiteSpace($safe)) { $safe = 'previous-run' }
    $dest = Join-Path (Join-Path (Join-Path $repoRoot 'Data') 'runs') $safe
    if (Test-Path -LiteralPath $dest) { Remove-Item -LiteralPath $dest -Recurse -Force }
    Expand-ZipSafe $tmp $dest
    Use-FoundRun $dest $leaf
  } finally {
    Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
  }
}
function Clear-PreviousRun {
  Clear-PreviousFields
  Write-Previous
  Apply-TrendFeed $script:storedSpec $script:storedCole $script:storedGc
}
function Publish-Status {
  return [pscustomobject]@{
    enabled = [bool]$script:pub.Enabled
    configured = -not [string]::IsNullOrWhiteSpace([string]$script:pub.Token)
    lastError = [string]$script:pub.LastError
    lastAt = [string]$script:pub.LastAt
    url = [string]$script:pub.Url
  }
}
Import-PublishConfig
Read-Previous
if ($script:previous.active -and -not (Test-PreviousDirs)) { Clear-PreviousFields; Write-Previous }
Save-Locations
if (-not [string]::IsNullOrWhiteSpace([string]$script:pub.Token)) {
  $script:pub.Enabled = $true
  $script:pub.Kick = $true
} else {
  $script:pub.LastError = "Copy live/publish.json onto this computer, next to server.ps1."
}

$publishRs = [runspacefactory]::CreateRunspace()
$publishRs.Open()
$publisher = [powershell]::Create()
$publisher.Runspace = $publishRs
[void]$publisher.AddScript(@'
param($sync, $trendPath)
$ErrorActionPreference = "Stop"
try { [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12 } catch {}
if (-not ("Trend" -as [type])) { Add-Type -Path $trendPath }
function As-Text($v) {
  if ($null -eq $v) { return "" }
  return [string]::Format([Globalization.CultureInfo]::InvariantCulture, "{0}", $v)
}
function Points-FromVars([string]$varsJson) {
  $h2m = ""; $h2b = ""; $com = ""; $cob = ""; $co2m = ""; $co2b = ""; $ch4m = ""; $ch4b = ""
  $feedH2 = ""; $feedCo = ""; $feedCo2 = ""; $feedCh4 = ""; $feedN2 = ""
  if (-not [string]::IsNullOrWhiteSpace($varsJson)) {
    $doc = $varsJson | ConvertFrom-Json
    $cal = $doc.calibration
    $feed = $doc.feed
    if ($cal -and $cal.h2) { $h2m = As-Text $cal.h2.slope; $h2b = As-Text $cal.h2.intercept }
    if ($cal -and $cal.co) { $com = As-Text $cal.co.slope; $cob = As-Text $cal.co.intercept }
    if ($cal -and $cal.co2) { $co2m = As-Text $cal.co2.slope; $co2b = As-Text $cal.co2.intercept }
    if ($cal -and $cal.ch4) { $ch4m = As-Text $cal.ch4.slope; $ch4b = As-Text $cal.ch4.intercept }
    if ($feed) { $feedH2 = As-Text $feed.h2; $feedCo = As-Text $feed.co; $feedCo2 = As-Text $feed.co2; $feedCh4 = As-Text $feed.ch4; $feedN2 = As-Text $feed.n2 }
  }
  return [Trend]::BuildPoints($h2m, $h2b, $com, $cob, $co2m, $co2b, $ch4m, $ch4b, $feedH2, $feedCo, $feedCo2, $feedCh4, $feedN2)
}
function Adopt-RemoteNotes {
  $getUrl = ([string]$sync.Url) -replace '/api/ingest$','/api/snapshot'
  if ([string]::IsNullOrWhiteSpace($getUrl) -or $getUrl -eq [string]$sync.Url) { return }
  $req = [System.Net.HttpWebRequest]::Create($getUrl)
  $req.Method = 'GET'
  $req.Timeout = 8000
  $resp = $req.GetResponse()
  try {
    $reader = New-Object IO.StreamReader($resp.GetResponseStream())
    try { $raw = $reader.ReadToEnd() } finally { $reader.Dispose() }
  } finally { $resp.Close() }
  $doc = $raw | ConvertFrom-Json
  $remote = ''
  $remoteAt = ''
  if ($null -ne $doc.notes) { $remote = [string]$doc.notes }
  $atMatch = [regex]::Match($raw, '"notesAt"\s*:\s*"([^"]*)"')
  if ($atMatch.Success) { $remoteAt = $atMatch.Groups[1].Value }
  if ([string]::IsNullOrWhiteSpace($remoteAt)) { return }
  $path = [string]$sync.NotesPath
  [System.Threading.Monitor]::Enter($sync.Gate)
  try {
    $localAt = [string]$sync.NotesAt
    if (-not [string]::IsNullOrWhiteSpace($localAt) -and $remoteAt -le $localAt) { return }
    if ($remote -eq [string]$sync.Notes) {
      $sync.NotesAt = $remoteAt
      return
    }
    if (-not [string]::IsNullOrWhiteSpace($path)) {
      $dir = Split-Path -Parent $path
      if ($dir -and -not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir | Out-Null }
      $utf8 = New-Object Text.UTF8Encoding $false
      [IO.File]::WriteAllText($path, $remote, $utf8)
    }
    $sync.Notes = $remote
    $sync.NotesAt = $remoteAt
  } finally { [System.Threading.Monitor]::Exit($sync.Gate) }
}
function Post-Snapshot([string]$payload) {
  $req = [System.Net.HttpWebRequest]::Create([string]$sync.Url)
  $req.Method = "POST"
  $req.ContentType = "application/json; charset=utf-8"
  $req.Headers["Authorization"] = "Bearer " + [string]$sync.Token
  $req.Timeout = 20000
  $bytes = [Text.Encoding]::UTF8.GetBytes($payload)
  $req.ContentLength = $bytes.Length
  $stream = $req.GetRequestStream()
  try { $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Close() }
  $resp = $req.GetResponse()
  try {
    $code = [int]$resp.StatusCode
    if ($code -lt 200 -or $code -ge 300) { throw "The website returned $code" }
  } finally { $resp.Close() }
  $sync.LastError = ""
  $sync.LastAt = [DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
}
$next = [datetime]::MinValue
while ($true) {
  try {
    Start-Sleep -Milliseconds 400
    $disconnect = [bool]$sync.Disconnect
    $kick = [bool]$sync.Kick
    $enabled = [bool]$sync.Enabled
    if (-not $disconnect -and -not $kick -and -not $enabled) { continue }
    if (-not $disconnect -and -not $kick -and [datetime]::UtcNow -lt $next) { continue }
    $sync.Kick = $false
    if ([string]::IsNullOrWhiteSpace([string]$sync.Token)) {
      $sync.LastError = "Copy live/publish.json onto this computer, next to server.ps1."
      $sync.Enabled = $false
      $sync.Disconnect = $false
      continue
    }
    if ($disconnect) {
      $sync.Disconnect = $false
      Post-Snapshot '{"connected":false}'
      continue
    }
    if (-not $enabled) { continue }
    try { Adopt-RemoteNotes } catch { }
    $next = [datetime]::UtcNow.AddSeconds(3)
    [System.Threading.Monitor]::Enter($sync.Gate)
    try {
      [Trend]::UseLocations([string]$sync.Specview, [string]$sync.Cole, [string]$sync.Gc)
      $fh2 = ""; $fco = ""; $fco2 = ""; $fch4 = ""; $fn2 = ""
      $h2m = ""; $h2b = ""; $com = ""; $cob = ""; $co2m = ""; $co2b = ""; $ch4m = ""; $ch4b = ""
      $varsNow = [string]$sync.VarsJson
      if (-not [string]::IsNullOrWhiteSpace($varsNow)) {
        $docNow = $varsNow | ConvertFrom-Json
        $feedDoc = $docNow.feed
        if ($feedDoc) { $fh2 = As-Text $feedDoc.h2; $fco = As-Text $feedDoc.co; $fco2 = As-Text $feedDoc.co2; $fch4 = As-Text $feedDoc.ch4; $fn2 = As-Text $feedDoc.n2 }
        $calNow = $docNow.calibration
        if ($calNow -and $calNow.h2) { $h2m = As-Text $calNow.h2.slope; $h2b = As-Text $calNow.h2.intercept }
        if ($calNow -and $calNow.co) { $com = As-Text $calNow.co.slope; $cob = As-Text $calNow.co.intercept }
        if ($calNow -and $calNow.co2) { $co2m = As-Text $calNow.co2.slope; $co2b = As-Text $calNow.co2.intercept }
        if ($calNow -and $calNow.ch4) { $ch4m = As-Text $calNow.ch4.slope; $ch4b = As-Text $calNow.ch4.intercept }
      }
      $trend = [Trend]::BuildJson($fh2, $fco, $fco2, $fch4, $fn2, $h2m, $h2b, $com, $cob, $co2m, $co2b, $ch4m, $ch4b)
      $points = Points-FromVars $varsNow
      $sync.TrendJson = $trend
      $sync.PointsJson = $points
      $sync.TrendVars = $varsNow
      $sync.PointsVars = $varsNow
      $sync.TrendAt = [datetime]::UtcNow
      $sync.PointsAt = [datetime]::UtcNow
    } finally {
      [System.Threading.Monitor]::Exit($sync.Gate)
    }
    $vars = [string]$sync.VarsJson
    if ([string]::IsNullOrWhiteSpace($vars)) { $vars = "null" }
    $noteJson = ([pscustomobject]@{ notes = [string]$sync.Notes; notesAt = [string]$sync.NotesAt } | ConvertTo-Json -Compress)
    $noteFields = $noteJson.Trim().TrimStart('{').TrimEnd('}')
    Post-Snapshot ('{"connected":true,"vars":' + $vars + ',"trend":' + $trend + ',"points":' + $points + ',' + $noteFields + '}')
  } catch {
    $sync.LastError = $_.Exception.Message
  }
}
'@).AddArgument($script:pub).AddArgument((Join-Path $PSScriptRoot 'Trend.cs'))
$script:publishHandle = $publisher.BeginInvoke()

function Test-FreshCache($json, $vars, $at, $want) {
  if ([string]::IsNullOrWhiteSpace([string]$json)) { return $false }
  if ([string]$vars -ne [string]$want) { return $false }
  if ($at -isnot [datetime] -or $at -eq [datetime]::MinValue) { return $false }
  return (([datetime]::UtcNow) - $at).TotalSeconds -lt 8
}
function Send-Cached($ctx, $json) {
  Send-Bytes $ctx ([Text.Encoding]::UTF8.GetBytes([string]$json)) 'application/json; charset=utf-8' 200
}
function Send-Bytes($ctx, $bytes, $type, $status) {
  $ctx.Response.StatusCode = $status
  $ctx.Response.ContentType = $type
  $ctx.Response.ContentLength64 = $bytes.Length
  $ctx.Response.OutputStream.Write($bytes, 0, $bytes.Length)
}
function Send-Json($ctx, $obj, $status) {
  $json = $obj | ConvertTo-Json -Depth 8 -Compress
  Send-Bytes $ctx ([Text.Encoding]::UTF8.GetBytes($json)) 'application/json; charset=utf-8' $status
}
function Read-Body($req) {
  $enc = $req.ContentEncoding
  if (-not $enc) { $enc = [Text.Encoding]::UTF8 }
  $reader = New-Object IO.StreamReader($req.InputStream, $enc)
  try { return $reader.ReadToEnd() } finally { $reader.Dispose() }
}
$script:labNotesMax = 100000
function Format-TrendNumber($v) {
  if ($null -eq $v) { return '' }
  return [string]::Format([Globalization.CultureInfo]::InvariantCulture, '{0}', $v)
}
function Get-InjectionTableCsv($doc) {
  $cal = $doc.calibration
  $feed = $doc.feed
  return Invoke-Trend { [Trend]::BuildTable(
    $(if ($cal -and $cal.h2) { Format-TrendNumber $cal.h2.slope } else { '' }),
    $(if ($cal -and $cal.h2) { Format-TrendNumber $cal.h2.intercept } else { '' }),
    $(if ($cal -and $cal.co) { Format-TrendNumber $cal.co.slope } else { '' }),
    $(if ($cal -and $cal.co) { Format-TrendNumber $cal.co.intercept } else { '' }),
    $(if ($cal -and $cal.co2) { Format-TrendNumber $cal.co2.slope } else { '' }),
    $(if ($cal -and $cal.co2) { Format-TrendNumber $cal.co2.intercept } else { '' }),
    $(if ($cal -and $cal.ch4) { Format-TrendNumber $cal.ch4.slope } else { '' }),
    $(if ($cal -and $cal.ch4) { Format-TrendNumber $cal.ch4.intercept } else { '' }),
    $(if ($feed) { Format-TrendNumber $feed.h2 } else { '' }),
    $(if ($feed) { Format-TrendNumber $feed.co } else { '' }),
    $(if ($feed) { Format-TrendNumber $feed.co2 } else { '' }),
    $(if ($feed) { Format-TrendNumber $feed.ch4 } else { '' }),
    $(if ($feed) { Format-TrendNumber $feed.n2 } else { '' })
  ) }
}
function Get-LabNotesInfo {
  $gc = [string]$script:locations.gc
  if (-not [string]::IsNullOrWhiteSpace($gc) -and (Test-Path -LiteralPath $gc -PathType Container)) {
    $found = @(Get-ChildItem -LiteralPath $gc -Filter 'notesforrun_*.txt' -File | Sort-Object LastWriteTime -Descending)
    if ($found.Count -gt 0) { return @{ name = $found[0].Name; path = $found[0].FullName } }
  }
  $day = (Get-Date).ToString('yyyy-MM-dd')
  $name = "labnotes-$day.txt"
  return @{ name = $name; path = (Join-Path $script:varDir $name) }
}
function Read-LabNotes {
  $info = Get-LabNotesInfo
  $content = ''
  if (Test-Path -LiteralPath $info.path) { $content = [IO.File]::ReadAllText($info.path) }
  return @{ file = $info.name; content = $content; exists = (Test-Path -LiteralPath $info.path) }
}
function Write-Feedgas($raw) {
  if ([string]::IsNullOrWhiteSpace($raw)) { throw 'feed_required' }
  if (-not (Test-Path -LiteralPath $script:varDir)) { New-Item -ItemType Directory -Path $script:varDir | Out-Null }
  $name = 'feedgas.json'
  $utf8 = New-Object Text.UTF8Encoding $false
  [IO.File]::WriteAllText((Join-Path $script:varDir $name), [string]$raw, $utf8)
  return @{ file = $name }
}
function Write-LabNotes($content) {
  if ($null -eq $content) { $content = '' }
  $content = [string]$content
  if ($content.Length -gt $script:labNotesMax) { throw 'Lab notes are too long' }
  $info = Get-LabNotesInfo
  if (-not (Test-Path -LiteralPath $script:varDir)) { New-Item -ItemType Directory -Path $script:varDir | Out-Null }
  $utf8 = New-Object Text.UTF8Encoding $false
  [System.Threading.Monitor]::Enter($script:trendGate)
  try {
    [IO.File]::WriteAllText($info.path, $content, $utf8)
    $script:pub.Notes = $content
    $script:pub.NotesPath = [string]$info.path
    $script:pub.NotesAt = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ss.fffZ')
    $script:pub.Kick = $true
  } finally { [System.Threading.Monitor]::Exit($script:trendGate) }
  return @{ file = $info.name; content = $content }
}
function Publish-SavedNotes {
  $info = Get-LabNotesInfo
  $saved = Read-LabNotes
  $script:pub.Notes = [string]$saved.content
  $script:pub.NotesPath = [string]$info.path
  if ($saved.exists) {
    $script:pub.NotesAt = (Get-Item -LiteralPath $info.path).LastWriteTimeUtc.ToString('yyyy-MM-ddTHH:mm:ss.fffZ')
  }
  $script:pub.Kick = $true
}
function ConvertTo-CsvCell($value) {
  if ($null -eq $value) { return '' }
  $text = [string]::Format([Globalization.CultureInfo]::InvariantCulture, '{0}', $value)
  if ($text -match '[",\r\n]') { return '"' + $text.Replace('"', '""') + '"' }
  return $text
}
function Add-RunVariableRows($rows, $prefix, $value) {
  if ($null -eq $value -or $value -is [string] -or $value -is [bool] -or $value -is [ValueType] -or $value -is [decimal]) {
    [void]$rows.Add(@($prefix, $value))
    return
  }
  if ($value -is [System.Collections.IList]) {
    for ($i = 0; $i -lt $value.Count; $i++) {
      Add-RunVariableRows $rows ($prefix + "[$i]") $value[$i]
    }
    return
  }
  $props = @($value.PSObject.Properties)
  if ($props.Count -eq 0) {
    [void]$rows.Add(@($prefix, $value))
    return
  }
  foreach ($prop in $props) {
    $key = if ([string]::IsNullOrWhiteSpace($prefix)) { [string]$prop.Name } else { "$prefix.$($prop.Name)" }
    Add-RunVariableRows $rows $key $prop.Value
  }
}
function Add-ZipText($zip, $name, $text) {
  $entry = $zip.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
  $stream = $entry.Open()
  $writer = New-Object IO.StreamWriter($stream, (New-Object Text.UTF8Encoding $false))
  try { $writer.Write([string]$text) } finally { $writer.Dispose() }
}
function Add-ZipFolder($zip, $root, $prefix, $used) {
  if (-not (Test-Path -LiteralPath $root -PathType Container)) { return }
  Get-ChildItem -LiteralPath $root -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object {
    $file = $_
    if ($file.Name -eq 'PasswordForTotalChrom.txt') { return }
    $rel = $file.FullName.Substring($root.Length).TrimStart([char[]]@('\', '/'))
    $rel = ($rel -replace '\\', '/')
    $entryName = ($prefix.Trim('/') + '/' + $rel)
    $base = $entryName
    $n = 2
    while ($used.ContainsKey($entryName)) {
      $entryName = "$base-$n"
      $n++
    }
    $used[$entryName] = $true
    try {
      [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
        $zip, $file.FullName, $entryName, [IO.Compression.CompressionLevel]::Optimal)
    } catch { }
  }
}
function New-ResultsPack($doc, $notes) {
  $stamp = (Get-Date).ToString('yyyyMMdd-HHmmssfff')
  $zipName = "minipilot-results-$stamp.zip"
  $tmp = Join-Path ([IO.Path]::GetTempPath()) $zipName
  if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp -Force }
  $zip = [IO.Compression.ZipFile]::Open($tmp, [IO.Compression.ZipArchiveMode]::Create)
  try {
    $used = @{}
    $csv = Get-InjectionTableCsv $doc
    $tableFile = $script:locations.injectionTable
    $tableDir = Split-Path -Parent $tableFile
    if ($tableDir -and -not (Test-Path -LiteralPath $tableDir)) { New-Item -ItemType Directory -Path $tableDir | Out-Null }
    [IO.File]::WriteAllText($tableFile, $csv)
    Add-ZipText $zip "results-table-$stamp.csv" $csv
    $calDoc = [ordered]@{
      name = [string]$doc.name
      calibration = $doc.calibration
      feed = $doc.feed
      brooksN2 = $doc.brooksN2
      brooksH2 = $doc.brooksH2
    }
    Add-ZipText $zip "calibration-$stamp.json" ($calDoc | ConvertTo-Json -Depth 8)
    $rows = New-Object System.Collections.Generic.List[object]
    Add-RunVariableRows $rows '' ([pscustomobject]$calDoc)
    $lines = New-Object System.Collections.Generic.List[string]
    [void]$lines.Add('field,value')
    foreach ($row in $rows) {
      [void]$lines.Add(((ConvertTo-CsvCell $row[0]) + ',' + (ConvertTo-CsvCell $row[1])))
    }
    Add-ZipText $zip "run-variables-$stamp.csv" (($lines -join "`r`n") + "`r`n")
    $noteText = ''
    if ($null -ne $notes) {
      $saved = Write-LabNotes $notes
      $noteText = [string]$notes
    } else {
      $noteText = [string](Read-LabNotes).content
    }
    Add-ZipText $zip "labnotes-$stamp.txt" $noteText
    $feedText = ''
    if ($null -ne $doc.feed) { $feedText = $doc.feed | ConvertTo-Json -Depth 6 -Compress }
    else {
      $feedFile = Join-Path $script:varDir 'feedgas.json'
      if (Test-Path -LiteralPath $feedFile) { $feedText = [IO.File]::ReadAllText($feedFile) }
    }
    if (-not [string]::IsNullOrWhiteSpace($feedText)) { Add-ZipText $zip "feedgas-$stamp.json" $feedText }
    $rawRoot = "raw-$stamp"
    Add-ZipFolder $zip $script:locations.specview "$rawRoot/specview" $used
    Add-ZipFolder $zip $script:locations.cole "$rawRoot/cole" $used
    Add-ZipFolder $zip $script:locations.gc "$rawRoot/gc" $used
  } finally {
    $zip.Dispose()
  }
  $bytes = [IO.File]::ReadAllBytes($tmp)
  Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
  return @{ name = $zipName; bytes = $bytes }
}
function Get-ActiveRunFile {
  $dir = $script:varDir
  if (-not (Test-Path -LiteralPath $dir -PathType Container)) {
    New-Item -ItemType Directory -Path $dir | Out-Null
  }
  $files = @(Get-ChildItem -LiteralPath $dir -Filter '*.json' -File |
    Where-Object { $_.Name -ne 'feedgas.json' } |
    Sort-Object LastWriteTime -Descending)
  if ($files.Count -gt 0) { return $files[0].FullName }
  return (Join-Path $dir 'run.json')
}
function Keep-RunName([string]$raw, [string]$file) {
  if ($raw -notmatch '"name"\s*:\s*""') { return $raw }
  if (-not (Test-Path -LiteralPath $file)) { return $raw }
  $keep = [string](([IO.File]::ReadAllText($file)) | ConvertFrom-Json).name
  if ([string]::IsNullOrWhiteSpace($keep)) { return $raw }
  $escaped = $keep.Replace('\', '\\').Replace('"', '\"')
  return [regex]::Replace($raw, '"name"\s*:\s*""', ('"name":"' + $escaped + '"'), 1)
}
function Safe-Name($name) {
  if ([string]::IsNullOrWhiteSpace($name)) { return 'run-variables' }
  $clean = [regex]::Replace($name, '[^\w .\-]+', '').Trim().Trim('.')
  if ([string]::IsNullOrWhiteSpace($clean)) { return 'run-variables' }
  return $clean
}
function Pick-Path($save, $dir, $suggested) {
  $rs = [runspacefactory]::CreateRunspace()
  $rs.ApartmentState = 'STA'
  $rs.Open()
  $ps = [powershell]::Create()
  $ps.Runspace = $rs
  [void]$ps.AddScript({
    param($save, $dir, $suggested)
    Add-Type -AssemblyName System.Windows.Forms
    if ($save) {
      $d = New-Object System.Windows.Forms.SaveFileDialog
      $d.Title = 'Save run variables'
      $d.Filter = 'Run variables (*.json)|*.json'
      $d.InitialDirectory = $dir
      $d.FileName = $suggested
      if ($d.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) { return $d.FileName }
    } else {
      $d = New-Object System.Windows.Forms.OpenFileDialog
      $d.Title = 'Load run variables'
      $d.Filter = 'Run variables (*.json)|*.json'
      $d.InitialDirectory = $dir
      if ($d.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) { return $d.FileName }
    }
    return ''
  }).AddArgument([bool]$save).AddArgument($dir).AddArgument($suggested)
  try {
    $out = $ps.Invoke()
    if ($ps.HadErrors) { throw $ps.Streams.Error[0].Exception.Message }
    if ($out -and $out.Count -gt 0) { return [string]$out[0] }
    return ''
  } finally {
    $ps.Dispose()
    $rs.Dispose()
  }
}

function Find-Gh {
  $cmd = Get-Command gh -ErrorAction SilentlyContinue
  if ($cmd) { return $cmd.Source }
  foreach ($p in @('/usr/bin/gh', "$env:ProgramFiles\GitHub CLI\gh.exe")) {
    if (Test-Path -LiteralPath $p) { return $p }
  }
  return $null
}
function New-SupportIssue($email, $message, $files) {
  $gh = Find-Gh
  if (-not $gh) { throw 'GitHub CLI is not available on this computer, so the request could not be filed.' }
  $lines = @("Reply to: $email", "", $message)
  foreach ($file in @($files)) {
    if ($null -eq $file) { continue }
    $safe = Safe-AttachmentName ([string]$file.name)
    $type = Support-ContentType $safe ([string]$file.type)
    if (-not $type) { throw 'Attach a screenshot (png, jpg, gif, or webp), or a pdf, txt, csv, or log.' }
    $raw = [string]$file.data
    if ([string]::IsNullOrWhiteSpace($raw)) { continue }
    $bytes = [Convert]::FromBase64String(($raw -replace '\s', ''))
    if ($bytes.Length -gt 3MB) { throw ($safe + ' is larger than 3 MB') }
    $url = Send-SupportAttachment $gh $safe $type $bytes
    if ($type.StartsWith('image/')) { $lines += ""; $lines += "![$safe]($url)" }
    else { $lines += ""; $lines += "[$safe]($url)" }
  }
  $title = '[MiniPilotLiveAnalysis-SUPPORT] Request'
  $bodyText = $lines -join "`n"
  $payload = @{ title = $title; body = $bodyText } | ConvertTo-Json -Compress
  $tmp = New-TemporaryFile
  try {
    [IO.File]::WriteAllText($tmp.FullName, $payload)
    $rawOut = & $gh api --method POST repos/heyhastyjay/MiniPilotLiveAnalysis/issues --input $tmp.FullName 2>&1
    if ($LASTEXITCODE -ne 0) { throw ($rawOut | Out-String).Trim() }
    $issue = ($rawOut | Out-String) | ConvertFrom-Json
    return [pscustomobject]@{
      number = $issue.number
      url = $issue.html_url
      subject = $title
    }
  } finally {
    Remove-Item -LiteralPath $tmp.FullName -Force -ErrorAction SilentlyContinue
  }
}
function Safe-AttachmentName($name) {
  $base = [IO.Path]::GetFileName([string]$name)
  $base = [regex]::Replace($base, '[^\w.\-]+', '-').Trim('-')
  if ([string]::IsNullOrWhiteSpace($base)) { $base = 'attachment' }
  if ($base.Length -gt 80) { $base = $base.Substring($base.Length - 80) }
  return $base
}
function Support-ContentType($name, $type) {
  $type = ([string]$type).ToLowerInvariant().Trim()
  $map = @{
    'image/png' = 'image/png'
    'image/jpeg' = 'image/jpeg'
    'image/jpg' = 'image/jpeg'
    'image/gif' = 'image/gif'
    'image/webp' = 'image/webp'
    'application/pdf' = 'application/pdf'
    'text/plain' = 'text/plain'
    'text/csv' = 'text/csv'
    'text/x-log' = 'text/plain'
  }
  if ($map.ContainsKey($type)) { return $map[$type] }
  switch ([IO.Path]::GetExtension($name).ToLowerInvariant()) {
    '.png' { return 'image/png' }
    '.jpg' { return 'image/jpeg' }
    '.jpeg' { return 'image/jpeg' }
    '.gif' { return 'image/gif' }
    '.webp' { return 'image/webp' }
    '.pdf' { return 'application/pdf' }
    '.txt' { return 'text/plain' }
    '.log' { return 'text/plain' }
    '.csv' { return 'text/csv' }
    default { return $null }
  }
}
function Get-SupportRepoId($gh) {
  if ($script:supportRepoId) { return $script:supportRepoId }
  $raw = & $gh api repos/heyhastyjay/MiniPilotLiveAnalysis --jq .id 2>&1
  if ($LASTEXITCODE -ne 0) { throw 'Could not look up the GitHub repository for this ticket.' }
  $script:supportRepoId = [string]$raw.Trim()
  return $script:supportRepoId
}
function Send-SupportAttachment($gh, $name, $type, $bytes) {
  $token = (& $gh auth token 2>$null | Out-String).Trim()
  if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($token)) {
    throw 'GitHub CLI is not signed in, so the file could not be attached.'
  }
  $repoId = Get-SupportRepoId $gh
  $query = 'name=' + [Uri]::EscapeDataString($name) + '&content_type=' + [Uri]::EscapeDataString($type) + '&repository_id=' + $repoId
  $uri = 'https://uploads.github.com/user-attachments/assets?' + $query
  $client = [Net.Http.HttpClient]::new()
  $client.Timeout = [TimeSpan]::FromSeconds(60)
  try {
    $req = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Post, $uri)
    [void]$req.Headers.TryAddWithoutValidation('Authorization', 'Bearer ' + $token)
    [void]$req.Headers.TryAddWithoutValidation('Accept', 'application/json')
    [void]$req.Headers.TryAddWithoutValidation('User-Agent', 'minipilot-live')
    $content = [Net.Http.ByteArrayContent]::new($bytes)
    [void]$content.Headers.TryAddWithoutValidation('Content-Type', $type)
    $req.Content = $content
    $resp = $client.SendAsync($req).GetAwaiter().GetResult()
    $text = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    if (-not $resp.IsSuccessStatusCode) {
      $snip = $text
      if ($snip.Length -gt 180) { $snip = $snip.Substring(0, 180) }
      throw ("Could not attach " + $name + " (" + [int]$resp.StatusCode + "). " + $snip)
    }
    $parsed = $text | ConvertFrom-Json
    if ([string]::IsNullOrWhiteSpace([string]$parsed.url)) { throw ("Could not attach " + $name) }
    return [string]$parsed.url
  } finally {
    $client.Dispose()
  }
}

Publish-SavedNotes
$listener = New-Object System.Net.HttpListener
$prefix = 'http://127.0.0.1:8765/'
$listener.Prefixes.Add($prefix)
$listener.Start()
Write-Host "trend server $prefix"

while ($listener.IsListening) {
  $ctx = $null
  try { $ctx = $listener.GetContext() }
  catch {
    if (-not $listener.IsListening) { break }
    Write-Host $_
    continue
  }
  try {
    $ctx.Response.Headers['Cache-Control'] = 'no-store'
    $path = $ctx.Request.Url.AbsolutePath
    if ($path -eq '/igit.png') {
      $file = Join-Path $PSScriptRoot 'igit.png'
      $bytes = [IO.File]::ReadAllBytes($file)
      Send-Bytes $ctx $bytes 'image/png' 200
    } elseif ($path -eq '/specview-stirred.png') {
      $file = Join-Path $PSScriptRoot 'specview-stirred.png'
      $bytes = [IO.File]::ReadAllBytes($file)
      Send-Bytes $ctx $bytes 'image/png' 200
    } elseif ($path -eq '/specview-packed.png') {
      $file = Join-Path $PSScriptRoot 'specview-packed.png'
      $bytes = [IO.File]::ReadAllBytes($file)
      Send-Bytes $ctx $bytes 'image/png' 200
    } elseif ($path -eq '/api/publish' -and $ctx.Request.HttpMethod -eq 'GET') {
      Send-Json $ctx (Publish-Status) 200
    } elseif ($path -eq '/api/publish' -and $ctx.Request.HttpMethod -eq 'POST') {
      $doc = (Read-Body $ctx.Request) | ConvertFrom-Json
      $turnOn = $false
      if ($null -ne $doc.enabled) { $turnOn = [bool]$doc.enabled }
      if ($doc.vars) { $script:pub.VarsJson = ($doc.vars | ConvertTo-Json -Depth 8 -Compress) }
      if ($turnOn -and [string]::IsNullOrWhiteSpace([string]$script:pub.Token)) {
        $script:pub.Enabled = $false
        Send-Json $ctx @{ error = 'Copy live/publish.json onto this computer, next to server.ps1.' } 400
      } else {
        if ($script:pub.Enabled -and -not $turnOn) { $script:pub.Disconnect = $true }
        $script:pub.Enabled = $turnOn
        if ($turnOn) { $script:pub.Kick = $true }
        Send-Json $ctx (Publish-Status) 200
      }
    } elseif ($path -eq '/api/trend' -and $ctx.Request.HttpMethod -eq 'POST') {
      $raw = Read-Body $ctx.Request
      if (-not [string]::IsNullOrWhiteSpace($raw)) { $script:pub.VarsJson = $raw }
      if (Test-FreshCache $script:pub.TrendJson $script:pub.TrendVars $script:pub.TrendAt $raw) {
        Send-Cached $ctx $script:pub.TrendJson
      } else {
      $doc = $raw | ConvertFrom-Json
      $feed = $doc.feed
      $cal = $doc.calibration
      $json = Invoke-Trend { [Trend]::BuildJson(
        $(if ($feed) { Format-TrendNumber $feed.h2 } else { '' }),
        $(if ($feed) { Format-TrendNumber $feed.co } else { '' }),
        $(if ($feed) { Format-TrendNumber $feed.co2 } else { '' }),
        $(if ($feed) { Format-TrendNumber $feed.ch4 } else { '' }),
        $(if ($feed) { Format-TrendNumber $feed.n2 } else { '' }),
        $(if ($cal -and $cal.h2) { Format-TrendNumber $cal.h2.slope } else { '' }),
        $(if ($cal -and $cal.h2) { Format-TrendNumber $cal.h2.intercept } else { '' }),
        $(if ($cal -and $cal.co) { Format-TrendNumber $cal.co.slope } else { '' }),
        $(if ($cal -and $cal.co) { Format-TrendNumber $cal.co.intercept } else { '' }),
        $(if ($cal -and $cal.co2) { Format-TrendNumber $cal.co2.slope } else { '' }),
        $(if ($cal -and $cal.co2) { Format-TrendNumber $cal.co2.intercept } else { '' }),
        $(if ($cal -and $cal.ch4) { Format-TrendNumber $cal.ch4.slope } else { '' }),
        $(if ($cal -and $cal.ch4) { Format-TrendNumber $cal.ch4.intercept } else { '' })
      ) }
      $script:pub.TrendJson = $json
      $script:pub.TrendVars = $raw
      $script:pub.TrendAt = [datetime]::UtcNow
      Send-Bytes $ctx ([Text.Encoding]::UTF8.GetBytes($json)) 'application/json; charset=utf-8' 200
      }
    } elseif ($path -eq '/api/trend') {
      $saved = $null
      if (-not [string]::IsNullOrWhiteSpace([string]$script:pub.VarsJson)) { $saved = ([string]$script:pub.VarsJson) | ConvertFrom-Json }
      $feed = $null
      $cal = $null
      if ($saved) { $feed = $saved.feed; $cal = $saved.calibration }
      $json = Invoke-Trend { [Trend]::BuildJson(
        $(if ($feed) { Format-TrendNumber $feed.h2 } else { '' }),
        $(if ($feed) { Format-TrendNumber $feed.co } else { '' }),
        $(if ($feed) { Format-TrendNumber $feed.co2 } else { '' }),
        $(if ($feed) { Format-TrendNumber $feed.ch4 } else { '' }),
        $(if ($feed) { Format-TrendNumber $feed.n2 } else { '' }),
        $(if ($cal -and $cal.h2) { Format-TrendNumber $cal.h2.slope } else { '' }),
        $(if ($cal -and $cal.h2) { Format-TrendNumber $cal.h2.intercept } else { '' }),
        $(if ($cal -and $cal.co) { Format-TrendNumber $cal.co.slope } else { '' }),
        $(if ($cal -and $cal.co) { Format-TrendNumber $cal.co.intercept } else { '' }),
        $(if ($cal -and $cal.co2) { Format-TrendNumber $cal.co2.slope } else { '' }),
        $(if ($cal -and $cal.co2) { Format-TrendNumber $cal.co2.intercept } else { '' }),
        $(if ($cal -and $cal.ch4) { Format-TrendNumber $cal.ch4.slope } else { '' }),
        $(if ($cal -and $cal.ch4) { Format-TrendNumber $cal.ch4.intercept } else { '' })
      ) }
      Send-Bytes $ctx ([Text.Encoding]::UTF8.GetBytes($json)) 'application/json; charset=utf-8' 200
    } elseif ($path -eq '/api/vars/list') {
      if (-not (Test-Path -LiteralPath $script:varDir -PathType Container)) {
        Send-Bytes $ctx ([Text.Encoding]::UTF8.GetBytes('[]')) 'application/json; charset=utf-8' 200
      } else {
      $files = @(Get-ChildItem -LiteralPath $script:varDir -Filter '*.json' -File | Sort-Object LastWriteTime -Descending)
      $parts = foreach ($f in $files) {
        ConvertTo-Json -InputObject ([pscustomobject]@{ name = $f.BaseName; file = $f.FullName }) -Depth 4 -Compress
      }
      $json = '[' + ($parts -join ',') + ']'
      Send-Bytes $ctx ([Text.Encoding]::UTF8.GetBytes($json)) 'application/json; charset=utf-8' 200
      }
    } elseif ($path -eq '/api/vars/current') {
      $file = Get-ActiveRunFile
      if ($script:previous.active -and -not [string]::IsNullOrWhiteSpace([string]$script:previous.varsFile) -and (Test-Path -LiteralPath $script:previous.varsFile)) {
        $file = [string]$script:previous.varsFile
      }
      if (-not (Test-Path -LiteralPath $file)) { Send-Json $ctx @{} 200 }
      else {
        $text = [IO.File]::ReadAllText($file)
        Send-Bytes $ctx ([Text.Encoding]::UTF8.GetBytes($text)) 'application/json; charset=utf-8' 200
      }
    } elseif ($path -eq '/api/vars/load') {
      $name = Safe-Name $ctx.Request.QueryString['name']
      $file = Join-Path $script:varDir ($name + '.json')
      if (-not (Test-Path $file)) { Send-Json $ctx @{ error = 'File not found' } 404 }
      else {
        $text = [IO.File]::ReadAllText($file)
        Send-Bytes $ctx ([Text.Encoding]::UTF8.GetBytes($text)) 'application/json; charset=utf-8' 200
      }
    } elseif ($path -eq '/api/vars/save' -and $ctx.Request.HttpMethod -eq 'POST') {
      $file = Get-ActiveRunFile
      $raw = Keep-RunName (Read-Body $ctx.Request) $file
      $folder = Split-Path -Parent $file
      if (-not (Test-Path -LiteralPath $folder)) { New-Item -ItemType Directory -Path $folder | Out-Null }
      [IO.File]::WriteAllText($file, $raw)
      Send-Json $ctx @{ file = $file } 200
    } elseif ($path -eq '/api/vars/save-as' -and $ctx.Request.HttpMethod -eq 'POST') {
      $raw = Read-Body $ctx.Request
      $doc = $raw | ConvertFrom-Json
      $suggested = (Safe-Name $doc.name) + '.json'
      $file = Pick-Path $true $script:varDir $suggested
      if ([string]::IsNullOrWhiteSpace($file)) { Send-Json $ctx @{ file = '' } 200 }
      else {
        if (-not $file.EndsWith('.json')) { $file = $file + '.json' }
        $folder = Split-Path $file -Parent
        if (-not (Test-Path $folder)) { New-Item -ItemType Directory -Path $folder | Out-Null }
        [IO.File]::WriteAllText($file, $raw)
        Send-Json $ctx @{ file = $file } 200
      }
    } elseif ($path -eq '/api/table' -and $ctx.Request.HttpMethod -eq 'POST') {
      $raw = Read-Body $ctx.Request
      $doc = $raw | ConvertFrom-Json
      $csv = Get-InjectionTableCsv $doc
      $tableFile = $script:locations.injectionTable
      $tableDir = Split-Path -Parent $tableFile
      if ($tableDir -and -not (Test-Path -LiteralPath $tableDir)) { New-Item -ItemType Directory -Path $tableDir | Out-Null }
      [IO.File]::WriteAllText($tableFile, $csv)
      $ctx.Response.Headers['Content-Disposition'] = 'attachment; filename="injection-table.csv"'
      Send-Bytes $ctx ([Text.Encoding]::UTF8.GetBytes($csv)) 'text/csv; charset=utf-8' 200
    } elseif ($path -eq '/api/feedgas' -and $ctx.Request.HttpMethod -eq 'POST') {
      try { Send-Json $ctx (Write-Feedgas (Read-Body $ctx.Request)) 200 }
      catch { Send-Json $ctx @{ error = 'Could not save feed gas' } 400 }
    } elseif ($path -eq '/api/lab-notes' -and $ctx.Request.HttpMethod -eq 'GET') {
      Send-Json $ctx (Read-LabNotes) 200
    } elseif ($path -eq '/api/lab-notes' -and $ctx.Request.HttpMethod -eq 'PUT') {
      $map = Read-JsonStrings (Read-Body $ctx.Request)
      if (-not $map.ContainsKey('content')) { Send-Json $ctx @{ error = 'content_required' } 400 }
      else {
        try { Send-Json $ctx (Write-LabNotes $map['content']) 200 }
        catch { Send-Json $ctx @{ error = 'Lab notes are too long' } 400 }
      }
    } elseif ($path -eq '/api/results-pack' -and $ctx.Request.HttpMethod -eq 'POST') {
      $doc = (Read-Body $ctx.Request) | ConvertFrom-Json
      $notes = $null
      if ($doc.PSObject.Properties.Name -contains 'notes') { $notes = [string]$doc.notes }
      if ($null -ne $notes -and $notes.Length -gt $script:labNotesMax) {
        Send-Json $ctx @{ error = 'Lab notes are too long' } 400
      } else {
        try {
          $pack = New-ResultsPack $doc $notes
          $ctx.Response.Headers['Content-Disposition'] = 'attachment; filename="' + $pack.name + '"'
          Send-Bytes $ctx $pack.bytes 'application/zip' 200
        } catch {
          Send-Json $ctx @{ error = $_.Exception.Message } 500
        }
      }
    } elseif ($path -eq '/api/points' -and $ctx.Request.HttpMethod -eq 'POST') {
      $raw = Read-Body $ctx.Request
      $script:pub.VarsJson = $raw
      if (Test-FreshCache $script:pub.PointsJson $script:pub.PointsVars $script:pub.PointsAt $raw) {
        Send-Cached $ctx $script:pub.PointsJson
      } else {
      $doc = $raw | ConvertFrom-Json
      function As-Text($v) {
        if ($null -eq $v) { return '' }
        return [string]::Format([Globalization.CultureInfo]::InvariantCulture, '{0}', $v)
      }
      $cal = $doc.calibration
      $feed = $doc.feed
      $json = Invoke-Trend { [Trend]::BuildPoints(
        $(if ($cal -and $cal.h2) { As-Text $cal.h2.slope } else { '' }),
        $(if ($cal -and $cal.h2) { As-Text $cal.h2.intercept } else { '' }),
        $(if ($cal -and $cal.co) { As-Text $cal.co.slope } else { '' }),
        $(if ($cal -and $cal.co) { As-Text $cal.co.intercept } else { '' }),
        $(if ($cal -and $cal.co2) { As-Text $cal.co2.slope } else { '' }),
        $(if ($cal -and $cal.co2) { As-Text $cal.co2.intercept } else { '' }),
        $(if ($cal -and $cal.ch4) { As-Text $cal.ch4.slope } else { '' }),
        $(if ($cal -and $cal.ch4) { As-Text $cal.ch4.intercept } else { '' }),
        $(if ($feed) { As-Text $feed.h2 } else { '' }),
        $(if ($feed) { As-Text $feed.co } else { '' }),
        $(if ($feed) { As-Text $feed.co2 } else { '' }),
        $(if ($feed) { As-Text $feed.ch4 } else { '' }),
        $(if ($feed) { As-Text $feed.n2 } else { '' })
      ) }
      $script:pub.PointsJson = $json
      $script:pub.PointsVars = $raw
      $script:pub.PointsAt = [datetime]::UtcNow
      Send-Bytes $ctx ([Text.Encoding]::UTF8.GetBytes($json)) 'application/json; charset=utf-8' 200
      }
    } elseif ($path -eq '/api/dev-notes' -and $ctx.Request.HttpMethod -eq 'GET') {
      Send-Json $ctx @{ ok = $true; note = (Read-DevNotes) } 200
    } elseif ($path -eq '/api/dev-notes' -and $ctx.Request.HttpMethod -eq 'PUT') {
      $map = Read-JsonStrings (Read-Body $ctx.Request)
      if (-not $map.ContainsKey('content')) { Send-Json $ctx @{ ok = $false; error = 'content_required' } 400 }
      else {
        $content = ''
        if ($null -ne $map['content']) { $content = [string]$map['content'] }
        if ($content.Length -gt $script:devNotesMax) { Send-Json $ctx @{ ok = $false; error = 'content_too_long' } 400 }
        else { Send-Json $ctx @{ ok = $true; note = (Write-DevNotes $content) } 200 }
      }
    } elseif ($path -eq '/api/previous-run' -and $ctx.Request.HttpMethod -eq 'POST') {
      if ($ctx.Request.ContentLength64 -gt 120MB) { Send-Json $ctx @{ error = 'That file is too large' } 413 }
      else {
        try {
          $doc = (Read-Body $ctx.Request) | ConvertFrom-Json
          $clear = $false
          if ($null -ne $doc.clear) { $clear = [bool]$doc.clear }
          if ($clear) { Clear-PreviousRun }
          elseif (-not [string]::IsNullOrWhiteSpace([string]$doc.zip)) {
            Import-PreviousUpload ([string]$doc.name) ([Convert]::FromBase64String([string]$doc.zip))
          } elseif (-not [string]::IsNullOrWhiteSpace([string]$doc.path)) {
            Import-PreviousSource ([string]$doc.path)
          } else { throw 'Choose a zip file or a folder' }
          Send-Json $ctx (Get-LocationsResponse) 200
        } catch {
          Send-Json $ctx @{ error = $_.Exception.Message } 400
        }
      }
    } elseif ($path -eq '/api/paths' -and $ctx.Request.HttpMethod -eq 'GET') {
      Send-Json $ctx (Get-LocationsResponse) 200
    } elseif ($path -eq '/api/paths' -and $ctx.Request.HttpMethod -eq 'POST') {
      $doc = (Read-Body $ctx.Request) | ConvertFrom-Json
      $key = [string]$doc.key
      $next = ([string]$doc.path).Trim()
      $allowed = @('specview', 'cole', 'gc')
      if ($allowed -notcontains $key) { Send-Json $ctx @{ error = 'Unknown location' } 400 }
      elseif ([string]::IsNullOrWhiteSpace($next)) { Send-Json $ctx @{ error = 'Enter a location' } 400 }
      else {
        $script:locations[$key] = $next
        Save-Locations
        Send-Json $ctx (Get-LocationsResponse) 200
      }
    } elseif ($path -eq '/api/support' -and $ctx.Request.HttpMethod -eq 'POST') {
      $doc = (Read-Body $ctx.Request) | ConvertFrom-Json
      $email = ([string]$doc.email).Trim()
      $message = ([string]$doc.message).Trim()
      $files = @()
      if ($null -ne $doc.files) { $files = @($doc.files) }
      if ($email -notmatch '^[^@\s]+@[^@\s]+\.[^@\s]+$') { Send-Json $ctx @{ error = 'Enter an email address so we can write back' } 400 }
      elseif ([string]::IsNullOrWhiteSpace($message)) { Send-Json $ctx @{ error = 'Enter the issues, comments, or ideas' } 400 }
      elseif ($message.Length -gt 8000) { Send-Json $ctx @{ error = 'The note is too long' } 400 }
      elseif ($files.Count -gt 4) { Send-Json $ctx @{ error = 'You can attach up to 4 files' } 400 }
      else {
        $issue = New-SupportIssue $email $message $files
        $mailBody = "Reply to: $email`r`n`r`nGitHub: $($issue.url)`r`n`r`n$message"
        if ($files.Count -gt 0) { $mailBody += "`r`n`r`nScreenshots and files are on the GitHub issue." }
        Send-Json $ctx @{
          number = $issue.number
          url = $issue.url
          subject = $issue.subject
          to = 'jay@jayhasty.com'
          mailBody = $mailBody
        } 200
      }
    } elseif ($path -eq '/api/vars/load-from' -and $ctx.Request.HttpMethod -eq 'POST') {
      $file = Pick-Path $false $script:varDir ''
      if ([string]::IsNullOrWhiteSpace($file)) { Send-Json $ctx @{ file = '' } 200 }
      else {
        $text = [IO.File]::ReadAllText($file)
        $data = $text | ConvertFrom-Json
        Send-Json $ctx @{ file = $file; data = $data } 200
      }
    } else {
      $bytes = [Text.Encoding]::UTF8.GetBytes([IO.File]::ReadAllText($htmlPath))
      Send-Bytes $ctx $bytes 'text/html; charset=utf-8' 200
    }
  } catch {
    try {
      $msg = [Text.Encoding]::UTF8.GetBytes(($_ | Out-String))
      Send-Bytes $ctx $msg 'text/plain; charset=utf-8' 500
    } catch {}
    Write-Host $_
  } finally {
    try { $ctx.Response.Close() } catch {}
  }
}
