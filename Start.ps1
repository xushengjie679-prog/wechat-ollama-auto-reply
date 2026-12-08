$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$dotnet = (Get-Command dotnet.exe).Source
$work = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'WeChatOllamaAssistant'
$null = New-Item -ItemType Directory -Force -Path $work
$mutex = [Threading.Mutex]::new($false, 'Local\WeChatOllamaAssistantLaunch')
try { $locked = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $locked = $true }
if (-not $locked) { $mutex.Dispose(); return }

try {
    $program = Join-Path $root 'app/wechat-ollama-auto-reply.dll'
    if (-not (Test-Path -LiteralPath $program)) {
        $project = Join-Path $root 'src/WeChatOllamaAutoReply/WeChatOllamaAutoReply.csproj'
        $program = Join-Path (Split-Path -Parent $project) 'bin/Release/net10.0-windows/wechat-ollama-auto-reply.dll'
        if (-not (Test-Path -LiteralPath $program)) {
            & $dotnet build $project --configuration Release
            if ($LASTEXITCODE -ne 0) { throw 'Build failed. Install the .NET 10 SDK and check NuGet access.' }
        }
    }

    $stop = Join-Path $work 'wechat-pilot.stop'
    $pause = Join-Path $work 'wechat-pilot.pause'
    $record = Join-Path $work 'wechat-pilot-process.json'
    $env:AICHAT_CONTROL_WORK = $work
    $env:AICHAT_DOTNET_HOST = $dotnet
    $env:AICHAT_PILOT_PROFILE_DIR = Join-Path $work 'wechat-pilot-contacts'
    $env:AICHAT_PILOT_STOP_FILE = $stop
    $env:AICHAT_PILOT_PAUSE_FILE = $pause
    $env:AICHAT_ALLOWED_CONTACTS = ''
    $env:AICHAT_PILOT_ENROLL = ''
    $env:AICHAT_PILOT_RECOVER_LATEST = ''
    $env:AICHAT_PILOT_RECOVER_CONTACT = ''
    $env:AICHAT_OLLAMA_URL = 'http://127.0.0.1:11434/'
    if (-not $env:AICHAT_MODEL) { $env:AICHAT_MODEL = 'qwen2.5:1.5b' }
    $env:AICHAT_OCR_MODELS_DIR = Join-Path $root 'models'

    $workerArgs = '"{0}" --pilot-private' -f $program
    $panel = [IO.Path]::ChangeExtension($program, '.exe')
    $running = $null
    if (Test-Path -LiteralPath $record) {
        $state = Get-Content -LiteralPath $record -Raw | ConvertFrom-Json
        $prior = Get-Process -Id $state.Id -ErrorAction SilentlyContinue
        if ($prior -and $prior.StartTime.ToUniversalTime().Ticks.ToString() -eq $state.Started) {
            $running = $prior
        }
    }
    if ($running) {
        Set-Content -LiteralPath (Join-Path $work 'wechat-control.show') -Value 'show'
        Start-Process -FilePath $panel -ArgumentList '--pilot-control' -WindowStyle Normal
        return
    }

    foreach ($name in @($stop, "$stop.ready", "$stop.state", "$pause.ack")) {
        if (Test-Path -LiteralPath $name) { Remove-Item -LiteralPath $name }
    }
    Set-Content -LiteralPath $pause -Value 'pause'
    $errorLog = Join-Path $work 'wechat-pilot-error.log'
    $worker = Start-Process -FilePath $dotnet -ArgumentList $workerArgs -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput (Join-Path $work 'wechat-pilot.log') -RedirectStandardError $errorLog
    @{ Id = $worker.Id; Started = $worker.StartTime.ToUniversalTime().Ticks.ToString() } |
        ConvertTo-Json -Compress | Set-Content -LiteralPath $record

    for ($attempt = 0; $attempt -lt 80; $attempt++) {
        if ($worker.HasExited) {
            $failure = (Get-Content -LiteralPath $errorLog -Encoding UTF8 -Tail 5) -join [Environment]::NewLine
            throw "Startup failed. Check the local model, OCR files and signed-in WeChat window. $failure"
        }
        if (Test-Path -LiteralPath "$stop.ready") { break }
        Start-Sleep -Milliseconds 250
    }
    Start-Process -FilePath $panel -ArgumentList '--pilot-control' -WindowStyle Normal
} finally {
    $mutex.ReleaseMutex()
    $mutex.Dispose()
}
