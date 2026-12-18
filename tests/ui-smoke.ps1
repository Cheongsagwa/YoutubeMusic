# 실제 창·계정·네트워크 없이 WinUI 구성 요소만 확인한다.
$ErrorActionPreference = 'Stop'
$previousData = $env:ONEMUSIC_DATA
Push-Location $PSScriptRoot
try {
    $source = Join-Path $PSScriptRoot 'obj/ui-check'
    $run = Join-Path $PSScriptRoot 'obj/ui-run'
    New-Item -ItemType Directory -Force $source | Out-Null
    Get-ChildItem ../src -Exclude bin,obj,App.xaml.cs | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $source -Recurse -Force
    }
    Copy-Item SmokeApp.cs.txt (Join-Path $source 'App.xaml.cs') -Force
    dotnet build "$source/OneMusic.csproj" -c Debug -p:Optimize=true -p:Platform=x64 -r win-x64 --self-contained true -o $run
    if ($LASTEXITCODE) { throw 'WinUI 테스트 빌드 실패' }
    $env:ONEMUSIC_DATA = Join-Path $run 'isolated-data'
    $result = Join-Path $run 'result.txt'
    Set-Content $result 'No result'
    $p = Start-Process -FilePath (Join-Path $run 'OneMusic.exe') -WorkingDirectory $run -WindowStyle Hidden -PassThru
    if (!$p.WaitForExit(30000)) { throw 'WinUI 테스트 시간 초과' }
    $report = Get-Content $result -Raw
    if ($p.ExitCode -ne 0 -or $report -notlike 'PASS*') { throw "WinUI test exit $($p.ExitCode) — $report" }
    Write-Output $report
}
finally {
    $env:ONEMUSIC_DATA = $previousData
    Pop-Location
}
