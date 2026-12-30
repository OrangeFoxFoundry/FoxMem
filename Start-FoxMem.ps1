#requires -Version 5.1
[CmdletBinding()]
param(
    [switch]$SkipModels,
    [switch]$EnableLearning,
    [switch]$NoBrowser,
    [switch]$SetAnthropicKey,
    [switch]$SetOpenAIKey,
    [string]$LlamaServer = $env:FOXMEM_LLAMA_SERVER,
    [string]$ChatModel = $env:FOXMEM_CHAT_MODEL,
    [string]$EmbeddingModel = $env:FOXMEM_EMBEDDING_MODEL
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$apiDir = Join-Path $root 'src\FoxMem.Api'
$webDir = Join-Path $root 'src\FoxMem.Web'
$stateDir = Join-Path $env:LOCALAPPDATA 'FoxMem\Launcher'
$legacyKeyPath = Join-Path $env:LOCALAPPDATA 'Engram\Launcher\api-key.dpapi'
$keyPath = Join-Path $stateDir 'api-key.dpapi'
if (-not (Test-Path -LiteralPath $keyPath -PathType Leaf) -and
    (Test-Path -LiteralPath $legacyKeyPath -PathType Leaf)) {
    $keyPath = $legacyKeyPath
}
$logDir = Join-Path $stateDir ('logs\' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID)
$managed = New-Object 'System.Collections.Generic.List[System.Diagnostics.Process]'

function New-RandomKey {
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $bytes = New-Object byte[] 32
        $rng.GetBytes($bytes)
        return [BitConverter]::ToString($bytes).Replace('-', '')
    }
    finally { $rng.Dispose() }
}

function Get-LocalApiKey {
    if (Test-Path -LiteralPath $keyPath -PathType Leaf) {
        # Set-Content in older launcher versions appended a newline.
        $encrypted = Get-Content -LiteralPath $keyPath -Raw
        if ([string]::IsNullOrWhiteSpace($encrypted)) {
            throw "Saved API key file is empty: $keyPath"
        }
        try {
            $secure = ConvertTo-SecureString -String ($encrypted.Trim()) -ErrorAction Stop
        }
        catch {
            throw "Cannot decrypt saved API key at $keyPath. Use the same Windows account that created it. If recovery fails, back up the key file and relaunch to create a replacement."
        }
        $key = [System.Net.NetworkCredential]::new('', $secure).Password
        if ($key.Length -lt 32) { throw "Saved API key is invalid: $keyPath" }
        return $key
    }

    # Adopt a valid key from this terminal on the first run, if available.
    $key = $env:FoxMem__ApiKey
    if ([string]::IsNullOrWhiteSpace($key) -or $key.Length -lt 32) {
        $key = $env:FoxMemWeb__ApiKey
    }
    if ([string]::IsNullOrWhiteSpace($key) -or $key.Length -lt 32) {
        $key = New-RandomKey
    }

    # On Windows, ConvertFrom-SecureString without -Key uses user-scoped DPAPI.
    ConvertTo-SecureString -String $key -AsPlainText -Force |
        ConvertFrom-SecureString |
        Set-Content -LiteralPath $keyPath -Encoding ASCII -NoNewline
    return $key
}

function Set-OnlineKey {
    param([string]$Id, [string]$Name)

    # The API reads the same file as the desktop launcher writes. See OnlineAccess.cs.
    $secure = Read-Host "Paste your $Name API key, then press Enter" -AsSecureString
    $key = [System.Net.NetworkCredential]::new('', $secure).Password.Trim()
    if ($key -notmatch '^[!-~]{40,512}$') {
        throw "That isn't a whole API key, so nothing was saved. Provider websites only show the full key once, when you create it. If you can't copy it now, create a new one."
    }
    if ($key -clike 'sk-*' -and ($key -clike 'sk-ant-*') -ne ($Id -eq 'anthropic')) {
        throw "That looks like another provider's key, not one from $Name. Nothing was saved."
    }
    $folder = Join-Path $env:LOCALAPPDATA 'FoxMem\Online'
    $path = Join-Path $folder "$Id-key.dpapi"
    New-Item -ItemType Directory -Path $folder -Force | Out-Null
    ConvertTo-SecureString -String $key -AsPlainText -Force |
        ConvertFrom-SecureString |
        Set-Content -LiteralPath $path -Encoding ASCII -NoNewline
    Write-Host "$Name key saved, encrypted for your Windows account. To remove it, delete $path"
    Write-Host "Start FoxMem without this option, then turn on $Name in Settings."
}

function Resolve-ModelPath {
    param(
        [string]$Path,
        [string]$ParameterName,
        [string]$EnvironmentVariable
    )

    if ([string]::IsNullOrWhiteSpace($Path)) {
        throw "Set -$ParameterName or the $EnvironmentVariable environment variable to a file path."
    }
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "File not found for -$ParameterName. Check your local configuration."
    }

    return (Resolve-Path -LiteralPath $Path).ProviderPath
}

function Assert-PortFree {
    param([int]$Port)
    $listeners = @(Get-NetTCPConnection -LocalPort $Port -State Listen -ErrorAction SilentlyContinue)
    if ($listeners.Count -gt 0) {
        $owners = ($listeners | Select-Object -ExpandProperty OwningProcess -Unique) -join ', '
        throw "Port $Port is already in use (PID $owners). Stop that service before launching FoxMem."
    }
}

function Start-ManagedProcess {
    param(
        [string]$Name,
        [string]$Executable,
        [string[]]$Arguments,
        [string]$WorkingDirectory,
        [hashtable]$ChildEnvironment = @{}
    )

    $previous = @{}
    try {
        foreach ($variable in $ChildEnvironment.Keys) {
            $previous[$variable] = [Environment]::GetEnvironmentVariable($variable, 'Process')
            [Environment]::SetEnvironmentVariable($variable, [string]$ChildEnvironment[$variable], 'Process')
        }

        $process = Start-Process -FilePath $Executable `
            -ArgumentList $Arguments `
            -WorkingDirectory $WorkingDirectory `
            -RedirectStandardOutput (Join-Path $logDir "$Name.stdout.log") `
            -RedirectStandardError (Join-Path $logDir "$Name.stderr.log") `
            -WindowStyle Hidden -PassThru
        $managed.Add($process)
        Write-Host "Started $Name (PID $($process.Id))" -ForegroundColor Cyan
        return $process
    }
    finally {
        foreach ($variable in $previous.Keys) {
            [Environment]::SetEnvironmentVariable($variable, $previous[$variable], 'Process')
        }
    }
}

function Stop-ProcessTree {
    param([System.Diagnostics.Process]$Process)

    # Without its own console, a second Ctrl+C would stop taskkill and leave the API and chat model running.
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = Join-Path $env:SystemRoot 'System32\taskkill.exe'
    $start.Arguments = "/PID $($Process.Id) /T /F"
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $taskkill = [System.Diagnostics.Process]::Start($start)
    try { $null = $taskkill.WaitForExit(10000) }
    finally { $taskkill.Dispose() }
}

function Wait-Healthy {
    param(
        [string]$Name,
        [string]$Url,
        [System.Diagnostics.Process]$Process,
        [int]$TimeoutSeconds = 180,
        [string]$ApiKey
    )
    $headers = @{}
    if ($ApiKey) { $headers['Authorization'] = "Bearer $ApiKey" }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($timer.Elapsed.TotalSeconds -lt $TimeoutSeconds) {
        $Process.Refresh()
        if ($Process.HasExited) {
            throw "$Name exited with code $($Process.ExitCode). See logs in $logDir."
        }
        try {
            $response = Invoke-WebRequest -Uri $Url -Headers $headers -UseBasicParsing -TimeoutSec 3 -ErrorAction Stop
            if ($response.StatusCode -eq 200) {
                Write-Host "$Name ready at $Url" -ForegroundColor Green
                return
            }
        }
        catch { }
        Start-Sleep -Seconds 1
    }
    throw "$Name failed its health check within $TimeoutSeconds seconds. See $logDir."
}

function Open-FoxMem {
    try {
        $token = Invoke-RestMethod -Uri 'http://127.0.0.1:5001/sign-in/link' -Method Post `
            -Headers @{ 'X-FoxMem-Launcher-Key' = $launcherKey } -TimeoutSec 15
        # Escaping keeps the address on FoxMem even if another program has taken the port.
        $link = 'http://127.0.0.1:5001/sign-in?token=' + [Uri]::EscapeDataString($token)
    }
    catch {
        Write-Warning "Could not create a sign-in link: $($_.Exception.Message)"
        return
    }

    if (-not $NoBrowser) {
        try {
            Start-Process $link
            return
        }
        catch { Write-Warning 'Could not open your browser.' }
    }
    Write-Host "Open this link within five minutes. It works once: $link"
}

if ($SetAnthropicKey) {
    Set-OnlineKey 'anthropic' 'Anthropic'
}
if ($SetOpenAIKey) {
    Set-OnlineKey 'openai' 'OpenAI'
}
if ($SetAnthropicKey -or $SetOpenAIKey) {
    return
}

try {
    if ($SkipModels -and $EnableLearning) {
        throw '-EnableLearning requires the model servers. Do not combine it with -SkipModels.'
    }
    $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop).Source
    foreach ($project in @((Join-Path $apiDir 'FoxMem.Api.csproj'), (Join-Path $webDir 'FoxMem.Web.csproj'))) {
        if (-not (Test-Path -LiteralPath $project -PathType Leaf)) {
            throw "Project not found: $project. Place this script in the FoxMem repository root."
        }
    }

    Assert-PortFree 5000
    Assert-PortFree 5001
    if (-not $SkipModels) {
        Assert-PortFree 8080
        Assert-PortFree 8081
        $LlamaServer = Resolve-ModelPath $LlamaServer 'LlamaServer' 'FOXMEM_LLAMA_SERVER'
        if ($ChatModel -and (Test-Path -LiteralPath $ChatModel -PathType Leaf)) {
            $ChatModel = Resolve-ModelPath $ChatModel 'ChatModel' 'FOXMEM_CHAT_MODEL'
        }
        elseif ($ChatModel) {
            Write-Warning 'The chat model is missing. Choose another on the Models page.'
            $ChatModel = ''
        }
        $EmbeddingModel = Resolve-ModelPath $EmbeddingModel 'EmbeddingModel' 'FOXMEM_EMBEDDING_MODEL'
    }

    New-Item -ItemType Directory -Path $stateDir, $logDir -Force | Out-Null
    $apiKey = Get-LocalApiKey
    Write-Host "Logs: $logDir" -ForegroundColor DarkGray

    # Build first, then execute the DLLs directly so the tracked PIDs are the actual servers.
    foreach ($project in @((Join-Path $apiDir 'FoxMem.Api.csproj'), (Join-Path $webDir 'FoxMem.Web.csproj'))) {
        & $dotnet build $project --configuration Debug -p:EnableSourceLink=false
        if ($LASTEXITCODE -ne 0) { throw "Build failed: $project" }
    }

    $apiDll = Join-Path $apiDir 'bin\Debug\net10.0\FoxMem.Api.dll'
    $webDll = Join-Path $webDir 'bin\Debug\net10.0\FoxMem.Web.dll'
    foreach ($dll in @($apiDll, $webDll)) {
        if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) { throw "Build output not found: $dll" }
    }

    $modelId = 'engram-qwen'
    if (-not $SkipModels) {
        # A key keeps other local programs off the embedding server. It is passed through the environment,
        # not the command line, so it stays out of the process list.
        $embeddingKey = New-RandomKey
        $llamaDir = Split-Path -Parent $LlamaServer
        $nomic = Start-ManagedProcess -Name 'nomic' -Executable $LlamaServer `
            -WorkingDirectory $llamaDir -ChildEnvironment @{ 'LLAMA_API_KEY' = $embeddingKey } -Arguments @(
                '--model', ('"' + $EmbeddingModel + '"'),
                '--alias', 'nomic-embed-text-v1.5',
                '--host', '127.0.0.1', '--port', '8081',
                '--embedding', '--pooling', 'mean', '--device', 'none',
                '--n-gpu-layers', '0', '--ctx-size', '2048',
                '--batch-size', '2048', '--ubatch-size', '2048',
                '--parallel', '1', '--threads', '4'
            )
        Wait-Healthy -Name 'Nomic' -Url 'http://127.0.0.1:8081/health' -Process $nomic -ApiKey $embeddingKey
    }

    $modelsEnabled = (-not $SkipModels).ToString().ToLowerInvariant()
    # Shared with the web app alone, so the API can tell its requests from any other holder of the API key.
    $webKey = New-RandomKey
    $apiEnvironment = @{
        'FoxMem__ApiKey' = $apiKey
        'FoxMem__WebKey' = $webKey
        'FoxMem__Provider__BaseUrl' = 'http://127.0.0.1:8080/v1/'
        'FoxMem__Embeddings__Enabled' = $modelsEnabled
        'FoxMem__Embeddings__BaseUrl' = 'http://127.0.0.1:8081/v1/'
        'FoxMem__Embeddings__Model' = 'nomic-embed-text-v1.5'
        'FoxMem__Embeddings__MinimumSimilarity' = '0.55'
        'FoxMem__Reranking__Enabled' = $modelsEnabled
        'FoxMem__Reranking__Model' = $modelId
        'FoxMem__Reranking__EnableThinking' = 'false'
        'FoxMem__Reranking__CandidateLimit' = '10'
        'FoxMem__Resolution__Enabled' = $modelsEnabled
        'FoxMem__Resolution__Model' = $modelId
        'FoxMem__Resolution__EnableThinking' = 'false'
        'FoxMem__Resolution__ComparisonLimit' = '8'
        'FoxMem__Learning__Enabled' = $EnableLearning.IsPresent.ToString().ToLowerInvariant()
    }
    if (-not $SkipModels) {
        $apiEnvironment['FoxMem__Models__Server'] = $LlamaServer
        $apiEnvironment['FoxMem__Models__Chat'] = $ChatModel
        $apiEnvironment['FoxMem__Embeddings__ApiKey'] = $embeddingKey
    }
    $api = Start-ManagedProcess -Name 'api' -Executable $dotnet `
        -WorkingDirectory $apiDir -Arguments @('"' + $apiDll + '"') `
        -ChildEnvironment $apiEnvironment
    Wait-Healthy -Name 'FoxMem API' -Url 'http://127.0.0.1:5000/health' -Process $api -TimeoutSeconds 60

    # Verify authenticated routes, not just the unprotected health endpoint.
    $headers = @{ 'X-Api-Key' = $apiKey }
    Invoke-RestMethod -Uri 'http://127.0.0.1:5000/api/memories' -Headers $headers -TimeoutSec 15 | Out-Null
    Invoke-RestMethod -Uri 'http://127.0.0.1:5000/api/memory-candidates?status=pending&limit=1' -Headers $headers -TimeoutSec 15 | Out-Null

    $launcherKey = New-RandomKey
    $webEnvironment = @{
        'FoxMemWeb__ApiKey' = $apiKey
        'FoxMemWeb__WebKey' = $webKey
        'FoxMemWeb__LauncherKey' = $launcherKey
        'ASPNETCORE_ENVIRONMENT' = 'Development'
        'DOTNET_ENVIRONMENT' = 'Development'
    }
    $web = Start-ManagedProcess -Name 'web' -Executable $dotnet `
        -WorkingDirectory $webDir -Arguments @('"' + $webDll + '"') `
        -ChildEnvironment $webEnvironment
    Wait-Healthy -Name 'FoxMem Web' -Url 'http://127.0.0.1:5001/health' -Process $web -TimeoutSeconds 60

    Write-Host ''
    Write-Host 'FoxMem is ready: http://127.0.0.1:5001/' -ForegroundColor Green
    Write-Host 'Press Ctrl+C in this terminal to stop the processes started by this script.'
    if ($SkipModels) { Write-Host 'Database-only mode: inference features are disabled.' -ForegroundColor Yellow }
    # Reading keys fails when the launcher has no console, such as when its input is redirected.
    try {
        $null = [Console]::KeyAvailable
        $canReadKeys = $true
        Write-Host $(if ($NoBrowser) { 'Press O for a new link.' } else { 'Press O to open FoxMem again.' })
    }
    catch { $canReadKeys = $false }
    Open-FoxMem

    while ($true) {
        while ($canReadKeys -and [Console]::KeyAvailable) {
            if ([Console]::ReadKey($true).Key -eq 'O') { Open-FoxMem }
        }
        foreach ($process in $managed) {
            $process.Refresh()
            if ($process.HasExited) {
                throw "Managed process $($process.Id) exited with code $($process.ExitCode). See $logDir."
            }
        }
        Start-Sleep -Milliseconds 500
    }
}
finally {
    # Best-effort cleanup in reverse startup order. Only our own processes are stopped.
    for ($i = $managed.Count - 1; $i -ge 0; $i--) {
        $process = $managed[$i]
        try {
            $process.Refresh()
            if (-not $process.HasExited) {
                if ($api -and $process.Id -eq $api.Id) {
                    Stop-ProcessTree $process
                }
                else {
                    Stop-Process -InputObject $process -Force -ErrorAction Stop
                }
                if (-not $process.WaitForExit(5000)) {
                    Write-Warning "Process $($process.Id) is still running. Stop it before launching FoxMem again."
                }
            }
        }
        catch { Write-Warning "Could not stop a managed process: $($_.Exception.Message)" }
        finally { $process.Dispose() }
    }
    Write-Host 'Launcher finished. See logs for service details.'
}
