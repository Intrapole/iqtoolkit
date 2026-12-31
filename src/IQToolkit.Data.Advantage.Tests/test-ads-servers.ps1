<#
Runs the tests on every ADS of this machine, all at the same time:
- each ADS server (ADS 10, 11 and 12 can be installed side by side, each with its own service and port), with the 64-bit
  client DLLs of its own version;
- Local Server in each version that has a folder in AdsClients\ (ace32.dll, adsloc32.dll, axcws32.dll), in 32 bits, as
  the desktop programs run it. AdsClients\ is not in the repository: on each machine, one folder per version, of any
  name, with the three DLLs of a Locasyst install of that version.
What a machine lacks is listed as not tested. A server whose service is stopped is listed too and fails the run; the
others are tested all the same.

  .\test-ads-servers.ps1                          every server and every Local Server
  .\test-ads-servers.ps1 -Version 10, 11          fails if one of them is nowhere on this machine
  .\test-ads-servers.ps1 -Filter OlderEngineTests
#>
# Named parameters only: "powershell -File ... -Version 10, 11" would otherwise test 10 and drop 11 without a word
[CmdletBinding(PositionalBinding = $false)]
param([int[]]$Version, [string]$Filter, [string]$Clients)
$ErrorActionPreference = 'Stop'

# Not as the parameter's default: Windows PowerShell 5.1 fills $PSScriptRoot after the defaults
if (-not $Clients) { $Clients = "$PSScriptRoot\AdsClients" }

$output = Join-Path $PSScriptRoot 'bin\AdsServers'

function New-Target($name, $label, $serverType, $engine, $build, $port, $state) {
    [pscustomobject]@{
        Name = $name; Label = $label; ServerType = $serverType; State = $state; Port = $port
        Version = $engine.VersionInfo.FileMajorPart
        # What ADS answers when asked for its version: 10.10, 11.10, 12.0
        Engine = "$($engine.VersionInfo.FileMajorPart).$($engine.VersionInfo.FileMinorPart)"
        Build = $build; Dlls = $engine.Directory
    }
}

$targets = @(
    foreach ($service in Get-CimInstance Win32_Service) {
        if ($service.PathName -notmatch '^"?(?<exe>.+\\ads\.exe)') { continue }
        $exe = Get-Item $Matches.exe
        $port = (Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\$($service.Name)\Configuration").RECEIVE_IP_PORT
        $number = $exe.VersionInfo.FileVersion -replace ', *', '.'
        New-Target $service.Name "ADS $number server, port $port" 'Remote' $exe 'build64' $port $service.State
    }
    foreach ($engine in Get-Item "$Clients\*\adsloc32.dll" -ErrorAction SilentlyContinue) {
        $number = $engine.VersionInfo.FileVersion.Trim() -replace ', *', '.'
        New-Target "Local_$($engine.Directory.Name)" "ADS $number Local Server" 'Local' $engine 'build32' $null 'Running'
    }
) | Where-Object { -not $Version -or $_.Version -in $Version } | Sort-Object Version, ServerType

$missing = $Version | Where-Object { $_ -notin $targets.Version }
if ($missing) { throw "No ADS $($missing -join ', ') on this machine, as a server or in $Clients" }
if (-not $targets) { throw "No ADS server on this machine and no Local Server DLLs in $Clients" }
$found = $targets
$targets = @($found | Where-Object State -eq 'Running')

# One build for the servers, one in 32 bits for Local Server; the DLLs of each ADS replace the build's below
$project = "$PSScriptRoot\IQToolkit.Data.Advantage.Tests.csproj"
if ($targets.Build -contains 'build64') {
    dotnet build $project -o "$output\build64" -v:q -nologo -clp:NoSummary
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
$local = $targets | Where-Object Build -eq 'build32' | Select-Object -First 1
if ($local) {
    dotnet build $project -o "$output\build32" "-p:AdsClient=$($local.Dlls)" -v:q -nologo -clp:NoSummary
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

# A numeric address: with a name or none, the client goes to the server on the default port, and ADS 10 and 11 do not
# answer on 127.0.0.1
$address = [Net.Dns]::GetHostAddresses($env:COMPUTERNAME) | Where-Object AddressFamily -eq InterNetwork | Select-Object -First 1

$jobs = foreach ($target in $targets) {
    # A folder per ADS: the tests name their database after it, and two of them must never open the same tables
    $folder = "$output\$($target.Name)"
    if (Test-Path $folder) { Remove-Item $folder -Recurse }
    Copy-Item "$output\$($target.Build)" $folder -Recurse
    if ($target.ServerType -eq 'Remote') {
        Copy-Item "$($target.Dlls)\ace64.dll", "$($target.Dlls)\axcws64.dll" $folder
        Set-Content "$folder\ads.ini" "[SETTINGS]", "[$env:COMPUTERNAME]", "LAN_IP=$address", "LAN_PORT=$($target.Port)"
    }
    else {
        Copy-Item "$($target.Dlls)\ace32.dll", "$($target.Dlls)\adsloc32.dll", "$($target.Dlls)\axcws32.dll" $folder
    }

    Start-Job -Name $target.Name -ArgumentList $folder, $target.ServerType, $target.Engine, $Filter -ScriptBlock {
        param($folder, $serverType, $engine, $filter)
        $env:ADS_TEST_SERVERTYPE = $serverType
        $env:adsini_path = $folder
        # The tests stop if another ADS than this one answers
        $env:ADS_TEST_ENGINE = $engine
        $options = if ($filter) { '--filter', $filter }
        # As text: a failed test comes on the error stream, which would stop the script before the other results
        dotnet test "$folder\IQToolkit.Data.Advantage.Tests.dll" --nologo @options 2>&1 | ForEach-Object { "$_" }
        "exit code $LASTEXITCODE"
    }
}

$failed = $false
foreach ($target in $targets) {
    $lines = @($jobs | Where-Object Name -eq $target.Name | Receive-Job -Wait -AutoRemoveJob)
    $log = "$output\$($target.Name).log"
    Set-Content $log $lines
    $result = $lines -match '^(Passed|Failed)!' -replace '^(\w+!)\s+- (.*?) - IQToolkit.*$', '$1 $2'
    "{0,-36} {1}" -f $target.Label, $(if ($result) { $result } else { 'No result' })
    if ($lines[-1] -eq 'exit code 0') { continue }

    $failed = $true
    # Each error once with its number of tests: an ADS that cannot be reached fails every test the same way
    $errors = for ($i = 0; $i -lt $lines.Count - 1; $i++) { if ($lines[$i] -match '^\s*Error Message:') { $lines[$i + 1].Trim() } }
    $errors | Group-Object | Sort-Object Count -Descending | Select-Object -First 5 | ForEach-Object { "    $($_.Count) x $($_.Name)" }
    $names = @($lines -match '^\s+Failed \S' -replace '^\s+Failed (\S+).*$', '$1')
    $names | Select-Object -First 10 | ForEach-Object { "    $_" }
    if ($names.Count -gt 10) { "    and $($names.Count - 10) more" }
    if (-not $result) { $lines | Select-Object -Last 5 | ForEach-Object { "    $_" } }
    "    Whole output: $log"
}

# A server that is stopped fails the run: it is there to be tested
foreach ($target in $found | Where-Object State -ne 'Running') {
    "{0,-36} Not tested: its service $($target.Name) is stopped" -f $target.Label
    $failed = $true
}

# A version tested one way only: said, so that a green run is not read as the six
foreach ($number in $found.Version | Select-Object -Unique) {
    $kinds = @($found | Where-Object Version -eq $number).ServerType
    if ($kinds -notcontains 'Remote') { "{0,-36} Not tested: no such server on this machine" -f "ADS $number server" }
    if ($kinds -notcontains 'Local') { "{0,-36} Not tested: no folder with its DLLs in $Clients" -f "ADS $number Local Server" }
}
exit [int]$failed
