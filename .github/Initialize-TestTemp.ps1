# Give the isolated smoke profiles a private, inheritable ACL. On the hosted
# Windows Server image, ReplaceFile in the default TEMP can turn inherited
# rules into additional explicit grants. Keep the product's exact ACL check.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -cne 'true' -or !$env:GITHUB_ENV) { throw 'GitHub Actions only.' }
$directory = [IO.Directory]::CreateTempSubdirectory('uc-')
$acl = Get-Acl -LiteralPath $directory.FullName
$acl.SetAccessRuleProtection($true, $false)
$owner = [Security.Principal.WindowsIdentity]::GetCurrent().User
$acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
    $owner, 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
Set-Acl -LiteralPath $directory.FullName -AclObject $acl
$actual = Get-Acl -LiteralPath $directory.FullName
$rules = $actual.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
if (!$actual.AreAccessRulesProtected -or $rules.Count -ne 1 -or $rules[0].IdentityReference -ne $owner) {
    throw 'Test directory permissions could not be verified.'
}
"TEMP=$($directory.FullName)", "TMP=$($directory.FullName)" | Out-File $env:GITHUB_ENV -Encoding utf8 -Append
