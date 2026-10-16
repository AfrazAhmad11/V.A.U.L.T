# PowerShell 7.4+ / .NET 8. No provider exception text is safe to print.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:Root = (Resolve-Path "$PSScriptRoot/../..").Path
$script:DriverContext = $null
$script:Ids = @('20261008231309_InitialPostgres','20261011220437_PostgresMatchIntegrity','20261011230000_PostgresActivateSafeLegacyFinals')
$script:Tables = @('Users','Wallets','Transactions','Tournaments','TournamentRegistrations','Brackets','Matches','Disputes','TournamentSettlements','__EFMigrationsHistory')

function Assert-That($Condition, [string]$Message) {
    if (-not $Condition) { throw [InvalidOperationException]::new($Message) }
}
function Get-DriverBytes([string]$Directory) {
    $manifest = Get-Content "$PSScriptRoot/driver/approved-dlls.json" -Raw | ConvertFrom-Json -AsHashtable
    $names = @('Microsoft.Extensions.DependencyInjection.Abstractions.dll','Microsoft.Extensions.Logging.Abstractions.dll','Npgsql.dll')
    Assert-That ($manifest.Count -eq 3 -and @($names | Where-Object { -not $manifest.ContainsKey($_) }).Count -eq 0) 'Invalid approved driver manifest.'
    $result = @{}
    foreach ($name in $names) {
        # Verify the very bytes that will be loaded, avoiding a hash/load file race.
        $bytes = [IO.File]::ReadAllBytes((Join-Path $Directory $name))
        Assert-That ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ceq $manifest[$name]) 'Driver provenance mismatch. Stop and review the local driver cache.'
        $result[$name.Substring(0,$name.Length-4)] = $bytes
    }
    return $result
}
function Build-Driver([string]$Destination) {
    # A new project, obj, output AND package directory: no ignored backend output,
    # global NuGet cache, checkout Directory.Build.* or ambient NuGet sources.
    $fresh = Join-Path ([IO.Path]::GetTempPath()) ('vault-driver-'+[guid]::NewGuid().ToString('N'))
    [void](New-Item -ItemType Directory -Path $fresh)
    try {
        Copy-Item "$PSScriptRoot/driver/Driver.csproj","$PSScriptRoot/driver/packages.lock.json" $fresh
        '<configuration><packageSources><clear/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>' | Set-Content "$fresh/NuGet.Config"
        & dotnet restore "$fresh/Driver.csproj" --locked-mode --no-cache --packages "$fresh/packages" --configfile "$fresh/NuGet.Config" -p:ImportDirectoryBuildProps=false -p:ImportDirectoryBuildTargets=false *> $null
        Assert-That ($LASTEXITCODE -eq 0) 'Isolated locked driver restore failed.'
        & dotnet publish "$fresh/Driver.csproj" --no-restore --configuration Release --output "$fresh/output" -p:ImportDirectoryBuildProps=false -p:ImportDirectoryBuildTargets=false *> $null
        Assert-That ($LASTEXITCODE -eq 0) 'Isolated driver build failed.'
        $verified = Get-DriverBytes "$fresh/output"
        [void](New-Item -ItemType Directory -Path $Destination -Force)
        foreach ($name in $verified.Keys) { [IO.File]::WriteAllBytes("$Destination/$name.dll",$verified[$name]) }
    } finally {
        # Only the freshly created, absolute GUID directory is removed.
        Assert-That ([IO.Path]::GetFullPath($fresh).StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()),[StringComparison]::OrdinalIgnoreCase)) 'Invalid build cleanup path.'
        Remove-Item -LiteralPath $fresh -Recurse -Force
    }
}
function Initialize-Driver {
    $identity = @('Driver.csproj','packages.lock.json','approved-dlls.json') | ForEach-Object { Get-SqlHash "$PSScriptRoot/driver/$_" }
    $key = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($identity -join ':')))
    $bin = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) "VAULT/driver/$key"
    if (-not (Test-Path -LiteralPath $bin)) { Build-Driver $bin }
    $bytes = Get-DriverBytes $bin
    if ($script:DriverContext) { return }
    Assert-That (-not ([AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.GetName().Name -eq 'Npgsql' })) 'Npgsql was already loaded outside the verified driver context. Start a fresh PowerShell process.'
    # Keep package dependencies isolated from PowerShell's own versions. Only the
    # three approved package assemblies can resolve here; framework uses .NET.
    if (-not ('VaultStaging.DriverContext' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
namespace VaultStaging {
    public sealed class DriverContext : AssemblyLoadContext {
        private readonly Dictionary<string, byte[]> images;
        public DriverContext(Dictionary<string, byte[]> images) : base("VaultStagingDriver", false) { this.images = images; }
        protected override Assembly Load(AssemblyName name) {
            if (images.TryGetValue(name.Name, out var bytes)) return LoadFromStream(new MemoryStream(bytes, false));
            return null;
        }
        public Assembly Start() { return LoadFromAssemblyName(new AssemblyName("Npgsql")); }
    }
}
'@
    }
    $images = [Collections.Generic.Dictionary[string,byte[]]]::new()
    foreach ($name in $bytes.Keys) { $images.Add($name,$bytes[$name]) }
    $script:DriverContext = [VaultStaging.DriverContext]::new($images)
    $script:DriverAssembly = $script:DriverContext.Start()
}
function Assert-Checkout([string]$ApprovedCommit) {
    Assert-That ($ApprovedCommit -cmatch '^[a-f0-9]{40}$') 'Approved commit must be a full SHA.'
    $head = & git -C $script:Root rev-parse HEAD 2>$null
    Assert-That ($LASTEXITCODE -eq 0 -and $head -ceq $ApprovedCommit) 'Checkout differs from approved commit.'
    $dirty = & git --no-optional-locks -C $script:Root status --porcelain --untracked-files=all 2>$null
    Assert-That ($LASTEXITCODE -eq 0 -and -not $dirty) 'Checkout must be clean, including untracked files.'
    $remote = & git -C $script:Root ls-remote https://github.com/AfrazAhmad11/V.A.U.L.T.git refs/heads/main 2>$null
    Assert-That ($LASTEXITCODE -eq 0 -and ($remote -split '\s+')[0] -ceq $ApprovedCommit) 'Cannot attest latest approved main; refresh/review main and repeat setup.'
    & git -C $script:Root merge-base --is-ancestor 1f08eff6e5db0632e33589d8db763513f2adb1ad $ApprovedCommit 2>$null
    Assert-That ($LASTEXITCODE -eq 0) 'Approved main must include PR #7.'
    Assert-Scripts
}
function Assert-Scripts {
    $manifest = Get-Content "$PSScriptRoot/approved-sql.json" -Raw | ConvertFrom-Json -AsHashtable
    $required = @('scripts/staging/migrations.sql','deployment/demo-database-guard.sql','deployment/runtime-role.sql')
    Assert-That ($manifest.Count -eq 3 -and @($required | Where-Object { -not $manifest.ContainsKey($_) }).Count -eq 0) 'SQL manifest must contain exactly the three installation scripts.'
    foreach ($path in $manifest.Keys) {
        Assert-That ((Get-SqlHash "$script:Root/$path") -eq $manifest[$path]) 'Approved SQL hash mismatch.'
        $sql = Get-Content "$script:Root/$path" -Raw
        Assert-That ($sql -notmatch '(?i)\bvault\s*\.|"vault"|\b(?:DROP\s+(?:DATABASE|SCHEMA)|ALTER\s+SYSTEM)\b') 'SQL crosses the installation boundary.'
    }
    $sql = Get-Content "$PSScriptRoot/migrations.sql" -Raw
    $found = [regex]::Matches($sql,"VALUES \('([0-9]+_[A-Za-z]+)', '8\.0\.31'\)") | ForEach-Object { $_.Groups[1].Value }
    Assert-That (($found -join ',') -ceq ($script:Ids -join ',')) 'Migration SQL does not match the three approved migration IDs.'
    $sourceIds = Get-ChildItem "$script:Root/vault-backend/Migrations/Postgres" -Filter '*.cs' | Where-Object { $_.BaseName -match '^\d{14}_' -and $_.Name -notlike '*.Designer.cs' } | Sort-Object Name | ForEach-Object { $_.BaseName }
    Assert-That (($sourceIds -join ',') -ceq ($script:Ids -join ',')) 'PostgreSQL migration source set differs from the approved installation baseline.'
}
function Get-SqlHash([string]$Path) {
    # Git checkouts can use CRLF or LF; hash the same logical UTF-8 SQL on both.
    $bytes = [Text.Encoding]::UTF8.GetBytes((Get-Content -LiteralPath $Path -Raw).Replace("`r`n","`n"))
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
}
function Assert-Target($Config) {
    Assert-That ($Config.Project -cmatch '^[a-z0-9]{20}$') 'Invalid Supabase project reference.'
    Assert-That ($Config.Host -cmatch '^aws-[0-9]+-[a-z0-9-]+\.pooler\.supabase\.com$') 'Use the exact Supabase session pooler hostname.'
    Assert-That ($Config.Port -eq 5432 -and $Config.Database -ceq 'postgres') 'Only session port 5432 and database postgres are approved.'
    Assert-That ($Config.Owner -ceq "postgres.$($Config.Project)" -and $Config.Runtime -ceq "vault_demo.$($Config.Project)") 'Owner and runtime pooler identities must match the target project.'
    Assert-That ($Config.Owner -cne $Config.Runtime) 'Separate identities are required.'
}
function Assert-Certificate($Config) {
    Assert-That (Test-Path -LiteralPath $Config.Certificate -PathType Leaf) 'Certificate file missing.'
    Assert-That ((Get-FileHash -LiteralPath $Config.Certificate -Algorithm SHA256).Hash -eq $Config.CertificateHash) 'Certificate changed; repeat setup after reviewing it.'
    $cert = [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPem([IO.File]::ReadAllText($Config.Certificate))
    try { Assert-That ($cert.NotBefore.ToUniversalTime() -le [datetime]::UtcNow -and $cert.NotAfter.ToUniversalTime() -gt [datetime]::UtcNow) 'Certificate is outside its validity period.' }
    finally { $cert.Dispose() }
}
function New-Connection($Config, [string]$User, [securestring]$Password) {
    $builder = [Activator]::CreateInstance($script:DriverAssembly.GetType('Npgsql.NpgsqlConnectionStringBuilder', $true))
    $builder.Host = $Config.Host; $builder.Port = $Config.Port; $builder.Database = $Config.Database
    $builder.Username = $User; $builder.SslMode = [Enum]::Parse($script:DriverAssembly.GetType('Npgsql.SslMode', $true),'VerifyFull')
    $builder.RootCertificate = $Config.Certificate; $builder.Pooling = $false
    $builder.Timeout = 10; $builder.CommandTimeout = 30; $builder.IncludeErrorDetail = $false
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Password)
    try {
        $builder.Password = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr)
        $conn = [Activator]::CreateInstance($script:DriverAssembly.GetType('Npgsql.NpgsqlConnection', $true), @($builder.ConnectionString))
        $conn.Open()
        return $conn
    } finally {
        [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr)
        $builder.Clear()
    }
}
function Save-LocalSetup($Config, [pscredential]$Owner, [pscredential]$Runtime, [string]$PrivatePath) {
    Assert-That $IsWindows 'Windows DPAPI is required.'
    [void](New-Item -ItemType Directory -Path $PrivatePath -Force)
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetAccessRuleProtection($true,$false)
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
    $acl.SetOwner($sid)
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
    [IO.FileSystemAclExtensions]::SetAccessControl([IO.DirectoryInfo]::new($PrivatePath),$acl)
    # Apply private ACLs before overwriting any existing file with explicit ACLs.
    foreach ($name in @('owner.xml','runtime.xml','config.json','ca.pem')) {
        $path = Join-Path $PrivatePath $name
        if (-not (Test-Path -LiteralPath $path)) { [void](New-Item -ItemType File -Path $path) }
        $fileAcl = [Security.AccessControl.FileSecurity]::new()
        $fileAcl.SetAccessRuleProtection($true,$false); $fileAcl.SetOwner($sid)
        $fileAcl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,'FullControl','Allow'))
        [IO.FileSystemAclExtensions]::SetAccessControl([IO.FileInfo]::new($path),$fileAcl)
    }
    # Windows Export-Clixml uses current-user DPAPI, never a portable plaintext key.
    $Owner | Export-Clixml -LiteralPath "$PrivatePath/owner.xml"
    $Runtime | Export-Clixml -LiteralPath "$PrivatePath/runtime.xml"
    $destination = [IO.Path]::GetFullPath("$PrivatePath/ca.pem")
    if (-not $Config.Certificate.Equals($destination,[StringComparison]::OrdinalIgnoreCase)) {
        Copy-Item -LiteralPath $Config.Certificate -Destination $destination -Force
    }
    $Config.Certificate = $destination
    $Config | ConvertTo-Json | Set-Content -LiteralPath "$PrivatePath/config.json" -Encoding utf8
}
function Invoke-Scalar($Connection, [string]$Sql) {
    $cmd = $Connection.CreateCommand(); $cmd.CommandText = $Sql
    try { return $cmd.ExecuteScalar() } finally { $cmd.Dispose() }
}
function Invoke-Sql($Connection, [string]$Sql) {
    $cmd = $Connection.CreateCommand(); $cmd.CommandText = $Sql
    try { [void]$cmd.ExecuteNonQuery() } finally { $cmd.Dispose() }
}
function Get-State($Connection) {
    # Catalog metadata only, including in managed vault. Never select Vault secrets.
    $sql = @'
SELECT json_build_object(
 'schema', EXISTS(SELECT 1 FROM pg_namespace WHERE nspname='vault_app'),
 'objects', (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='vault_app'),
 'old', (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
   WHERE n.nspname NOT IN ('vault_app','pg_catalog','information_schema')
   AND c.relname IN ('__EFMigrationsHistory','Users','Wallets','Transactions','Tournaments','TournamentRegistrations','Brackets','Matches','Disputes','TournamentSettlements')),
 'history', to_regclass('vault_app."__EFMigrationsHistory"') IS NOT NULL)::text
'@
    $state = Invoke-Scalar $Connection $sql | ConvertFrom-Json
    $state | Add-Member NoteProperty Ids @()
    if ($state.history) {
        $json = Invoke-Scalar $Connection 'SELECT coalesce(json_agg("MigrationId" ORDER BY "MigrationId"),''[]'')::text FROM vault_app."__EFMigrationsHistory"'
        $state.Ids = @($json | ConvertFrom-Json)
    }
    return $state
}
function Assert-Empty($State) {
    Assert-That ($State.old -eq 0) 'Old application objects or migration history detected; a separate recovery review is required.'
    Assert-That (-not $State.schema -and $State.objects -eq 0 -and -not $State.history -and $State.Ids.Count -eq 0) 'Application schema/history already exists or is partial. Installation blocked.'
}
function Write-Migrations($State) {
    foreach ($id in $script:Ids) {
        $status = if ($id -cin $State.Ids) { 'APPLIED' } else { 'PENDING' }
        Write-Output "$status $id"
    }
}
function Get-ManagedFingerprint($Connection) {
    # Only metadata, never any relation contents or secret identifiers.
    return Invoke-Scalar $Connection @'
SELECT md5(concat(
 (SELECT coalesce(string_agg(row(n.oid,n.nspowner,n.nspacl)::text,',' ORDER BY n.oid),'') FROM pg_namespace n WHERE nspname='vault'),
 (SELECT coalesce(string_agg(row(c.oid,c.relname,c.relowner,c.relacl)::text,',' ORDER BY c.oid),'') FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='vault'),
 (SELECT coalesce(string_agg(row(p.oid,p.proowner,p.proacl,p.prosrc)::text,',' ORDER BY p.oid),'') FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace WHERE n.nspname='vault')))
'@
}
function Invoke-Install($Connection, [securestring]$RuntimePassword) {
    # One transaction, one attempt. All reviewed scripts are transactional PostgreSQL DDL.
    $tx = $Connection.BeginTransaction([Data.IsolationLevel]::Serializable)
    try {
        Invoke-Sql $Connection "SET LOCAL lock_timeout='10s'; SET LOCAL statement_timeout='30s'"
        Assert-That (Invoke-Scalar $Connection 'SELECT pg_try_advisory_xact_lock(726411,7)') 'Another installation session is active.'
        Assert-Empty (Get-State $Connection)
        Assert-That (-not (Invoke-Scalar $Connection "SELECT EXISTS(SELECT 1 FROM pg_roles WHERE rolname='vault_demo')")) 'Runtime role already exists; separate review required.'
        $before = Get-ManagedFingerprint $Connection
        foreach ($path in @('scripts/staging/migrations.sql','deployment/demo-database-guard.sql','deployment/runtime-role.sql')) {
            $sql = Get-Content "$script:Root/$path" -Raw
            $sql = [regex]::Replace($sql,'(?im)^\s*(?:START TRANSACTION|BEGIN|COMMIT);\s*$','')
            Invoke-Sql $Connection $sql
        }
        $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($RuntimePassword)
        try {
            # SQL literal quoting; never expand a password into scripts, argv or logs.
            $quoted = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr).Replace("'","''")
            Invoke-Sql $Connection 'SET LOCAL standard_conforming_strings = on'
            Invoke-Sql $Connection ("ALTER ROLE vault_demo PASSWORD '" + $quoted + "'")
        } finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr); $quoted = $null }
        Assert-Installed $Connection
        Assert-That ((Get-ManagedFingerprint $Connection) -ceq $before) 'Managed schema metadata changed; rolling back.'
        $tx.Commit()
    } finally { $tx.Dispose() }
}

function Assert-Installed($Connection) {
    $state = Get-State $Connection
    Assert-That ($state.old -eq 0 -and ($state.Ids -join ',') -ceq ($script:Ids -join ',')) 'Migration history is incomplete, unexpected or ambiguous.'
    Assert-That (Invoke-Scalar $Connection (Get-Content "$PSScriptRoot/verify.sql" -Raw)) 'Constraints, grants, roles or financial state failed verification.'
}
function Assert-Runtime($Connection) {
    Assert-That ((Invoke-Scalar $Connection 'SELECT current_user') -ceq 'vault_demo') 'Runtime connection authenticated as the wrong database role.'
    $tx = $Connection.BeginTransaction()
    try {
        Invoke-Sql $Connection 'SET TRANSACTION READ ONLY'
        Assert-That (Invoke-Scalar $Connection 'SELECT count(*) >= 0 FROM vault_app."Tournaments"') 'Runtime read failed.'
        # EXPLAIN (without ANALYZE) checks real authorization without executing DML.
        foreach ($sql in @('EXPLAIN UPDATE vault_app."Wallets" SET "Balance"=1', 'EXPLAIN INSERT INTO vault_app."Transactions" DEFAULT VALUES', 'EXPLAIN UPDATE vault_app."Users" SET "Role"=1')) {
            Invoke-Sql $Connection 'SAVEPOINT denied_probe'
            $denied = $false
            try { Invoke-Sql $Connection $sql }
            catch {
                $errorObject = $_.Exception
                while ($errorObject.InnerException) { $errorObject = $errorObject.InnerException }
                $denied = $script:DriverAssembly.GetType('Npgsql.PostgresException', $true).IsInstanceOfType($errorObject) -and $errorObject.SqlState -ceq '42501'
            }
            Invoke-Sql $Connection 'ROLLBACK TO SAVEPOINT denied_probe'
            Assert-That $denied 'Runtime financial/privilege operation was not denied with insufficient_privilege.'
        }
    } finally { $tx.Dispose() }
}
Export-ModuleMember -Function *
