<#
.SYNOPSIS
  Builds testdata/feather-test.apk from testdata/sample-src using only the
  local Android SDK build-tools (aapt2, d8, zipalign, apksigner) and the JDK.
  No Gradle, no Android Studio, no downloads. Idempotent: the work directory
  under %TEMP% is recreated on every run and the debug keystore is reused.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# --- Paths -----------------------------------------------------------------
$repoRoot = Split-Path -Parent $PSScriptRoot
$srcDir   = Join-Path $repoRoot 'testdata\sample-src'
$outputApk = Join-Path $repoRoot 'testdata\feather-test.apk'

$sdkRoot  = Join-Path $env:LOCALAPPDATA 'Android\Sdk'
$buildTools = Join-Path $sdkRoot 'build-tools\34.0.0'
$androidJar = Join-Path $sdkRoot 'platforms\android-34\android.jar'
$aapt2    = Join-Path $buildTools 'aapt2.exe'
$d8       = Join-Path $buildTools 'd8.bat'
$zipalign = Join-Path $buildTools 'zipalign.exe'
$apksigner = Join-Path $buildTools 'apksigner.bat'

$workDir  = Join-Path $env:TEMP 'feather-test-apk-build'
$keystore = Join-Path $env:TEMP 'feather-test-debug.keystore'

# --- Helpers ---------------------------------------------------------------
# Run a native tool and fail loudly on a non-zero exit code.
function Invoke-Tool {
    param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string[]]$Arguments)
    & $Exe @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Exe failed with exit code $LASTEXITCODE" }
}

foreach ($p in @($aapt2, $d8, $zipalign, $apksigner, $androidJar)) {
    if (-not (Test-Path -LiteralPath $p)) { throw "Required SDK file not found: $p" }
}
foreach ($c in @('javac', 'keytool', 'jar')) {
    if (-not (Get-Command $c -ErrorAction SilentlyContinue)) { throw "Required JDK tool not found on PATH: $c" }
}

# --- Clean work directory (idempotent) --------------------------------------
if (Test-Path -LiteralPath $workDir) { Remove-Item -LiteralPath $workDir -Recurse -Force }
$classesDir = Join-Path $workDir 'classes'
$dexDir     = Join-Path $workDir 'dex'
$genDir     = Join-Path $workDir 'gen'
New-Item -ItemType Directory -Path $classesDir, $dexDir, $genDir -Force | Out-Null
$unsignedApk = Join-Path $workDir 'unsigned.apk'
$withDexApk  = Join-Path $workDir 'with-dex.apk'
$alignedApk  = Join-Path $workDir 'aligned.apk'

# --- 1. Compile Java source against android.jar -----------------------------
Invoke-Tool 'javac' @('--release', '8', '-cp', $androidJar, '-d', $classesDir,
    (Join-Path $srcDir 'com\feather\sample\MainActivity.java'))

# --- 2. Convert .class files to classes.dex with d8 -------------------------
# (d8 needs explicit .class files, not a bare directory.)
$classFiles = @(Get-ChildItem -LiteralPath $classesDir -Recurse -File -Filter '*.class' |
    ForEach-Object { $_.FullName })
if ($classFiles.Count -eq 0) { throw "javac produced no .class files in $classesDir" }
Invoke-Tool $d8 (@('--lib', $androidJar, '--min-api', '24', '--output', $dexDir) + $classFiles)

# --- 3. Link manifest (+ resources, none here) into an unsigned APK ---------
Invoke-Tool $aapt2 @('link', '-o', $unsignedApk, '-I', $androidJar,
    '--manifest', (Join-Path $srcDir 'AndroidManifest.xml'), '--java', $genDir)

# --- 4. Add classes.dex at the APK root -------------------------------------
Copy-Item -LiteralPath $unsignedApk -Destination $withDexApk
Invoke-Tool 'jar' @('uf', $withDexApk, '-C', $dexDir, 'classes.dex')

# --- 5. Align the APK (required before signing) ------------------------------
Invoke-Tool $zipalign @('-f', '4', $withDexApk, $alignedApk)

# --- 6. Generate (once) and use a debug keystore, then sign -----------------
if (-not (Test-Path -LiteralPath $keystore)) {
    Invoke-Tool 'keytool' @('-genkeypair', '-keystore', $keystore,
        '-storepass', 'android', '-keypass', 'android', '-alias', 'androiddebugkey',
        '-keyalg', 'RSA', '-keysize', '2048', '-validity', '36500',
        '-dname', 'CN=Android Debug,O=Android,C=US')
}
# --v4-signing-enabled false: do not drop a companion .idsig file next to the APK.
Invoke-Tool $apksigner @('sign', '--ks', $keystore, '--ks-pass', 'pass:android',
    '--key-pass', 'pass:android', '--ks-key-alias', 'androiddebugkey',
    '--v4-signing-enabled', 'false', '--out', $outputApk, $alignedApk)

# --- 7. Verify signature and print badging ----------------------------------
Invoke-Tool $apksigner @('verify', '--print-certs', $outputApk)
& $aapt2 dump badging $outputApk
if ($LASTEXITCODE -ne 0) { throw "aapt2 dump badging failed with exit code $LASTEXITCODE" }

Write-Host "Built: $outputApk"
