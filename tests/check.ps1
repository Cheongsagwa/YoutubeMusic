$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    dotnet build ..\src\OneMusic.csproj -c Debug -p:Optimize=true -p:Platform=x64 -r win-x64 --self-contained true -o .\obj\after
    if ($LASTEXITCODE -ne 0) { throw '비교용 빌드 실패' }
    dotnet build .\PerfChecks.csproj -c Release
    if ($LASTEXITCODE -ne 0) { throw '테스트 빌드 실패' }
    # 최초 작업 때 별도 데이터 경로만 적용한 비교용 DLL이 있으면 두 버전 모두 측정한다.
    if (Test-Path -LiteralPath .\obj\before\OneMusic.dll) {
        dotnet .\bin\Release\net8.0\PerfChecks.dll before
        if ($LASTEXITCODE -ne 0) { throw '기준판 검사 실패' }
    }
    dotnet .\bin\Release\net8.0\PerfChecks.dll after
    if ($LASTEXITCODE -ne 0) { throw '성능판 검사 실패' }
}
finally { Pop-Location }
