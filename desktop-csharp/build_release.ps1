<#
.SYNOPSIS
    RestoranPOS C# Kurulum Sihirbazi (Setup.exe) ve Yonetici/Tepsi Paneli (RestoranPOS.exe) uretim betigi.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File build_release.ps1
    powershell -ExecutionPolicy Bypass -File build_release.ps1 -SkipNextBuild -SyncDesktop
#>
param(
    [switch]$SkipNextBuild,
    [switch]$SkipTests,
    [switch]$SyncDesktop
)

$ErrorActionPreference = 'Stop'
$csRoot = $PSScriptRoot
$repoRoot = Split-Path -Parent $csRoot
Set-Location $csRoot

function Step($msg) { Write-Host "`n=== $msg ===" -ForegroundColor Cyan }
function Run($exe, [string[]]$arguments) {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) { throw "Komut basarisiz ($LASTEXITCODE): $exe $($arguments -join ' ')" }
}

[xml]$props = Get-Content (Join-Path $csRoot 'Directory.Build.props')
$version = $props.Project.PropertyGroup.Version
if (-not $version) { throw 'Directory.Build.props icinde <Version> bulunamadi' }
Write-Host "RestoranPOS C# Surum: v$version" -ForegroundColor Green

# Acik RestoranPOS sureci varsa derleme kilidini onlemek icin durdur
Get-Process -Name 'RestoranPOS' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

$artifacts = Join-Path $csRoot 'artifacts'
$managerOut = Join-Path $artifacts 'manager'
$setupOut = Join-Path $artifacts 'setup'
$payloadStage = Join-Path $artifacts 'payload_stage'
if (Test-Path -LiteralPath $artifacts) { Remove-Item -LiteralPath $artifacts -Recurse -Force }
New-Item -ItemType Directory -Path $managerOut, $setupOut, $payloadStage -Force | Out-Null

# 1) Next.js Production Build (.next)
if (-not $SkipNextBuild) {
    Step 'Next.js Production Build (npm run build)'
    Push-Location $repoRoot
    try {
        Run 'cmd.exe' @('/c', 'npm run build')
    }
    finally {
        Pop-Location
    }
}

# 2) C# Unit Testler
if (-not $SkipTests) {
    Step 'C# Unit Testler (dotnet test)'
    Run 'dotnet' @('test', 'tests\RestoranPOS.Tests\RestoranPOS.Tests.csproj', '-c', 'Release', '--nologo')
}

# 3) C# Manager / Tray / Kontrol Merkezi Yayinla (RestoranPOS.exe)
Step 'RestoranPOS.exe (C# Kontrol Merkezi & Tepsi Baslatici) derleniyor'
Run 'dotnet' @(
    'publish', 'src\RestoranPOS.Manager\RestoranPOS.Manager.csproj',
    '-c', 'Release', '-r', 'win-x64',
    '--self-contained', 'false',
    '-p:DebugType=None', '-p:DebugSymbols=false',
    '-o', $managerOut, '--nologo'
)
$managerExe = Join-Path $managerOut 'RestoranPOS.exe'
if (-not (Test-Path -LiteralPath $managerExe)) { throw 'RestoranPOS.exe olusturulamadi' }

# 4) C# ikili dosyalarinda gomulu gizli token / sifre taramasi
Step 'Guvenlik taramasi (C# binary icinde kisisel Turso token kontrolu)'
$forbidden = @(
    'eyJhbGciOiJFZERTQSI',
    'restoran-siparis-h716043',
    'yemeksepeti-musteri-h716043',
    '2520634'
)
$hits = @()
foreach ($f in Get-ChildItem -LiteralPath $managerOut -Recurse -File -Include *.dll, *.exe, *.json) {
    $bytes = [IO.File]::ReadAllBytes($f.FullName)
    $ascii = [Text.Encoding]::ASCII.GetString($bytes)
    $utf16 = [Text.Encoding]::Unicode.GetString($bytes)
    foreach ($s in $forbidden) {
        if ($ascii.Contains($s) -or $utf16.Contains($s)) { $hits += "$($f.Name): '$s'" }
    }
}
if ($hits.Count -gt 0) {
    throw "GIZLI DEGER SIZINTISI tespit edildi:`n$($hits -join "`n")"
}
Write-Host 'Temiz: C# ikililerinde gomulu kisisel anahtar/token yok.' -ForegroundColor Green

# 5) Setup icerisine gomulecek temiz uygulama paketi (app_payload.zip)
Step 'Uygulama paketi (app_payload.zip) hazirlaniyor'
& robocopy $repoRoot $payloadStage /E /XD '.git' 'node_modules' 'data' 'desktop-csharp' 'cache' /XF 'tsconfig.tsbuildinfo' '.env' '.env.local' /NFL /NDL /NJH /NJS | Out-Null
$rc = $LASTEXITCODE
if ($rc -ge 8) { throw "Robocopy payload stage hatasi ($rc)" }

# Prebuilt .next icindeki cache klasoru kaldiysa temizle
$stageNextCache = Join-Path $payloadStage '.next\cache'
if (Test-Path -LiteralPath $stageNextCache) { Remove-Item -LiteralPath $stageNextCache -Recurse -Force }

# C# Manager, ikon ve bos data klasorunu yerlestir
Copy-Item -LiteralPath $managerExe -Destination (Join-Path $payloadStage 'RestoranPOS.exe') -Force
Copy-Item -LiteralPath (Join-Path $csRoot 'Assets\app.ico') -Destination (Join-Path $payloadStage 'app.ico') -Force
New-Item -ItemType Directory -Path (Join-Path $payloadStage 'data') -Force | Out-Null

$envTemplate = @'
# ============================================================================
# YENI FIRMA / YENI PC / YENI SITE ORTAM AYARLARI (.env.local)
# ============================================================================
IS_NEW_FIRMA_PACKAGE=true
TURSO_DATABASE_URL=
TURSO_AUTH_TOKEN=
'@
[System.IO.File]::WriteAllText((Join-Path $payloadStage '.env.local'), $envTemplate, [System.Text.UTF8Encoding]::new($false))

$payloadDir = Join-Path $csRoot 'src\RestoranPOS.Setup\Payload'
New-Item -ItemType Directory -Path $payloadDir -Force | Out-Null
$payloadZip = Join-Path $payloadDir 'app_payload.zip'
if (Test-Path -LiteralPath $payloadZip) { Remove-Item -LiteralPath $payloadZip -Force }

Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($payloadStage, $payloadZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Write-Host ("Payload ZIP boyutu: {0:N2} MB" -f ((Get-Item -LiteralPath $payloadZip).Length / 1MB)) -ForegroundColor Yellow

# 6) C# Tek Dosya Setup Sihirbazini Derle (RestoranPOS_Kurulum_Setup.exe)
Step 'RestoranPOS_Kurulum_Setup.exe (C# Setup Sihirbazi) derleniyor'
Run 'dotnet' @(
    'publish', 'src\RestoranPOS.Setup\RestoranPOS.Setup.csproj',
    '-c', 'Release', '-r', 'win-x64',
    '--self-contained', 'false',
    '-p:DebugType=None', '-p:DebugSymbols=false',
    '-o', $setupOut, '--nologo'
)
$setupExe = Join-Path $setupOut 'RestoranPOS_Kurulum_Setup.exe'
if (-not (Test-Path -LiteralPath $setupExe)) { throw 'RestoranPOS_Kurulum_Setup.exe olusturulamadi' }

# 7) Dagitim Paketi + SHA256
Step 'Dagitim Paketi ve SHA256 ozetleri olusturuluyor'
$distDir = Join-Path $csRoot "Dagitim_Paketi_v$version"
if (Test-Path -LiteralPath $distDir) { Remove-Item -LiteralPath $distDir -Recurse -Force }
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

Copy-Item -LiteralPath $setupExe -Destination $distDir -Force
Copy-Item -LiteralPath $managerExe -Destination $distDir -Force
$htmlGuides = @(
    'ADIM-ADIM-YENI-FIRMA-KURULUM-REHBERI.html',
    'KURULUM-VE-KULLANIM-REHBERI.html',
    'SISTEM-KULLANIM-KILAVUZU.html',
    'SISTEM-TANITIM-VE-SUNUM.html'
)
foreach ($h in $htmlGuides) {
    $srcHtml = Join-Path $repoRoot $h
    if (Test-Path -LiteralPath $srcHtml) {
        Copy-Item -LiteralPath $srcHtml -Destination $distDir -Force
    }
}

$hashLines = Get-ChildItem -LiteralPath $distDir -File | ForEach-Object {
    "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)  $($_.Name)"
}
[System.IO.File]::WriteAllLines((Join-Path $distDir 'SHA256.txt'), $hashLines, [System.Text.UTF8Encoding]::new($false))

$distZip = "$distDir.zip"
if (Test-Path -LiteralPath $distZip) { Remove-Item -LiteralPath $distZip -Force }
[System.IO.Compression.ZipFile]::CreateFromDirectory($distDir, $distZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

if ($SyncDesktop) {
    Step 'Masaustu Tam Kurulum Paketi Guncelleniyor'
    $desk = [Environment]::GetFolderPath('Desktop')
    $deskPkg = Join-Path $desk 'YENI-FIRMA-RESTORAN-KURULUM-PAKETI'
    $deskZip = Join-Path $desk 'YENI-FIRMA-RESTORAN-KURULUM-PAKETI.zip'

    if (Test-Path -LiteralPath $deskPkg) { Remove-Item -LiteralPath $deskPkg -Recurse -Force }
    New-Item -ItemType Directory -Path $deskPkg -Force | Out-Null

    Copy-Item -LiteralPath $setupExe -Destination (Join-Path $deskPkg 'RestoranPOS_Kurulum_Setup.exe') -Force
    Copy-Item -LiteralPath $managerExe -Destination (Join-Path $deskPkg 'RestoranPOS.exe') -Force
    Copy-Item -LiteralPath (Join-Path $distDir 'SHA256.txt') -Destination (Join-Path $deskPkg 'SHA256.txt') -Force
    foreach ($h in $htmlGuides) {
        $srcHtml = Join-Path $repoRoot $h
        if (Test-Path -LiteralPath $srcHtml) {
            Copy-Item -LiteralPath $srcHtml -Destination (Join-Path $deskPkg $h) -Force
        }
    }

    $deskApp = Join-Path $deskPkg 'restoran-siparis-yeni-firma'
    New-Item -ItemType Directory -Path $deskApp -Force | Out-Null
    & robocopy $payloadStage $deskApp /E /NFL /NDL /NJH /NJS | Out-Null
    $rcApp = $LASTEXITCODE
    if ($rcApp -ge 8) { throw "Robocopy desktop sync hatasi ($rcApp)" }
    New-Item -ItemType Directory -Path (Join-Path $deskApp 'data') -Force | Out-Null

    if (Test-Path -LiteralPath $deskZip) { Remove-Item -LiteralPath $deskZip -Force }
    [System.IO.Compression.ZipFile]::CreateFromDirectory($deskPkg, $deskZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
    Write-Host "Masaustu paketi ve ZIP guncellendi: $deskZip" -ForegroundColor Green
}

Write-Host "`nTAMAMLANDI: RestoranPOS v$version" -ForegroundColor Green
Get-ChildItem -LiteralPath $distDir | Select-Object Name, @{ n = 'Boyut (MB)'; e = { [math]::Round($_.Length / 1MB, 2) } } | Format-Table -AutoSize
Write-Host ("Dagitim ZIP: $distZip ({0:N2} MB)" -f ((Get-Item -LiteralPath $distZip).Length / 1MB)) -ForegroundColor Yellow
