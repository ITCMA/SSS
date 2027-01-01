<#
.SYNOPSIS
  Signs and verifies SSS-owned artifacts in an extracted release staging folder before creating the ZIP.
.DESCRIPTION
  Run on Windows with SignTool from the Windows SDK and a code signing certificate in the current user's
  certificate store. The certificate's private key stays in the signing provider. Choose an RFC 3161
  timestamp service. Sign a fresh staging copy, then create the ZIP, checksum and provenance in that order.
#>
[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [Parameter(Mandatory = $true)][string]$PackageFolder,
    [Parameter(Mandatory = $true)][ValidatePattern('^[0-9A-Fa-f]{40}$')][string]$Thumbprint,
    [Parameter(Mandatory = $true)][uri]$TimestampUrl,
    [string]$SignTool = 'signtool.exe'
)

$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'SignTool requires Windows.' }
if (-not $TimestampUrl.IsAbsoluteUri -or $TimestampUrl.Scheme -ne 'https' -or $TimestampUrl.UserInfo) {
    throw 'Specify an HTTPS RFC 3161 timestamp service.'
}
$root = Get-Item -LiteralPath $PackageFolder
$app = Join-Path $root.FullName 'app'
$files = @(Join-Path $app 'Sss.Web.exe'; Join-Path $app 'Sss.Web.dll')
$files += @(Get-ChildItem -LiteralPath $root.FullName -File -Filter '*.ps1' | ForEach-Object FullName)
$files += @(Get-ChildItem -LiteralPath (Join-Path $app 'Citrix') -File -Filter '*.ps1' | ForEach-Object FullName)
if ($files.Count -le 2) { throw 'Expected an extracted SSS release with its PowerShell scripts.' }
foreach ($file in $files) {
    $artifact = Get-Item -LiteralPath $file
    if ($artifact.PSIsContainer -or ($artifact.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Unexpected signing input: $file"
    }
}

if ($PSCmdlet.ShouldProcess($root.FullName, 'Sign SSS artifacts and verify timestamped signatures')) {
    $tool = (Get-Command $SignTool -CommandType Application).Source
    $certificate = Get-Item -LiteralPath "Cert:\CurrentUser\My\$Thumbprint"
    $usage = $certificate.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' }
    $uses = @($usage.EnhancedKeyUsages | ForEach-Object Value)
    if (-not $certificate.HasPrivateKey -or $uses -notcontains '1.3.6.1.5.5.7.3.3') {
        throw 'The selected certificate needs a private key and the Code Signing usage.'
    }
    foreach ($file in $files) {
        & $tool sign /sha1 $Thumbprint /fd SHA256 /tr $TimestampUrl.AbsoluteUri /td SHA256 $file
        if ($LASTEXITCODE -ne 0) { throw "Signing failed: $file" }
        & $tool verify /pa /tw $file
        if ($LASTEXITCODE -ne 0) { throw "Signature verification failed: $file" }
        $signature = Get-AuthenticodeSignature -LiteralPath $file
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Thumbprint -ne $Thumbprint -or -not $signature.TimeStamperCertificate) {
            throw "Expected a valid signature from the selected certificate and a trusted timestamp: $file"
        }
    }
}
