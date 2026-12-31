# Semua pekerjaan proyek ini di satu tempat. VS Code menjalankannya lewat Terminal > Run Task.
#   powershell -ExecutionPolicy Bypass -File tools/slopcam.ps1 <perintah>
param(
    [ValidateSet('jalankan', 'tes', 'tes-pc', 'tes-hp', 'exe', 'apk', 'pasang', 'rilis', 'versi', 'log', 'log-mati')]
    [string]$Perintah = 'tes',
    [string]$Nilai
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$release = Join-Path $root 'release'

# android/local.properties berisi letak alat di komputer ini, dan tidak ikut diunggah.
$local = @{}
$file = Join-Path $root 'android/local.properties'
if (Test-Path $file) {
    foreach ($line in Get-Content $file) {
        if ($line -match '^\s*([^#=]+?)\s*=\s*(.+?)\s*$') { $local[$Matches[1]] = $Matches[2] -replace '\\(.)', '$1' }
    }
}

function Invoke-Tool([string]$Program, [string[]]$Arguments, [string]$Folder = $root) {
    Push-Location $Folder
    try { & $Program @Arguments; if ($LASTEXITCODE -ne 0) { throw "Gagal: $Program $Arguments (kode $LASTEXITCODE)" } }
    finally { Pop-Location }
}
function Invoke-Gradle([string[]]$Tasks) {
    if ($local['slopcam.jdk']) { $env:JAVA_HOME = $local['slopcam.jdk'] }
    if (-not $env:JAVA_HOME) { throw 'JDK 17 tidak ketemu. Tulis slopcam.jdk=C\:/lokasi/jdk di android/local.properties.' }
    Invoke-Tool (Join-Path $root 'android/gradlew.bat') $Tasks (Join-Path $root 'android')
}
function Get-Adb {
    $adb = Join-Path $local['sdk.dir'] 'platform-tools/adb.exe'
    if (-not (Test-Path $adb)) { throw 'adb tidak ketemu. Isi sdk.dir di android/local.properties.' }
    $adb
}

function Test-Pc { Invoke-Tool dotnet @('test', 'pc/SlopCam.Tests', '--nologo') }
function Test-Hp { Invoke-Gradle @(':app:testDebugUnitTest') }
function New-Exe {
    $exe = Join-Path $release 'SlopCam.exe'
    if (Get-Process SlopCam -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe }) { throw 'SlopCam masih terbuka. Tutup dulu, lalu ulangi.' }
    Invoke-Tool dotnet @('publish', 'pc/SlopCam.App', '-c', 'Release', '-r', 'win-x64', '--self-contained', '--nologo',
        '-p:PublishSingleFile=true', '-p:IncludeNativeLibrariesForSelfExtract=true', '-p:EnableCompressionInSingleFile=true',
        '-p:DebugType=none', '-o', 'release')
    Write-Host "Jadi: $exe"
}
function New-Apk {
    if (-not $local['slopcam.key']) { Write-Warning 'slopcam.key belum diisi: APK ditandatangani kunci debug, jadi tidak bisa memperbarui SlopCam yang sudah terpasang.' }
    Invoke-Gradle @(':app:lintRelease', ':app:assembleRelease')
    New-Item -ItemType Directory -Force $release | Out-Null
    Copy-Item (Join-Path $root 'android/app/build/outputs/apk/release/app-release.apk') (Join-Path $release 'SlopCam.apk') -Force
    Write-Host "Jadi: $(Join-Path $release 'SlopCam.apk')"
}
function Edit-File([string]$Path, [string]$Pattern, [string]$New) {
    $full = Join-Path $root $Path
    $text = [IO.File]::ReadAllText($full)
    if ($text -notmatch $Pattern) { throw "Nomor versi tidak ketemu di $Path" }
    [IO.File]::WriteAllText($full, [regex]::Replace($text, $Pattern, $New))
}

switch ($Perintah) {
    'jalankan' { Invoke-Tool dotnet @('run', '--project', 'pc/SlopCam.App') }
    'tes-pc' { Test-Pc }
    'tes-hp' { Test-Hp }
    'tes' { Test-Pc; Test-Hp }
    'exe' { New-Exe }
    'apk' { New-Apk }
    'rilis' { Test-Pc; Test-Hp; New-Exe; New-Apk }
    'pasang' {
        $apk = Join-Path $release 'SlopCam.apk'
        if (-not (Test-Path $apk)) { throw 'Belum ada SlopCam.apk. Jalankan perintah apk dulu.' }
        Invoke-Tool (Get-Adb) @('install', '-r', $apk)
    }
    'versi' {
        # Nama versi di tiga aplikasi, dan nomor urut yang harus naik supaya HP mau memperbarui.
        if ($Nilai -notmatch '^\d+\.\d+\.\d+$') { throw 'Tulis versinya seperti 2.1.0' }
        $gradle = [IO.File]::ReadAllText((Join-Path $root 'android/app/build.gradle.kts'))
        $code = 1 + [int][regex]::Match($gradle, 'versionCode = (\d+)').Groups[1].Value
        Edit-File 'android/app/build.gradle.kts' 'versionCode = \d+' "versionCode = $code"
        Edit-File 'android/app/build.gradle.kts' 'versionName = "[^"]+"' "versionName = `"$Nilai`""
        Edit-File 'pc/SlopCam.App/SlopCam.App.csproj' '<Version>[^<]+</Version>' "<Version>$Nilai</Version>"
        Edit-File 'ios/project.yml' 'MARKETING_VERSION: "[^"]+"' "MARKETING_VERSION: `"$Nilai`""
        Edit-File 'ios/project.yml' 'CURRENT_PROJECT_VERSION: "\d+"' "CURRENT_PROJECT_VERSION: `"$code`""
        Write-Host "Versi sekarang $Nilai (nomor urut $code)"
    }
    'log' {
        $adb = Get-Adb
        Invoke-Tool $adb @('shell', 'setprop', 'log.tag.SlopCam', 'DEBUG')
        Write-Host 'Tutup lalu buka lagi SlopCam di HP. Berhenti dengan Ctrl+C.'
        & $adb logcat -v time -s SlopCam:V AndroidRuntime:E
    }
    'log-mati' { Invoke-Tool (Get-Adb) @('shell', 'setprop', 'log.tag.SlopCam', '""') }
}
