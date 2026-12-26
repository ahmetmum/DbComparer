# Verilen DbComparer.exe'yi, Görev Zamanlayıcı'nın yaptığı gibi penceresiz çalıştırır: rapor yazılmalı ve uygulama kendiliğinden kapanmalı.
param([Parameter(Mandatory)][string]$Exe)
$ErrorActionPreference = 'Stop'
$dir = Join-Path ([IO.Path]::GetTempPath()) "dbcomparer-check-$PID"
New-Item -ItemType Directory $dir | Out-Null
$old = $env:DBCOMPARER_HOME
try {
    $env:DBCOMPARER_HOME = $dir
    $ref = [guid]::NewGuid()
    '{"Name":"a","Schema":{"Engine":0}}' | Set-Content "$dir\a.dbsnap"
    @{ Name = 'Kontrol'; Id = [guid]::NewGuid(); Engine = 0; Environments = @(@{ Id = $ref; Name = 'Dev'; SnapshotFile = 'a.dbsnap' }, @{ Id = [guid]::NewGuid(); Name = 'Prod'; SnapshotFile = 'a.dbsnap' }) } | ConvertTo-Json -Depth 5 | Set-Content "$dir\w.dbcmp"
    $p = Start-Process $Exe "--scheduled-check `"$dir\w.dbcmp`" $ref" -PassThru
    if (-not $p.WaitForExit(30000)) { $p.Kill(); throw 'zamanlanmış kontrol kapanmadı' }
    if (-not (Get-ChildItem "$dir\reports\*.html")) { throw 'rapor yazılmadı' }
    'Zamanlanmış kontrol tamam'
}
finally { $env:DBCOMPARER_HOME = $old; Remove-Item $dir -Recurse -Force }
