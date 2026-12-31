<#
  Creates the key that releases are signed with for the app's self-update (ECDSA P-256).

    public key  -> Installers\update-keys\<name>.pub   commit it: it is built into the app
    private key -> GitHub Actions secret UPDATE_SIGNING_KEY   used by the release workflow only

  The private key goes from this script's memory straight into the secret: it is not written
  to a file, shown on screen or passed on a command line. A secret cannot be read back - if it
  is lost, nothing can be signed with this key any more and installed copies could not update.
  Hence:

    -ReserveKeyFile <path>  also creates a second key. Its public key is built into the app
                            too; its private key is written to <path> as a password-protected
                            file. Keep that file somewhere safe outside the repository.

    -PromoteReserve <path>  (after losing the secret) unlocks the reserve key file and puts
                            that key into the secret. Releases are signed with it from then
                            on; apps already know its public key and keep updating.

  Replacing a key takes two releases, because installed copies accept only keys they were
  built with, and a secret that was overwritten cannot be brought back:
    1. Create the new key under another -Name AND another -SecretName (the script insists), and
       ship a version that contains the new public key - still signed with the OLD key.
    2. Once that version has had time to spread, let the release workflow take the new secret:
       UPDATE_SIGNING_KEY: ${{ secrets.<the new name> }} in .github\workflows\release.yml.
  -ReplaceNow overwrites the secret in use at once: only when no installed copy has to update.
  Needs the gh CLI, signed in with permission to write the repository's secrets.

    powershell -File Installers\new-update-key.ps1 -ReserveKeyFile D:\safe\screenrecorder-update-reserve.key
    powershell -File Installers\new-update-key.ps1 -PromoteReserve D:\safe\screenrecorder-update-reserve.key
    powershell -File Installers\new-update-key.ps1 -Name 2030 -SecretName UPDATE_SIGNING_KEY_2030
#>
#Requires -Version 5
param(
  [string]$Name = (Get-Date -Format 'yyyy'),
  [string]$ReserveKeyFile,
  [string]$PromoteReserve,
  [Security.SecureString]$ReservePassword,
  [string]$SecretName = 'UPDATE_SIGNING_KEY',
  [string]$Repository = 'akon47/ScreenRecorder',
  [switch]$ReplaceNow
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security

$Magic = 'SRUK1'   # reserve key file: magic + salt(16) + iv(16) + mac(32) + ciphertext

if (-not (Get-Command gh -ErrorAction SilentlyContinue)) { throw 'The gh CLI is required.' }
$toText = { param($s) [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)) }

# The private key (PKCS#8) goes to gh through its standard input, as raw bytes (no byte-order mark).
function Send-Secret([byte[]]$private) {
  $encoded = [Text.Encoding]::ASCII.GetBytes([Convert]::ToBase64String($private))
  try {
    $info = New-Object Diagnostics.ProcessStartInfo 'gh', "secret set $SecretName --repo $Repository"
    $info.UseShellExecute = $false; $info.RedirectStandardInput = $true; $info.RedirectStandardError = $true; $info.RedirectStandardOutput = $true; $info.CreateNoWindow = $true
    $gh = [Diagnostics.Process]::Start($info)
    $gh.StandardInput.BaseStream.Write($encoded, 0, $encoded.Length); $gh.StandardInput.Close()
    $err = $gh.StandardError.ReadToEnd(); $gh.WaitForExit()
    if ($gh.ExitCode -ne 0) { throw "gh secret set $SecretName failed: $err" }
  }
  finally { [Array]::Clear($encoded, 0, $encoded.Length) }
}

# Keys for the reserve key file from its password: PBKDF2-SHA256 (200,000 rounds) -> AES-256-CBC + HMAC-SHA256.
function Get-FileKeys([string]$password, [byte[]]$salt) {
  $derive = New-Object Security.Cryptography.Rfc2898DeriveBytes($password, $salt, 200000, [Security.Cryptography.HashAlgorithmName]::SHA256)
  return @{ Enc = $derive.GetBytes(32); Mac = $derive.GetBytes(32) }
}

if ($PromoteReserve) {
  $all = [IO.File]::ReadAllBytes((Resolve-Path $PromoteReserve).Path)
  if ($all.Length -lt 101 -or [Text.Encoding]::ASCII.GetString($all, 0, 5) -ne $Magic) { throw 'This is not a reserve key file.' }
  if (-not $ReservePassword) { $ReservePassword = Read-Host 'Password of the reserve key file' -AsSecureString }
  $salt = $all[5..20]; $iv = $all[21..36]; $mac = $all[37..68]; $cipher = $all[69..($all.Length - 1)]
  $keys = Get-FileKeys (& $toText $ReservePassword) ([byte[]]$salt)
  $expected = (New-Object Security.Cryptography.HMACSHA256 (, [byte[]]$keys.Mac)).ComputeHash([byte[]]($salt + $iv + $cipher))
  if ([Convert]::ToBase64String($expected) -cne [Convert]::ToBase64String([byte[]]$mac)) { throw 'Wrong password, or the file is damaged.' }
  $aes = [Security.Cryptography.Aes]::Create(); $aes.Key = $keys.Enc; $aes.IV = [byte[]]$iv
  $private = $aes.CreateDecryptor().TransformFinalBlock([byte[]]$cipher, 0, $cipher.Length)
  try { Send-Secret $private } finally { [Array]::Clear($private, 0, $private.Length) }
  Write-Host "The reserve key is now the GitHub secret $SecretName ($Repository). Releases are signed with it from the next one on." -ForegroundColor Green
  return
}

$keysDir = Join-Path $PSScriptRoot 'update-keys'
New-Item -ItemType Directory -Force $keysDir | Out-Null
if ($Name -notmatch '^[A-Za-z0-9_-]+$') { throw 'A name may only contain letters, digits, - and _.' }
$publicFile = Join-Path $keysDir "$Name.pub"
if (Test-Path $publicFile) { throw "Already there: $publicFile  (give another -Name; an existing key is never overwritten)" }
# Apps in use know the public keys that are there, and nothing else: signing with a new key
# before they have learned it would cut them off, and the old private key would be gone.
if ((Get-ChildItem $keysDir -Filter '*.pub') -and $SecretName -eq 'UPDATE_SIGNING_KEY' -and -not $ReplaceNow) {
  throw "There is a signing key already, and installed copies trust only that one. Put the new key into another secret (-SecretName UPDATE_SIGNING_KEY_$($Name.Replace('-', '_'))) and switch over later - see 'Replacing a key' at the top of this script. Nothing was created."
}
if ($ReserveKeyFile -and (Test-Path $ReserveKeyFile)) { throw "Already there: $ReserveKeyFile" }

# Ask for the reserve key's password before anything is created: stopping at the password
# after the main key was registered would leave things half done.
if ($ReserveKeyFile -and -not $ReservePassword) {
  $ReservePassword = Read-Host 'Password for the reserve key file (8 characters or more)' -AsSecureString
  $again = Read-Host 'Once more' -AsSecureString
  if ((& $toText $ReservePassword) -cne (& $toText $again)) { throw 'The passwords differ. Nothing was created.' }
}
if ($ReserveKeyFile -and (& $toText $ReservePassword).Length -lt 8) { throw 'The password is shorter than 8 characters. Nothing was created.' }

# A new P-256 key that exists in this process only. The key name must be [NullString]::Value:
# with $null PowerShell passes an empty string and the key is persisted in this PC's key store.
function New-KeyPair {
  $params = New-Object Security.Cryptography.CngKeyCreationParameters
  $params.ExportPolicy = [Security.Cryptography.CngExportPolicies]::AllowPlaintextExport
  $key = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, [NullString]::Value, $params)
  if (-not $key.IsEphemeral) { $key.Delete(); throw 'The key was about to be persisted in the key store - stopping.' }
  try {
    $blob = $key.Export([Security.Cryptography.CngKeyBlobFormat]::EccPublicBlob)   # 'ECS1' + length + X + Y
    # SubjectPublicKeyInfo for P-256: a fixed 26-byte header, 0x04, X, Y
    $spki = [byte[]](0x30,0x59,0x30,0x13,0x06,0x07,0x2A,0x86,0x48,0xCE,0x3D,0x02,0x01,0x06,0x08,0x2A,0x86,0x48,0xCE,0x3D,0x03,0x01,0x07,0x03,0x42,0x00,0x04) + $blob[8..71]
    return @{ Public = [byte[]]$spki; Private = $key.Export([Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob) }
  }
  finally { $key.Dispose() }
}
function Write-PublicKey([byte[]]$spki, [string]$path, [string]$note) {
  $print = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($spki)).Replace('-', '').Substring(0, 16).ToLowerInvariant()
  $lines = @("# Screen Recorder update signing key (ECDSA P-256, SubjectPublicKeyInfo, Base64)", "# $note  created $(Get-Date -Format 'yyyy-MM-dd')  fingerprint $print", [Convert]::ToBase64String($spki))
  [IO.File]::WriteAllLines($path, $lines, (New-Object Text.UTF8Encoding $false))
  return $print
}

$main = New-KeyPair
try {
  Send-Secret $main.Private
  $print = Write-PublicKey $main.Public $publicFile 'primary (private key: GitHub Actions secret)'
  Write-Host "Public key:  $publicFile  (fingerprint $print)" -ForegroundColor Green
  Write-Host "Private key: registered as the GitHub secret $SecretName ($Repository). Nothing of it stays on this PC." -ForegroundColor Green
}
finally { [Array]::Clear($main.Private, 0, $main.Private.Length) }

if ($ReserveKeyFile) {
  $reserve = New-KeyPair
  try {
    $salt = New-Object byte[] 16; $iv = New-Object byte[] 16
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create(); $rng.GetBytes($salt); $rng.GetBytes($iv)
    $keys = Get-FileKeys (& $toText $ReservePassword) $salt
    $aes = [Security.Cryptography.Aes]::Create(); $aes.Key = $keys.Enc; $aes.IV = $iv
    $cipher = $aes.CreateEncryptor().TransformFinalBlock($reserve.Private, 0, $reserve.Private.Length)
    $mac = (New-Object Security.Cryptography.HMACSHA256 (, [byte[]]$keys.Mac)).ComputeHash([byte[]]($salt + $iv + $cipher))
    [IO.File]::WriteAllBytes($ReserveKeyFile, [byte[]]([Text.Encoding]::ASCII.GetBytes($Magic) + $salt + $iv + $mac + $cipher))
    $reservePublic = Join-Path $keysDir "$Name-reserve.pub"
    $print = Write-PublicKey $reserve.Public $reservePublic 'reserve (private key: offline, password-protected file)'
    Write-Host "Reserve public key:  $reservePublic  (fingerprint $print)" -ForegroundColor Green
    Write-Host "Reserve private key: $ReserveKeyFile  (password-protected - keep it outside the repository, and the password somewhere else)" -ForegroundColor Yellow
  }
  finally { [Array]::Clear($reserve.Private, 0, $reserve.Private.Length) }
}
Write-Host ''
Write-Host 'Next: commit the public key file(s). Apps built from that commit on accept updates signed with this key - and only those.'
