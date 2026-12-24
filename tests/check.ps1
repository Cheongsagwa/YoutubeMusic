$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    if (Get-Command ffmpeg -ErrorAction SilentlyContinue) {
        [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot 'obj')) | Out-Null
        ffmpeg -nostdin -y -loglevel error -f lavfi -i 'sine=frequency=440:duration=120:sample_rate=44100' -c:a aac -b:a 128k -movflags +faststart .\obj\sample.m4a
        if ($LASTEXITCODE) { throw 'M4A 테스트 파일 생성 실패' }
        ffmpeg -nostdin -y -loglevel error -stream_loop 8 -i .\obj\sample.m4a -c copy -movflags +faststart .\obj\long.m4a
        if ($LASTEXITCODE) { throw 'Long sample generation failed' }
        ffmpeg -nostdin -y -loglevel error -i .\obj\sample.m4a -c copy -movflags +dash+global_sidx -frag_duration 4000000 .\obj\dash.m4a
        if ($LASTEXITCODE) { throw '분할 MP4 테스트 파일 생성 실패' }
        ffmpeg -nostdin -y -loglevel error -f lavfi -i 'anoisesrc=duration=120:sample_rate=48000:seed=7' -ac 2 -c:a libopus -b:a 256k -dash 1 -reserve_index_space 8192 -f webm .\obj\opus.webm
        if ($LASTEXITCODE) { throw 'WebM Opus 테스트 파일 생성 실패' }
    }
    else { Write-Warning 'ffmpeg가 없어 새 시험 음원을 만들지 않음' }
    dotnet build ..\src\OneMusic.csproj -c Debug -p:Optimize=true -p:Platform=x64 -r win-x64 --self-contained true -o .\obj\after
    if ($LASTEXITCODE -ne 0) { throw '비교용 빌드 실패' }
    dotnet build .\PerfChecks.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw '테스트 빌드 실패' }
    # 최초 작업 때 별도 데이터 경로만 적용한 비교용 DLL이 있으면 두 버전 모두 측정한다.
    if (Test-Path -LiteralPath .\obj\before\OneMusic.dll) {
        dotnet .\bin\Release\net8.0-windows10.0.19041.0\PerfChecks.dll before
        if ($LASTEXITCODE -ne 0) { throw '기준판 검사 실패' }
    }
    dotnet .\bin\Release\net8.0-windows10.0.19041.0\PerfChecks.dll after
    if ($LASTEXITCODE -ne 0) { throw '성능판 검사 실패' }
}
finally { Pop-Location }
