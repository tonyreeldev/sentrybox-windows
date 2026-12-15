# Publica SentryBox (autocontenido, win-x64), lo firma y compila el instalador (firmado) en dist\.
# Uso: pwsh -NoProfile scripts/build-installer.ps1 [-Iscc <ruta a ISCC.exe>] [-NoSign] [-CreateCert]
# Inno Setup: instalado (winget install JRSoftware.InnoSetup) o portátil (paquete NuGet Tools.InnoSetup).
#
# Firma: certificado propio de firma de código «SentryBox Dev (Tony Reel)», solo en el almacén del usuario de ESTE
# PC (Cert:\CurrentUser\My, clave no exportable). Nunca en OneDrive ni en el repo. El actualizador solo instala
# versiones firmadas con el mismo certificado que la app instalada: publicar siempre desde este PC.
# -CreateCert lo crea si no existe (una sola vez). -NoSign compila sin firmar (esa copia no se actualiza sola).
param([string]$Iscc, [switch]$NoSign, [switch]$CreateCert)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Iscc) {
    $Iscc = @(
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Iscc -or -not (Test-Path $Iscc)) { throw "No se encontró ISCC.exe (Inno Setup 6). Pásalo con -Iscc." }

$csproj = Join-Path $root 'src\SentryBox.App\SentryBox.App.csproj'
$version = ([xml](Get-Content $csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$out = Join-Path $root 'publish\win-x64'
if (Test-Path $out) { Remove-Item $out -Recurse -Force }

$subject = 'CN=SentryBox Dev (Tony Reel)'
$cert = $null
if (-not $NoSign) {
    $cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert | Where-Object { $_.Subject -eq $subject -and $_.NotAfter -gt (Get-Date) } |
        Sort-Object NotAfter -Descending | Select-Object -First 1
    if (-not $cert -and $CreateCert) {
        $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -CertStoreLocation Cert:\CurrentUser\My `
            -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(10)
        Write-Host "Certificado creado: $($cert.Thumbprint) (vence $($cert.NotAfter.ToString('yyyy-MM-dd')))"
    }
    if (-not $cert) { throw "No está el certificado '$subject' en Cert:\CurrentUser\My. Créalo con -CreateCert (solo en el PC de publicación) o usa -NoSign." }
}

function Sign-File([string]$path) {
    if (-not $cert) { return }
    $r = Set-AuthenticodeSignature -FilePath $path -Certificate $cert -HashAlgorithm SHA256
    # Autofirmado: el estado es «UnknownError» (raíz no confiable) aunque la firma quedó puesta; se comprueba la huella.
    $check = Get-AuthenticodeSignature -FilePath $path
    if (-not $check.SignerCertificate -or $check.SignerCertificate.Thumbprint -ne $cert.Thumbprint) { throw "No se pudo firmar $path ($($r.StatusMessage))" }
    Write-Host "Firmado: $(Split-Path -Leaf $path)"
}

dotnet publish $csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o $out
if ($LASTEXITCODE) { throw "dotnet publish falló" }
Sign-File (Join-Path $out 'SentryBox.exe')

& $Iscc "/DAppVersion=$version" "/DSourceDir=$out" (Join-Path $root 'installer\SentryBox.iss')
if ($LASTEXITCODE) { throw "ISCC falló" }
$setup = Join-Path $root "dist\SentryBox-$version-setup-x64.exe"
Sign-File $setup
Get-ChildItem (Join-Path $root 'dist') -Filter "SentryBox-$version-*.exe"
