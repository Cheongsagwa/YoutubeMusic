# YouTube Music (OneMusic) 배포 — 앱 안 업데이트가 받아 가는 GitHub 릴리스를 만든다
#  1) build-installer.ps1 로 dist\YouTubeMusicSetup.exe 를 만들고
#  2) main 을 push 한 뒤
#  3) 태그 v<버전> 릴리스에 설치 파일을 올린다 (앱은 releases/latest 의 YouTubeMusicSetup.exe 를 본다)
# 필요한 것: GitHub CLI (gh) — 처음 한 번 'gh auth login' 으로 직접 로그인
#  -Beta: main 대신 beta 브랜치에 올리고 사전 배포(태그 v<버전>-beta)로 낸다 — releases/latest 에 안 잡혀 정식 사용자에게는 업데이트로 안 뜬다.
#          버전은 2.5.16.1 처럼 네 자리로 (다음 정식판 2.5.17 이 더 새 버전으로 잡히게)
param([string]$Notes = '', [switch]$Beta)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
Set-Location $root
if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'gh 가 없어요 — winget install GitHub.cli 후 gh auth login' }
gh auth status | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'gh 로그인이 필요해요 — gh auth login' }
$ver = ([xml](Get-Content (Join-Path $root 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $ver) { throw '버전을 못 읽었어요' }
if (git status --porcelain) { throw '커밋 안 된 변경이 있어요' }
& (Join-Path $root 'build-installer.ps1')
# git · gh 는 정상 메시지도 stderr 로 내보낸다 — Stop 이면 그걸 오류로 알고 멈추니 여기부터는 종료 코드로만 본다
$ErrorActionPreference = 'Continue'
$branch = if ($Beta) { 'beta' } else { 'main' }
$tag = if ($Beta) { "v$ver-beta" } else { "v$ver" }
$title = if ($Beta) { "YouTube Music $ver 베타" } else { "YouTube Music $ver" }
$kind = if ($Beta) { @('--prerelease', '--latest=false') } else { @() }
git push origin "HEAD:refs/heads/$branch" 2>&1 | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'push 실패' }
$exe = Join-Path $root 'dist\YouTubeMusicSetup.exe'
if (-not $Notes) { $Notes = (git log -1 --format=%s) }
gh release create $tag $exe --repo Cheongsagwa/YoutubeMusic --target $branch --title $title --notes $Notes @kind
if ($LASTEXITCODE -ne 0) { throw '릴리스 실패' }
"배포 완료: $tag"