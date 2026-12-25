param([string]$CertificateThumbprint)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out = Join-Path $PSScriptRoot '..\Update.exe'
$launcher = Join-Path $PSScriptRoot '..\Start_Server.exe'
$certificate = $null
if ($CertificateThumbprint) {
    $certificate = @(Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert; Get-ChildItem Cert:\LocalMachine\My -CodeSigningCert) |
        Where-Object { $_.Thumbprint -eq $CertificateThumbprint -and $_.HasPrivateKey } | Select-Object -First 1
    if (-not $certificate) { throw 'Code-signing certificate with private key was not found.' }
}
function Sign-Tool($file) {
    if ($certificate) {
        $signature = Set-AuthenticodeSignature -FilePath $file -Certificate $certificate -HashAlgorithm SHA256 -TimestampServer 'http://timestamp.digicert.com'
        if ($signature.Status -ne 'Valid') { throw ('Signature verification failed: ' + $signature.StatusMessage) }
    }
}
& $compiler /nologo /target:winexe /optimize+ /platform:anycpu /reference:System.Windows.Forms.dll "/out:$launcher" (Join-Path $PSScriptRoot 'StartServer.cs')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Sign-Tool $launcher
& $compiler /nologo /target:winexe /optimize+ /platform:anycpu /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll "/resource:$launcher,RF455.StartServer.exe" "/out:$out" (Join-Path $PSScriptRoot 'Program.cs') (Join-Path $PSScriptRoot 'Incremental.cs') (Join-Path $PSScriptRoot 'Startup.cs') (Join-Path $PSScriptRoot 'Transfer.cs')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Sign-Tool $out
