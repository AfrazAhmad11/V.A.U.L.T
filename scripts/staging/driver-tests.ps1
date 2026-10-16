#requires -Version 7.4
# Offline provenance regression tests; no operator configuration or database.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot/Staging.psm1" -DisableNameChecking
function Expect-Failure([scriptblock]$Body) {
    $failed = $false
    try { & $Body } catch { $failed = $true }
    Assert-That $failed 'Expected provenance rejection.'
}
Initialize-Driver
$module = Get-Module Staging
$bin = & $module { $script:DriverContext; } # context must use verified in-memory images
Assert-That ($bin.Name -ceq 'VaultStagingDriver') 'Driver is not isolated.'
$temp = Join-Path ([IO.Path]::GetTempPath()) ('vault-driver-tests-'+[guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory $temp)
try {
    $images = & $module {
        $identity = @('Driver.csproj','packages.lock.json','approved-dlls.json') | ForEach-Object { Get-SqlHash "$PSScriptRoot/driver/$_" }
        $key = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($identity -join ':')))
        Get-DriverBytes (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) "VAULT/driver/$key")
    }
    foreach ($name in $images.Keys) { [IO.File]::WriteAllBytes("$temp/$name.dll",$images[$name]) }
    [void](Get-DriverBytes $temp)
    Write-Output 'PASS approved isolated output matches checkout hashes'
    foreach ($name in $images.Keys) {
        $path = "$temp/$name.dll"
        $stamp = (Get-Item $path).LastWriteTimeUtc
        $changed = $images[$name].Clone(); $changed[0] = $changed[0] -bxor 1
        [IO.File]::WriteAllBytes($path,$changed)
        (Get-Item $path).LastWriteTimeUtc = $stamp
        Expect-Failure { Get-DriverBytes $temp }
        [IO.File]::WriteAllBytes($path,$images[$name])
        Remove-Item -LiteralPath $path
        Expect-Failure { Get-DriverBytes $temp }
        [IO.File]::WriteAllBytes($path,$images[$name])
    }
    Write-Output 'PASS modified, stale and missing DLLs rejected for all package dependencies (timestamps preserved)'
    [IO.File]::WriteAllBytes("$temp/Npgsql.dll",$images['Microsoft.Extensions.Logging.Abstractions'])
    Expect-Failure { Get-DriverBytes $temp }
    [IO.File]::WriteAllBytes("$temp/Npgsql.dll",$images['Npgsql'])
    Write-Output 'PASS valid assembly substituted for approved Npgsql rejected'
    & $module { function script:Build-Driver { throw 'Unexpected rebuild of verified cache.' } }
    Initialize-Driver
    Write-Output 'PASS verified cache reused without rebuilding'
    # Loading reads only the three verified byte images, never arbitrary adjacent DLLs.
    [IO.File]::WriteAllText("$temp/rogue.dll",'unapproved')
    Assert-That ((Get-DriverBytes $temp).Count -eq 3) 'Unexpected driver dependency accepted.'
    Write-Output 'PASS unapproved adjacent assembly excluded'
    $child = Join-Path $temp 'preloaded.ps1'
    @'
param($ModulePath,$Dll)
$ErrorActionPreference='Stop'
[void][Reflection.Assembly]::LoadFrom($Dll)
Import-Module $ModulePath -DisableNameChecking
try { Initialize-Driver } catch {
    if ($_.Exception.Message -like '*already loaded outside*') { exit 0 }
    throw
}
exit 1
'@ | Set-Content $child
    & pwsh -NoProfile -File $child "$PSScriptRoot/Staging.psm1" "$temp/Npgsql.dll"
    Assert-That ($LASTEXITCODE -eq 0) 'Preloaded unverified driver was accepted.'
    Write-Output 'PASS preloaded driver outside verified context rejected in fresh process'
} finally {
    Assert-That ([IO.Path]::GetFullPath($temp).StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()),[StringComparison]::OrdinalIgnoreCase)) 'Invalid test cleanup path.'
    Remove-Item -LiteralPath $temp -Recurse -Force
}
