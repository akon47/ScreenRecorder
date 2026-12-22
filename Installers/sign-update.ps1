<#
  Signs a release for the app's self-update. Called by the release workflow.

    update.json      {"app","version","file","size","sha256"} - what the app trusts about the
                     installer once the signature checks out (Services\Update\UpdateVerifier.cs)
    update.json.sig  ECDSA P-256 / SHA-256 signature over the bytes of update.json
                     (r and s side by side, 64 bytes, as Base64)

  The private key comes from an environment variable only (UPDATE_SIGNING_KEY: PKCS#8, Base64)
  - never from a file or the command line, and it is never printed.
  After signing, the signature is checked against the public keys the app is built with
  (Installers\update-keys\*.pub). If it matches none of them the script fails: a release signed
  with a key the app does not know could not be installed by anybody.

    powershell -File Installers\sign-update.ps1 -Installer dist\ScreenRecorder_Setup_v3.3.0.exe -Version 3.3.0
#>
#Requires -Version 5
param(
  [Parameter(Mandatory)][string]$Installer,
  [Parameter(Mandatory)][string]$Version,
  [string]$OutDir,
  [string]$KeyVariable = 'UPDATE_SIGNING_KEY',
  [string]$KeysDir = (Join-Path $PSScriptRoot 'update-keys'),
  [string]$AppId = 'kimhwan.ScreenRecorder'
)
$ErrorActionPreference = 'Stop'

$file = Get-Item $Installer
if (-not $OutDir) { $OutDir = $file.DirectoryName }
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "The version must look like X.Y.Z: $Version" }

$encoded = [Environment]::GetEnvironmentVariable($KeyVariable)
if ([string]::IsNullOrWhiteSpace($encoded)) { throw "No signing key (environment variable $KeyVariable)." }

$sha = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash([IO.File]::ReadAllBytes($file.FullName))).Replace('-', '').ToLowerInvariant()

# Written by hand: these bytes are what gets signed. None of the values can hold a quote or a
# backslash (an id, a version, a file name of a fixed shape, a number, hex digits).
if ($file.Name -notmatch '^[A-Za-z0-9._-]+$' -or $AppId -notmatch '^[A-Za-z0-9._-]+$') { throw 'Unexpected characters in the file name or the app id.' }
$json = '{"app":"' + $AppId + '","version":"' + $Version + '","file":"' + $file.Name + '","size":' + $file.Length + ',"sha256":"' + $sha + '"}'
$bytes = [Text.Encoding]::UTF8.GetBytes($json)

# A secret pasted with a byte-order mark or a line break around it still has to work.
$stray = [char[]]@([char]0xFEFF, ' ', "`r", "`n")
$private = [Convert]::FromBase64String($encoded.Trim($stray))
try {
  $key = [Security.Cryptography.CngKey]::Import($private, [Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob)
  $signer = New-Object Security.Cryptography.ECDsaCng $key
  $signer.HashAlgorithm = [Security.Cryptography.CngAlgorithm]::Sha256
  $signature = $signer.SignData($bytes)
}
finally {
  [Array]::Clear($private, 0, $private.Length)
  if ($signer) { $signer.Dispose() }
  if ($key) { $key.Dispose() }
}

# Check against the keys the app knows. A public-key file is a SubjectPublicKeyInfo in Base64;
# for P-256 its last 64 bytes are X and Y.
function Test-Signature([byte[]]$data, [byte[]]$sig, [string]$publicKeyFile) {
  $text = (Get-Content $publicKeyFile | Where-Object { $_.Trim() -and $_.Trim()[0] -ne '#' -and $_.Trim()[0] -ne '-' }) -join ''
  $spki = [Convert]::FromBase64String($text)
  if ($spki.Length -ne 91) { throw "Not a P-256 public key: $publicKeyFile" }
  $blob = New-Object byte[] 72
  [BitConverter]::GetBytes([uint32]0x31534345).CopyTo($blob, 0)   # 'ECS1'
  [BitConverter]::GetBytes([uint32]32).CopyTo($blob, 4)
  [Array]::Copy($spki, 27, $blob, 8, 64)
  $public = [Security.Cryptography.CngKey]::Import($blob, [Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)
  $verifier = New-Object Security.Cryptography.ECDsaCng $public
  $verifier.HashAlgorithm = [Security.Cryptography.CngAlgorithm]::Sha256
  try { return $verifier.VerifyData($data, $sig) } finally { $verifier.Dispose(); $public.Dispose() }
}
$keys = @(Get-ChildItem $KeysDir -Filter *.pub -ErrorAction SilentlyContinue)
if (-not $keys) { throw "No public key to build into the app: $KeysDir\*.pub" }
$matched = $keys | Where-Object { Test-Signature $bytes $signature $_.FullName } | Select-Object -First 1
if (-not $matched) { throw "The signature matches none of the app's public keys ($($keys.Name -join ', ')): nobody could install this release." }

New-Item -ItemType Directory -Force $OutDir | Out-Null
[IO.File]::WriteAllBytes((Join-Path $OutDir 'update.json'), $bytes)
[IO.File]::WriteAllText((Join-Path $OutDir 'update.json.sig'), [Convert]::ToBase64String($signature), (New-Object Text.ASCIIEncoding))
Write-Host "update.json      $json"
Write-Host "update.json.sig  verified with $($matched.Name)" -ForegroundColor Green
