# 켜져 있는 OneMusic 에 원격 통로로 말을 걸어 본다.
#   .\remote-try.ps1                         내 재생목록
#   .\remote-try.ps1 -List 3                 3번째 재생목록의 곡 전부
#   .\remote-try.ps1 -List 3 -Play 150       그 목록의 150번째 곡부터 재생
#   .\remote-try.ps1 -List 3 -Shuffle        섞어서 재생
param([int]$List, [int]$Play, [switch]$Shuffle, [string]$Pipe = 'OneMusic-remote')
$ErrorActionPreference = 'Stop'
$utf8 = New-Object System.Text.UTF8Encoding($false)
[Console]::OutputEncoding = $utf8
$c = New-Object System.IO.Pipes.NamedPipeClientStream('.', $Pipe, [System.IO.Pipes.PipeDirection]::InOut, [System.IO.Pipes.PipeOptions]::Asynchronous)
try { $c.Connect(3000) } catch { Write-Host '연결 안 됨. OneMusic 이 켜져 있는지, 통로가 있는 버전인지 확인 필요'; exit 1 }
$r = New-Object System.IO.StreamReader($c, $utf8)
$script:n = 0
function Send-Ask($ask) {
    $ask.n = ++$script:n
    $bytes = $utf8.GetBytes((ConvertTo-Json $ask -Compress) + "`n")
    $c.Write($bytes, 0, $bytes.Length); $c.Flush()
    $line = $r.ReadLine()
    if ($null -eq $line) { throw '연결이 끊김' }
    $a = ConvertFrom-Json $line
    if (-not $a.ok) { Write-Host "실패: $($a.error)"; exit 1 }
    $a
}
try {
    $lists = @((Send-Ask @{ do = 'lists' }).lists)
    if (-not $List) { $i = 0; foreach ($l in $lists) { $i++; Write-Host ("{0,3}  {1}  ({2})" -f $i, $l.title, $l.sub) }; return }
    if ($List -gt $lists.Count) { Write-Host '그 번호의 재생목록 없음'; exit 1 }
    $id = $lists[$List - 1].id
    if ($Shuffle) { [void](Send-Ask @{ do = 'play'; list = $id; shuffle = $true }); Write-Host '섞어서 재생 시작'; return }
    $all = @()
    do {
        $a = Send-Ask @{ do = 'tracks'; list = $id; from = $all.Count }
        $got = @($a.tracks); $all += $got
    } while ($a.more -and $got.Count)
    if ($Play) {
        if ($Play -gt $all.Count) { Write-Host "곡이 $($all.Count)개뿐"; exit 1 }
        $t = $all[$Play - 1]
        [void](Send-Ask @{ do = 'play'; list = $id; index = $Play - 1; id = $t.id; shuffle = $false })
        Write-Host "재생 시작: $Play. $($t.title)"
        return
    }
    $i = 0; foreach ($t in $all) { $i++; Write-Host ("{0,4}  {1}  -  {2}" -f $i, $t.title, $t.artist) }
}
finally { $c.Dispose() }
