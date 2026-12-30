# Test the real installer command contract without running the menu or touching any installation.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tokens = $null
$parseErrors = $null
$tree = [Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $root 'installer.ps1'), [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count) { throw ($parseErrors -join [Environment]::NewLine) }
$commandCheck = $tree.Find({
    param($node)
    $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Assert-PackageCommands'
}, $false).Body.GetScriptBlock()
[xml]$manifest = Get-Content -LiteralPath (Join-Path $root 'bundle\UNCAD.bundle\PackageContents.xml') -Encoding UTF8 -Raw
$all = @($manifest.ApplicationPackage.Components.ComponentEntry |
    Where-Object { $_.ModuleName -match '(^|[\\/])UNCAD\.dll$' } |
    ForEach-Object { $_.Commands.Command } | ForEach-Object { [string]$_.Global })
if ($all -notcontains 'XSEARCH') { throw 'Missing XSEARCH in current manifest.' }
if ($all -notcontains 'XWORK') { throw 'Missing XWORK in current manifest.' }
if ($all -notcontains 'XAI') { throw 'Missing XAI in current manifest.' }
$beforeAi = @($all | Where-Object { $_ -ne 'XAI' })
$beforeReview = @($all | Where-Object { $_ -notin 'XTRACE','XDIFF','XCHECK' })
$beforeWork = @($beforeReview | Where-Object { $_ -ne 'XWORK' })
$previous = @($beforeWork | Where-Object { $_ -ne 'XSEARCH' })

function Assert-RejectedManifest {
    param([string[]]$Commands, [string]$Version, [bool]$Installed, [string]$Detail)
    try { & $commandCheck -DeclaredCommands $Commands -AppVersion $Version -ExistingInstallation:$Installed }
    catch {
        if ($_.Exception.Message.Contains($Detail)) { return }
        throw
    }
    throw "Accepted invalid manifest $Version (installed=$Installed), expected $Detail"
}

& $commandCheck -DeclaredCommands $all -AppVersion $manifest.ApplicationPackage.AppVersion
& $commandCheck -DeclaredCommands $beforeAi -AppVersion '4.0.8.1' -ExistingInstallation
Assert-RejectedManifest $beforeAi '4.0.8.1' $false 'missing: XAI'
Assert-RejectedManifest $beforeAi '4.0.9' $true 'missing: XAI'
foreach ($command in 'XTRACE','XDIFF','XCHECK') {
    if ($all -notcontains $command) { throw "Missing $command in current manifest." }
    $partial = @($all | Where-Object { $_ -ne $command })
    Assert-RejectedManifest $partial '4.0.0.0' $true "missing: $command"
    Assert-RejectedManifest $partial '3.10.4-dev' $false "missing: $command"
}
& $commandCheck -DeclaredCommands $beforeReview -AppVersion '3.10.4-dev' -ExistingInstallation
foreach ($version in '3.10.0.0', '3.10.1-dev', '3.10.1.1') {
    & $commandCheck -DeclaredCommands $previous -AppVersion $version -ExistingInstallation
    Assert-RejectedManifest $previous $version $false 'missing: XSEARCH'
}
foreach ($version in '3.10.2', '3.10.2-dev', '3.10.2.0', '3.11.0.0', 'invalid') {
    Assert-RejectedManifest $previous $version $true 'missing: XSEARCH'
}
foreach ($version in '3.10.2.1', '3.10.3.0') {
    & $commandCheck -DeclaredCommands $beforeWork -AppVersion $version -ExistingInstallation
    Assert-RejectedManifest $beforeWork $version $false 'missing: XWORK'
}
foreach ($version in '3.10.4-dev', '3.10.4.0', '3.11.0.0', 'invalid') {
    Assert-RejectedManifest $beforeWork $version $true 'missing: XWORK'
}
Assert-RejectedManifest $previous '3.10.2.0' $false 'missing: XSEARCH'
Assert-RejectedManifest @($previous | Where-Object { $_ -ne 'XSTS' }) '3.10.1.1' $true 'missing: XSTS'
Assert-RejectedManifest ($all + 'XSEARCH') '3.10.2.0' $false 'duplicate public commands'
Assert-RejectedManifest ($all + 'UNSUPPORTED') '3.10.2.0' $false 'unsupported public commands'

# A healthy old installation is still different from the package being verified.
# Exercise Verify-Bundle without reading a real installation or any user profile.
& {
    $verify = $tree.Find({
        param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Verify-Bundle'
    }, $false).Body.GetScriptBlock()
    $SourceBundle = 'package'
    $UserBundle = 'user'
    $MachineBundle = 'machine'
    function Get-PackageInfo {
        param([string]$BundlePath, [switch]$ExistingInstallation)
        if ($BundlePath -eq $SourceBundle -and !$ExistingInstallation) {
            return [pscustomobject]@{ FileVersion = '3.10.2.0' }
        }
        if ($BundlePath -in @($UserBundle, $MachineBundle) -and $ExistingInstallation) {
            return [pscustomobject]@{ FileVersion = '3.10.0.0' }
        }
        throw "Wrong validation mode for $BundlePath"
    }
    foreach ($scope in 'User', 'Machine') {
        try { & $verify -Scope $scope }
        catch {
            if ($_.Exception.Message -eq 'Installed version 3.10.0.0 differs from package version 3.10.2.0.') { continue }
            throw
        }
        throw "Accepted mismatched $scope version"
    }
}
Write-Host 'Installer command validation passed for current packages, upgrades and rollback.'
