# Geçici PostgreSQL kümesi ve LocalDB örneği açar, testleri çalıştırır, sonunda ikisini de siler.
# Kullanım: tests\run-tests.ps1 [-Engine All|Pg|Ms] [-PgBin D:\PostgreSQL\18\bin] [-NoBuild]
# Pg ve Ms ayrı terminallerde aynı anda çalıştırılabilir (önce dotnet build, sonra -NoBuild).
param([ValidateSet('All', 'Pg', 'Ms')][string]$Engine = 'All', [string]$PgBin = 'D:\PostgreSQL\18\bin', [int]$PgPort = 55432, [switch]$NoBuild,
    [string]$Project = 'DbComparer.Tests', [string]$Filter)
$ErrorActionPreference = 'Stop'
$id = [guid]::NewGuid().ToString('N').Substring(0, 8)
$data = Join-Path ([IO.Path]::GetTempPath()) "dbcomparer-pg-$id"
$ms = "DbComparerTest$id"
$pgStarted = $false; $msStarted = $false
try {
    if ($Engine -eq 'Ms') { } elseif (Test-Path "$PgBin\initdb.exe") {
        & "$PgBin\initdb.exe" -D $data -U postgres -A trust -E UTF8 --no-locale -N | Out-Null
        if ($LASTEXITCODE) { throw 'initdb başarısız' }
        # fsync kapalı: veriler atılacak, testler hızlansın
        # -Wait kullanma: arka planda kalan postgres sürecini de bekler
        $p = Start-Process "$PgBin\pg_ctl.exe" "-D `"$data`" -l `"$data\log.txt`" -w -o `"-p $PgPort -h 127.0.0.1 -c fsync=off`" start" -PassThru -WindowStyle Hidden
        if (-not $p.WaitForExit(60000)) { throw 'PostgreSQL 60 sn içinde başlamadı' }
        $pgStarted = $true
        $env:PATH = "$PgBin;$env:PATH" # psql
        & "$PgBin\pg_ctl.exe" -D $data status | Out-Null
        if ($LASTEXITCODE) { throw 'PostgreSQL başlamadı' }
        $env:DBCOMPARER_TEST_PG = "Host=127.0.0.1;Port=$PgPort;Username=postgres;Pooling=false"
    } else { Write-Warning "PostgreSQL bulunamadı ($PgBin); PG testleri atlanacak." }
    if ($Engine -eq 'Pg') { } elseif (Get-Command sqllocaldb -ErrorAction SilentlyContinue) {
        sqllocaldb create $ms -s | Out-Null
        if ($LASTEXITCODE) { throw 'LocalDB başlamadı' }
        $msStarted = $true
        $env:DBCOMPARER_TEST_MSSQL = "Server=(localdb)\$ms;Integrated Security=true;Pooling=false;Encrypt=false"
    } else { Write-Warning 'LocalDB bulunamadı; MSSQL testleri atlanacak.' }
    $a = @('test', "$PSScriptRoot\$Project", '--nologo', '-v', 'q', '--logger', 'console;verbosity=normal', '--blame-hang-timeout', '120s', '--blame-hang-dump-type', 'none')
    if ($Filter) { $a += @('--filter', $Filter) }
    if ($NoBuild) { $a += '--no-build' }
    if ($Engine -ne 'All') { $a += @('--results-directory', (Join-Path ([IO.Path]::GetTempPath()) "dbct-res-$id")) }
    dotnet @a
    $code = $LASTEXITCODE
}
finally {
    if ($pgStarted) { & "$PgBin\pg_ctl.exe" -D $data -m immediate stop | Out-Null }
    if (Test-Path $data) { Remove-Item $data -Recurse -Force -Confirm:$false }
    if ($msStarted) {
        sqllocaldb stop $ms -k | Out-Null; sqllocaldb delete $ms | Out-Null
        $files = Join-Path $env:LOCALAPPDATA "Microsoft\Microsoft SQL Server Local DB\Instances\$ms"
        if (Test-Path $files) { Remove-Item $files -Recurse -Force -Confirm:$false }
        Get-ChildItem $env:USERPROFILE -Filter "dbct_*_$id*" -File | Remove-Item -Force -Confirm:$false
    }
}
exit $code
