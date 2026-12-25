#requires -Version 7.4
# Use pwsh -NoProfile -File em processo novo. Instância e dados sempre sintéticos.
param([Parameter(Mandatory)][string]$PgBin, [switch]$RunTests)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$api = Join-Path $PSScriptRoot '../ContasMensais.API'
$dll = Join-Path $api 'bin/Release/net10.0/ContasMensais.API.dll'
if (!(Test-Path -LiteralPath $dll)) { throw 'Compile a API em Release antes do ensaio.' }
$work = Join-Path ([IO.Path]::GetTempPath()) ('contas-ensaio-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
$cluster = Join-Path $work 'cluster'
$pw = Join-Path $work 'init.tmp'
$listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$listener.Start()
$port = $listener.LocalEndpoint.Port
$listener.Stop()
$network = @('-h','127.0.0.1','-p',"$port",'-U','contas_test','-w')
$env:PGSERVICE = $null
$env:PGHOSTADDR = $null
$env:PGOPTIONS = $null
$env:PGPASSWORD = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(24))
[IO.File]::WriteAllText($pw, $env:PGPASSWORD, [Text.Encoding]::ASCII)
try {
    & "$PgBin/initdb" -D $cluster -U contas_test -A scram-sha-256 "--pwfile=$pw" --locale=C --encoding=UTF8 | Out-Null
} finally {
    Remove-Item -LiteralPath $pw
}

& "$PgBin/pg_ctl" -D $cluster -l "$work/test.log" -o "-h 127.0.0.1 -p $port" -w start
try {
    & "$PgBin/createdb" @network contas_test
    & "$PgBin/createdb" @network contas_restore
    if ($RunTests) {
        $env:CONTAS_TEST_POSTGRES = "Host=127.0.0.1;Port=$port;Database=contas_test;Username=contas_test;Password=$env:PGPASSWORD"
        dotnet test "$PSScriptRoot/ContasMensais.API.Tests.csproj" --no-build -c Release
    }

    $psql = $network + @('-X','-q','-v','ON_ERROR_STOP=1')
    # Testa também a atualização de uma versão privada que ainda não tem o canal de e-mail.
    $patch = dotnet $dll --schema postgresql email
    @(
        'CREATE SCHEMA versao_anterior; SET search_path TO versao_anterior;'
        'CREATE TABLE "Usuarios" ("Id" uuid PRIMARY KEY);'
        'CREATE TABLE "Entries" ("Id" uuid PRIMARY KEY);'
        $patch
        'SELECT 1 FROM "MailDeliveries" LIMIT 0; SELECT 1 FROM "MailPreferences" LIMIT 0;'
    ) | & "$PgBin/psql" @psql -d contas_test
    dotnet $dll --schema postgresql new | & "$PgBin/psql" @psql -d contas_test
    @"
INSERT INTO "Contas" ("Id","Nome","Ano","Mes","DataVencimento","Paga","QuantidadeParcelas","ValorParcela")
VALUES ('80cd4d81-9d2f-4a58-b818-0f688102ac1a','Parcela de ensaio',2025,1,'2025-01-20',true,12,100.00);
INSERT INTO "Receitas" ("Id","Ano","Mes","AtualizadoEm","ValorTotal")
VALUES ('eb4abbc4-4c33-4709-8a23-0e28421d6e63',2025,1,'2025-01-03 10:30:00+00',1234.56);
"@ | & "$PgBin/psql" @psql -d contas_test

    $check = Join-Path $api 'DbContext/conciliar-postgresql.sql'
    $before = & "$PgBin/psql" @psql -At -d contas_test -f $check
    & "$PgBin/pg_dump" @network -Fc -d contas_test -f "$work/base.dump"
    & "$PgBin/pg_restore" @network --no-owner --no-privileges --exit-on-error -d contas_restore "$work/base.dump"
    $after = & "$PgBin/psql" @psql -At -d contas_restore -f $check
    if (!$before -or (Compare-Object $before $after)) { throw 'A conciliação após o restore divergiu.' }
    Write-Output 'Backup restaurado em banco separado e conciliação sintética aprovada.'
} finally {
    & "$PgBin/pg_ctl" -D $cluster -m fast -w stop
    $env:CONTAS_TEST_POSTGRES = $null
    $env:PGPASSWORD = $null
}
