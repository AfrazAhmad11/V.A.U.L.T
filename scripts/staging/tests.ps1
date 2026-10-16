#requires -Version 7.4
# Only disposable loopback PostgreSQL. Never loads operator configuration or DPAPI files.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Certificate, [int]$Port = 55439,
      [Parameter(Mandatory)][securestring]$Password)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
Import-Module "$PSScriptRoot/Staging.psm1" -Force -DisableNameChecking
Initialize-Driver
Assert-Scripts
$config = @{Host='localhost'; Port=$Port; Database='postgres'; Certificate=$Certificate; CertificateHash=(Get-FileHash $Certificate).Hash}
Assert-Certificate $config
$admin = New-Connection $config 'postgres' $Password
$dbName = 'vault_test_' + [guid]::NewGuid().ToString('N')
$db = $null
$passed = 0
function Test-Case([string]$Name, [scriptblock]$Body) {
    & $Body
    $script:passed++
    Write-Output "PASS $Name"
}
function Expect-Failure([scriptblock]$Body) {
    $failed=$false
    try { & $Body } catch { $failed=$true }
    Assert-That $failed 'Expected failure did not occur.'
}
$runtimePassword = ConvertTo-SecureString 'local-only; quote'' backslash\ special $ pass !' -AsPlainText -Force
try {
    Assert-That (-not (Invoke-Scalar $admin "SELECT EXISTS(SELECT 1 FROM pg_roles WHERE rolname='vault_demo')")) 'Disposable cluster must have no existing vault_demo role.'
    Invoke-Sql $admin "CREATE DATABASE $dbName"
    $config.Database=$dbName
    $db = New-Connection $config 'postgres' $Password
    Invoke-Sql $db 'CREATE SCHEMA vault; CREATE TABLE vault.secret_sentinel(id integer); INSERT INTO vault.secret_sentinel VALUES(7)'
    $fingerprint = Get-ManagedFingerprint $db
    Test-Case 'empty state; three pending; managed Vault ignored' { Assert-Empty (Get-State $db) }
    Test-Case 'wrong password rejected' {
        Expect-Failure { $c=New-Connection $config 'postgres' (ConvertTo-SecureString 'incorrect' -AsPlainText -Force); $c.Dispose() }
    }
    Test-Case 'wrong TLS hostname rejected' {
        $bad=$config.Clone(); $bad.Host='127.0.0.1'
        Expect-Failure { $c=New-Connection $bad 'postgres' $Password; $c.Dispose() }
    }
    Test-Case 'invalid CA rejected' {
        $bad=$config.Clone(); $bad.Certificate="$PSScriptRoot/verify.sql"
        Expect-Failure { Assert-Certificate $bad }
        Expect-Failure { $c=New-Connection $bad 'postgres' $Password; $c.Dispose() }
    }
    Test-Case 'untrusted and expired certificates rejected' {
        $rsa=[Security.Cryptography.RSA]::Create(2048)
        $request=[Security.Cryptography.X509Certificates.CertificateRequest]::new('CN=untrusted-local-test',$rsa,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $temp=Join-Path ([IO.Path]::GetTempPath()) ('vault-ca-'+[guid]::NewGuid().ToString('N')+'.pem')
        try {
            $cert=$request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-1),[DateTimeOffset]::UtcNow.AddDays(1))
            try { [IO.File]::WriteAllText($temp,$cert.ExportCertificatePem()) } finally { $cert.Dispose() }
            $bad=$config.Clone(); $bad.Certificate=$temp; $bad.CertificateHash=(Get-FileHash $temp).Hash
            Assert-Certificate $bad
            Expect-Failure { $c=New-Connection $bad 'postgres' $Password; $c.Dispose() }
            $cert=$request.CreateSelfSigned([DateTimeOffset]::UtcNow.AddDays(-2),[DateTimeOffset]::UtcNow.AddDays(-1))
            try { [IO.File]::WriteAllText($temp,$cert.ExportCertificatePem()) } finally { $cert.Dispose() }
            $bad.CertificateHash=(Get-FileHash $temp).Hash
            Expect-Failure { Assert-Certificate $bad }
        } finally { $rsa.Dispose(); if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp } }
    }
    Test-Case 'stale/unapproved checkout rejected before network' { Expect-Failure { Assert-Checkout ('0'*40) } }
    Test-Case 'target session port, hostname, database and identity checks' {
        $target=@{Project=('a'*20); Host='aws-0-us-east-1.pooler.supabase.com'; Port=5432; Database='postgres'; Owner=('postgres.'+('a'*20)); Runtime=('vault_demo.'+('a'*20))}
        Assert-Target $target
        foreach ($key in @('Port','Host','Database','Owner','Runtime','Project')) {
            $bad=$target.Clone(); $bad[$key]=if ($key -eq 'Port') {6543} else {'wrong'}
            Expect-Failure { Assert-Target $bad }
        }
    }
    if ($IsWindows) {
        Test-Case 'idempotent private setup with per-user directory/file ACLs' {
            $temp=Join-Path ([IO.Path]::GetTempPath()) ('vault-setup-'+[guid]::NewGuid().ToString('N'))
            $local=$config.Clone()
            try {
                $cred=[pscredential]::new('local-test',$runtimePassword)
                Save-LocalSetup $local $cred $cred $temp
                Save-LocalSetup $local $cred $cred $temp
                Assert-Certificate $local
                $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
                foreach ($path in @($temp,"$temp/owner.xml","$temp/runtime.xml","$temp/config.json","$temp/ca.pem")) {
                    $acl=Get-Acl -LiteralPath $path
                    Assert-That $acl.AreAccessRulesProtected 'Private ACL inheritance is enabled.'
                    foreach ($rule in $acl.Access) { Assert-That ($rule.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value -ceq $sid) 'Unexpected private-file access.' }
                }
            } finally {
                foreach ($name in @('owner.xml','runtime.xml','config.json','ca.pem')) {
                    $path=Join-Path $temp $name
                    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
                }
                if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
            }
        }
        Test-Case 'Windows DPAPI credential round-trip outside checkout' {
            $temp=Join-Path ([IO.Path]::GetTempPath()) ('vault-dpapi-'+[guid]::NewGuid().ToString('N')+'.xml')
            try {
                [pscredential]::new('local-test',$runtimePassword) | Export-Clixml -LiteralPath $temp
                $restored=Import-Clixml -LiteralPath $temp
                Assert-That ($restored.GetNetworkCredential().Password -ceq 'local-only; quote'' backslash\ special $ pass !') 'DPAPI round-trip failed.'
                Assert-That ((Get-Content -LiteralPath $temp -Raw) -notmatch 'local-only') 'Credential file exposed plaintext.'
            } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp } }
        }
    }
    Test-Case 'transaction failure injection at each installation script' {
        $module=Get-Module Staging
        foreach ($match in @('CREATE TABLE IF NOT EXISTS','demo_no_entry_fee_or_prize','CREATE ROLE vault_demo','ALTER ROLE vault_demo PASSWORD')) {
            & $module {
                param($pattern)
                $script:OriginalSql=(Get-Command Invoke-Sql).ScriptBlock
                $script:FailurePattern=$pattern
                function script:Invoke-Sql($Connection,[string]$Sql) {
                    & $script:OriginalSql $Connection $Sql
                    if ($Sql.Contains($script:FailurePattern)) { & $script:OriginalSql $Connection 'SELECT 1/0' }
                }
            } $match
            try { Expect-Failure { Invoke-Install $db $runtimePassword } }
            finally { & $module { Set-Item Function:script:Invoke-Sql $script:OriginalSql } }
            Assert-Empty (Get-State $db)
            Assert-That (-not (Invoke-Scalar $admin "SELECT EXISTS(SELECT 1 FROM pg_roles WHERE rolname='vault_demo')")) 'Failed installation leaked runtime role.'
        }
    }
    Test-Case 'partial history blocks installation' {
        Invoke-Sql $db 'CREATE SCHEMA vault_app; CREATE TABLE vault_app."__EFMigrationsHistory" ("MigrationId" text); INSERT INTO vault_app."__EFMigrationsHistory" VALUES (''20261008231309_InitialPostgres'')'
        Expect-Failure { Invoke-Install $db $runtimePassword }
        Invoke-Sql $db 'DROP SCHEMA vault_app CASCADE'
    }
    Test-Case 'empty namespace and unexpected application objects block installation' {
        Invoke-Sql $db 'CREATE SCHEMA vault_app'
        Expect-Failure { Invoke-Install $db $runtimePassword }
        Invoke-Sql $db 'CREATE TABLE vault_app.unexpected(id integer)'
        Expect-Failure { Invoke-Install $db $runtimePassword }
        Invoke-Sql $db 'DROP SCHEMA vault_app CASCADE'
    }
    Test-Case 'old history blocks installation using catalog metadata only' {
        Invoke-Sql $db 'CREATE SCHEMA old_app; CREATE TABLE old_app."__EFMigrationsHistory"(id integer)'
        Expect-Failure { Invoke-Install $db $runtimePassword }
        Invoke-Sql $db 'DROP SCHEMA old_app CASCADE'
    }
    Test-Case 'install approved migrations/guard/role atomically' { Invoke-Install $db $runtimePassword; Assert-Installed $db }
    Test-Case 'special-character runtime password; authenticated read and denied financial EXPLAIN' {
        $runtime=New-Connection $config 'vault_demo' $runtimePassword
        try { Assert-Runtime $runtime } finally { $runtime.Dispose() }
    }
    Test-Case 'verify is read only and repeatable' {
        $tx=$db.BeginTransaction()
        try { Invoke-Sql $db 'SET TRANSACTION READ ONLY'; Assert-Installed $db; Assert-Installed $db }
        finally { $tx.Dispose() }
    }
    Test-Case 'previously migrated schema blocks apply' { Expect-Failure { Invoke-Install $db $runtimePassword } }
    Test-Case 'missing and excessive grants detected' {
        foreach ($sql in @('REVOKE INSERT ON vault_app."Tournaments" FROM vault_demo', 'GRANT UPDATE ON vault_app."Wallets" TO vault_demo', 'GRANT UPDATE("Role") ON vault_app."Users" TO vault_demo', 'GRANT USAGE ON SCHEMA vault_app TO PUBLIC')) {
            $tx=$db.BeginTransaction()
            try { Invoke-Sql $db $sql; Expect-Failure { Assert-Installed $db } } finally { $tx.Dispose() }
        }
    }
    Test-Case 'unauthorized table and column INSERT/REFERENCES including financial tables' {
        foreach ($grant in @(
            'INSERT ON vault_app."Transactions"',
            'INSERT("Amount") ON vault_app."Transactions"',
            'INSERT("MigrationId") ON vault_app."__EFMigrationsHistory"',
            'REFERENCES ON vault_app."Wallets"',
            'REFERENCES("Balance") ON vault_app."Wallets"',
            'REFERENCES("Amount") ON vault_app."Transactions"',
            'REFERENCES("Amount") ON vault_app."TournamentSettlements"',
            'REFERENCES("TournamentId") ON vault_app."Tournaments"'
        )) {
            foreach ($recipient in @('vault_demo','PUBLIC','vault_test_parent')) {
                $tx=$db.BeginTransaction()
                try {
                    if ($recipient -eq 'vault_test_parent') {
                        Invoke-Sql $db 'CREATE ROLE vault_test_parent; ALTER ROLE vault_demo INHERIT; GRANT vault_test_parent TO vault_demo WITH INHERIT TRUE'
                    }
                    Invoke-Sql $db "GRANT $grant TO $recipient"
                    # Prove the permission is effective, even when other audit gates
                    # (PUBLIC ACL or forbidden membership) also reject this state.
                    $columnMatch=[regex]::Match($grant,'^\w+\("([^"]+)"\)'); $column=$columnMatch.Success; $columnName=$columnMatch.Groups[1].Value
                    $privilege=($grant -split '[ (]')[0]
                    $relation=($grant -split ' ON ')[-1]
                    $probe=if ($column) { "SELECT has_column_privilege('vault_demo','$relation','$columnName','$privilege')" } else { "SELECT has_table_privilege('vault_demo','$relation','$privilege')" }
                    Assert-That (Invoke-Scalar $db $probe) 'Test did not establish effective excess privilege.'
                    Expect-Failure { Assert-Installed $db }
                } finally { $tx.Dispose() }
                Assert-Installed $db
            }
        }
    }
    Test-Case 'valid restricted runtime retains permitted column privileges' {
        Assert-That (Invoke-Scalar $db @'
SELECT has_column_privilege('vault_demo','vault_app."Users"','CampusChampionCount','UPDATE')
 AND has_column_privilege('vault_demo','vault_app."Wallets"','Balance','INSERT')
 AND NOT has_column_privilege('vault_demo','vault_app."Wallets"','Balance','UPDATE')
 AND NOT has_column_privilege('vault_demo','vault_app."Transactions"','Amount','INSERT')
 AND NOT has_column_privilege('vault_demo','vault_app."TournamentSettlements"','Amount','REFERENCES')
'@) 'Approved runtime column access changed.'
        Assert-Installed $db
    }
    Test-Case 'missing/weakened money constraints detected' {
        $tx=$db.BeginTransaction()
        try {
            Invoke-Sql $db 'ALTER TABLE vault_app."Wallets" DROP CONSTRAINT demo_zero_wallet; ALTER TABLE vault_app."Wallets" ADD CONSTRAINT demo_zero_wallet CHECK (true)'
            Expect-Failure { Assert-Installed $db }
        } finally { $tx.Dispose() }
    }
    Test-Case 'modified signup trigger body detected' {
        $tx=$db.BeginTransaction()
        try {
            Invoke-Sql $db 'CREATE OR REPLACE FUNCTION vault_app.demo_signup_guard() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$'
            Expect-Failure { Assert-Installed $db }
        } finally { $tx.Dispose() }
    }
    Test-Case 'database rejects nonzero wallet even as owner' {
        $tx=$db.BeginTransaction()
        try {
            $state=$null
            try { Invoke-Sql $db 'INSERT INTO vault_app."Wallets" ("UserId","Balance","VaultPoints","Currency","CreatedAt") VALUES(999,1,0,''PKR'',now())' }
            catch {
                $errorObject=$_.Exception
                while ($errorObject.InnerException) { $errorObject=$errorObject.InnerException }
                $state=$errorObject.SqlState
            }
            Assert-That ($state -ceq '23514') 'Expected financial CHECK violation.'
        } finally { $tx.Dispose() }
    }
    Test-Case 'managed vault preserved' { Assert-That ((Get-ManagedFingerprint $db) -ceq $fingerprint) 'Managed metadata changed.'; Assert-That ((Invoke-Scalar $db 'SELECT id FROM vault.secret_sentinel') -eq 7) 'Test sentinel changed.' }
    Write-Output "PASS $passed test groups (local disposable PostgreSQL only)"
} finally {
    if ($db) {
        $db.Dispose()
        Invoke-Sql $admin "DROP DATABASE $dbName WITH (FORCE)"
        if (Invoke-Scalar $admin "SELECT EXISTS(SELECT 1 FROM pg_roles WHERE rolname='vault_demo')") {
            Invoke-Sql $admin 'REVOKE CONNECT ON DATABASE postgres FROM vault_demo'
            Invoke-Sql $admin 'DROP ROLE vault_demo'
        }
    }
    $admin.Dispose()
}
