$ErrorActionPreference = "Stop"

$ProjectRoot = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$ExePath = Join-Path $ProjectRoot "bin\DesktopPinWidget.exe"
$CerPath = Join-Path $ProjectRoot "assets\晓无.cer"

if (!(Test-Path $ExePath)) {
    throw "Executable not found: $ExePath"
}

$cert = Get-ChildItem "Cert:\CurrentUser\My" -CodeSigningCert -ErrorAction SilentlyContinue |
    Where-Object { $_.Subject -eq "CN=晓无" } |
    Sort-Object NotAfter -Descending |
    Select-Object -First 1

if (-not $cert) {
    Write-Host "Creating self-signed code signing certificate (CN=晓无)..." -ForegroundColor Cyan
    $cert = New-SelfSignedCertificate `
        -Type CodeSigningCert `
        -Subject "CN=晓无" `
        -FriendlyName "晓无 本地代码签名证书" `
        -KeyAlgorithm RSA `
        -KeyLength 2048 `
        -HashAlgorithm SHA256 `
        -NotAfter (Get-Date).AddYears(10) `
        -CertStoreLocation "Cert:\CurrentUser\My"
}

Export-Certificate -Cert $cert -FilePath $CerPath -Force | Out-Null

Write-Host "Signing $ExePath ..." -ForegroundColor Cyan
$sig = Set-AuthenticodeSignature -FilePath $ExePath -Certificate $cert -HashAlgorithm SHA256
Write-Host ("Signer: " + $sig.SignerCertificate.Subject) -ForegroundColor Green
Write-Host ("Thumbprint: " + $sig.SignerCertificate.Thumbprint) -ForegroundColor Green
Write-Host ("Status: " + $sig.Status + " (" + $sig.StatusMessage + ")") -ForegroundColor Yellow
Write-Host ("Public cert exported: " + $CerPath) -ForegroundColor Green
