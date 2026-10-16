#requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('setup','preflight','apply','verify','clear-credentials')][string]$Action)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Import-Module "$PSScriptRoot/Staging.psm1" -Force -DisableNameChecking
$phase = 'local configuration'
$ownerConnection = $null; $runtimeConnection = $null; $readTransaction = $null
try {
    Assert-That $IsWindows 'Use Windows PowerShell 7.4 or newer; DPAPI is Windows-only.'
    $private = [IO.Path]::GetFullPath((Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'VAULT/staging'))
    $root = (Resolve-Path "$PSScriptRoot/../..").Path
    Assert-That (-not ([IO.Path]::GetFullPath($private) + [IO.Path]::DirectorySeparatorChar).StartsWith($root + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) 'Private storage must be outside the checkout.'
    # Refuse redirected private storage, including junctions in parent directories.
    $cursor = $private
    while ($cursor) {
        if (Test-Path -LiteralPath $cursor) {
            Assert-That (-not ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) 'Private storage cannot use junctions or symlinks.'
        }
        $cursor = Split-Path -Parent $cursor
    }
    foreach ($name in @('owner.xml','runtime.xml','config.json','ca.pem')) {
        $path = Join-Path $private $name
        if (Test-Path -LiteralPath $path) {
            Assert-That (-not ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) 'Private files cannot be symlinks.'
        }
    }
    if ($Action -eq 'clear-credentials') {
        foreach ($name in @('owner.xml','runtime.xml','config.json','ca.pem')) {
            $path = Join-Path $private $name
            if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
        }
        Write-Output 'PASS local credentials and assistant certificate/configuration removed. Server passwords are unchanged.'
        exit 0
    }
    if ($Action -eq 'setup') {
        $approved = Read-Host 'Full reviewed main commit SHA (40 characters)'
        Assert-Checkout $approved
        $config = @{
            ApprovedCommit = $approved
            Project = (Read-Host 'Exact staging project reference from Supabase Connect')
            Host = (Read-Host 'Exact session pooler hostname from Connect')
            Port = 5432; Database = 'postgres'
        }
        $config.Owner = "postgres.$($config.Project)"; $config.Runtime = "vault_demo.$($config.Project)"
        Assert-Target $config
        Assert-That ((Read-Host "Retype target $($config.Project) $($config.Host):5432/postgres") -ceq "$($config.Project) $($config.Host):5432/postgres") 'Target confirmation did not match.'
        $source = (Resolve-Path -LiteralPath (Read-Host 'Full path to reviewed Supabase CA PEM outside the checkout')).Path
        Assert-That (-not $source.StartsWith($root + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) 'Keep certificates outside the checkout.'
        # Validate before changing an existing setup.
        $config.Certificate = $source; $config.CertificateHash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
        Assert-Certificate $config
        $owner = [pscredential]::new($config.Owner,(Read-Host 'Migration-owner password (local use only)' -AsSecureString))
        $runtime = [pscredential]::new($config.Runtime,(Read-Host 'Distinct runtime password (will be set during apply)' -AsSecureString))
        Assert-That ($owner.Password.Length -gt 0 -and $runtime.Password.Length -ge 20) 'Owner password is required; runtime password needs at least 20 characters.'
        Assert-That ($owner.GetNetworkCredential().Password -cne $runtime.GetNetworkCredential().Password) 'Owner and runtime passwords must differ.'
        Save-LocalSetup $config $owner $runtime $private
        Write-Output 'PASS setup saved privately with Windows DPAPI. No database connection was made.'
        exit 0
    }
    $config = Get-Content -LiteralPath "$private/config.json" -Raw | ConvertFrom-Json
    $phase = 'approved checkout, target and certificate'
    Assert-Checkout $config.ApprovedCommit
    Assert-Target $config; Assert-Certificate $config; Initialize-Driver
    $owner = Import-Clixml -LiteralPath "$private/owner.xml"
    $runtime = Import-Clixml -LiteralPath "$private/runtime.xml"
    Assert-That ($owner.UserName -ceq $config.Owner -and $runtime.UserName -ceq $config.Runtime) 'Stored identities differ from configuration.'
    Write-Output "PASS approved checkout; project=$($config.Project); endpoint=$($config.Host):5432/postgres; VerifyFull"
    $phase = 'owner TLS authentication'
    $ownerConnection = New-Connection $config $owner.UserName $owner.Password
    Assert-That ((Invoke-Scalar $ownerConnection 'SELECT current_user') -ceq 'postgres') 'Unexpected authenticated migration owner.'
    Assert-That ((Invoke-Scalar $ownerConnection 'SELECT current_database()') -ceq $config.Database) 'Unexpected database.'
    Write-Output 'PASS authenticated owner connection with certificate and hostname verification'
    $phase = 'fresh read-only database state'
    $readTransaction = $ownerConnection.BeginTransaction([Data.IsolationLevel]::RepeatableRead)
    Invoke-Sql $ownerConnection 'SET TRANSACTION READ ONLY'
    $state = Get-State $ownerConnection
    Write-Migrations $state
    if ($Action -eq 'verify') {
        Assert-Installed $ownerConnection
    } else {
        Assert-Empty $state
        Assert-That (-not (Invoke-Scalar $ownerConnection "SELECT EXISTS(SELECT 1 FROM pg_roles WHERE rolname='vault_demo')")) 'Runtime role already exists; separate review required.'
    }
    $readTransaction.Dispose(); $readTransaction = $null
    if ($Action -eq 'preflight') {
        Write-Output 'PASS empty application state; three migrations pending; approved SQL present. apply requires a separate action and typed target confirmation.'
        exit 0
    }
    if ($Action -eq 'apply') {
        $expected = "INSTALL STAGING $($config.Project)"
        Assert-That ((Read-Host "Type exactly: $expected") -ceq $expected) 'Installation was not authorized.'
        # Recheck local files after the prompt; database is checked under the write transaction.
        $phase = 'immediate installation revalidation'
        Assert-Checkout $config.ApprovedCommit; Assert-Certificate $config
        $phase = 'installation/commit (outcome may be uncertain)'
        Invoke-Install $ownerConnection $runtime.Password
        Write-Output 'PASS transaction committed; migrations, demo guards and runtime role installed'
    }
    $phase = 'post-install read-only verification'
    $readTransaction = $ownerConnection.BeginTransaction([Data.IsolationLevel]::RepeatableRead)
    Invoke-Sql $ownerConnection 'SET TRANSACTION READ ONLY'
    Assert-Installed $ownerConnection
    $readTransaction.Dispose(); $readTransaction = $null
    $phase = 'runtime TLS authentication and denied-operation checks'
    $runtimeConnection = New-Connection $config $runtime.UserName $runtime.Password
    Assert-Runtime $runtimeConnection
    Write-Output 'PASS all three migrations; validated zero-money constraints; restricted effective grants; runtime TLS/read access; denied financial and role operations'
} catch {
    # Never print $_, Exception, ErrorRecord, SQL, connection strings or provider details.
    Write-Output "FAIL $phase. Details suppressed to protect credentials."
    Write-Output 'STOP. No writes are retried. After any apply failure, run verify and preflight to inspect current metadata. A connection/commit failure can have an uncertain outcome. Existing/partial schema or role requires a separate reviewed recovery plan; do not reset, drop, replay migrations or remove history.'
    exit 1
} finally {
    # Disposal errors after connection loss must never bypass report redaction.
    foreach ($resource in @($readTransaction,$runtimeConnection,$ownerConnection)) {
        if ($resource) { try { $resource.Dispose() } catch { } }
    }
    $owner = $null; $runtime = $null
}
