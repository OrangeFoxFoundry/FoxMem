#requires -Version 5.1
[CmdletBinding()]
param(
    [string]$LlamaServer = $env:FOXMEM_LLAMA_SERVER,
    [string]$Model = $env:FOXMEM_CHAT_MODEL,
    [ValidateRange(512, 131072)][int]$ContextSize = 8192,
    [ValidateRange(-1, 999)][int]$GpuLayers = -1,
    [ValidateSet('none', 'mmap', 'auto', 'dio')][string]$LoadMode = 'none',
    [ValidateRange(1024, 65535)][int]$Port = 8090,
    [ValidateRange(10, 600)][int]$TimeoutSeconds = 180
)

$ErrorActionPreference = 'Stop'
foreach ($file in @(@('LlamaServer', $LlamaServer), @('Model', $Model))) {
    if ([string]::IsNullOrWhiteSpace($file[1]) -or -not (Test-Path -LiteralPath $file[1] -PathType Leaf)) {
        throw "File not found for -$($file[0]). Pass a path or set the matching FOXMEM environment variable."
    }
}
if (Get-NetTCPConnection -LocalPort 8080 -State Listen -ErrorAction SilentlyContinue) {
    throw 'A chat server is already using port 8080. Unload the model in FoxMem, then try again.'
}
if (Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue) {
    throw "Port $Port is in use. Choose another with -Port."
}

$LlamaServer = (Resolve-Path -LiteralPath $LlamaServer).ProviderPath
$Model = (Resolve-Path -LiteralPath $Model).ProviderPath
$drive = [IO.Path]::GetPathRoot($Model).Substring(0, 2)
$log = Join-Path ([IO.Path]::GetTempPath()) ('foxmem-model-load-' + [guid]::NewGuid().ToString('N') + '.log')
$samples = New-Object 'System.Collections.Generic.List[object]'
$process = $null
$ready = $false

function Get-LoadSample {
    $read = $null
    try {
        $disk = Get-CimInstance Win32_PerfFormattedData_PerfDisk_LogicalDisk -Filter "Name='$drive'"
        if ($disk) { $read = [math]::Round($disk.DiskReadBytesPersec / 1MB) }
    }
    catch { }
    $free = (Get-CimInstance Win32_OperatingSystem).FreePhysicalMemory
    [pscustomobject]@{
        Seconds = [math]::Round($timer.Elapsed.TotalSeconds)
        ReadMBps = $read
        FreeRamMB = [math]::Round($free / 1KB)
        ServerRamMB = [math]::Round($process.WorkingSet64 / 1MB)
    }
}

$arguments = @('--model', ('"' + $Model + '"'), '--alias', 'load-check',
    '--host', '127.0.0.1', '--port', $Port, '--parallel', '1', '--ctx-size', $ContextSize)
$layers = 'automatic'
if ($GpuLayers -ge 0) {
    $layers = $GpuLayers
    $arguments += '--n-gpu-layers', $GpuLayers
}

Write-Host "Loading $(Split-Path -Leaf $Model) with load mode $LoadMode, context $ContextSize, GPU layers $layers"
$previous = $env:LLAMA_ARG_LOAD_MODE
$timer = [Diagnostics.Stopwatch]::StartNew()
try {
    $env:LLAMA_ARG_LOAD_MODE = $LoadMode
    try {
        $process = Start-Process -FilePath $LlamaServer -WorkingDirectory (Split-Path -Parent $LlamaServer) `
            -WindowStyle Hidden -PassThru -RedirectStandardError $log -RedirectStandardOutput "$log.out" `
            -ArgumentList $arguments
        # Reading Handle keeps ExitCode available after the process ends.
        $null = $process.Handle
    }
    finally { $env:LLAMA_ARG_LOAD_MODE = $previous }

    while ($timer.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        Start-Sleep -Seconds 2
        $process.Refresh()
        if ($process.HasExited) { break }
        try {
            $health = Invoke-WebRequest "http://127.0.0.1:$Port/health" -UseBasicParsing -TimeoutSec 2
            $ready = $health.StatusCode -eq 200
        }
        catch { }
        if ($ready) { break }

        $sample = Get-LoadSample
        $samples.Add($sample)
        Write-Host ('{0,4}s  read {1,4} MB/s  free RAM {2,6} MB  server RAM {3,6} MB' -f
            $sample.Seconds, $sample.ReadMBps, $sample.FreeRamMB, $sample.ServerRamMB)
    }

    $timer.Stop()
    $seconds = [math]::Round($timer.Elapsed.TotalSeconds)
    if ($ready) { $result = 'Ready' }
    elseif ($process.HasExited) { $result = "Exited with code $($process.ExitCode)" }
    else { $result = 'Timed out' }
}
finally {
    if ($process -and -not $process.HasExited) {
        Stop-Process -InputObject $process -Force
        $null = $process.WaitForExit(10000)
    }
    Remove-Item -LiteralPath "$log.out" -ErrorAction SilentlyContinue
}

$speeds = $samples | Where-Object { $null -ne $_.ReadMBps } | Measure-Object ReadMBps -Minimum -Maximum -Average
$average = $null
if ($speeds.Count) { $average = [math]::Round($speeds.Average) }
[pscustomobject]@{
    Result = $result
    Seconds = $seconds
    LoadMode = $LoadMode
    ReadMBpsMin = $speeds.Minimum
    ReadMBpsAverage = $average
    ReadMBpsMax = $speeds.Maximum
    LowestFreeRamMB = ($samples | Measure-Object FreeRamMB -Minimum).Minimum
    Log = $log
} | Format-List
if (-not $ready) { exit 1 }
