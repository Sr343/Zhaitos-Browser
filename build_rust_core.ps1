# Zhaitos Browser - Fase 2: compila y prueba el nucleo Rust y lo deja listo para dotnet publish.
# Requisitos: Rust (https://rustup.rs) con la toolchain x86_64-pc-windows-msvc.
$ErrorActionPreference = 'Stop'
$root  = Split-Path -Parent $MyInvocation.MyCommand.Path
$crate = Join-Path $root 'rust\zhaitos_core'
if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) { throw 'No se encontro cargo. Instala Rust desde https://rustup.rs y vuelve a ejecutar.' }
if (Get-Command rustup -ErrorAction SilentlyContinue) { & rustup target add x86_64-pc-windows-msvc | Out-Null }
Push-Location $crate
try {
    Write-Host '==> Pruebas unitarias (cargo test)' -ForegroundColor Cyan
    & cargo test --release
    if ($LASTEXITCODE -ne 0) { throw 'Fallaron las pruebas de Rust.' }
    Write-Host '==> Compilando zhaitos_core.dll' -ForegroundColor Cyan
    & cargo build --release --target x86_64-pc-windows-msvc
    if ($LASTEXITCODE -ne 0) { throw 'Fallo la compilacion de Rust.' }
} finally { Pop-Location }
$dll = Join-Path $crate 'target\x86_64-pc-windows-msvc\release\zhaitos_core.dll'
$dst = Join-Path $root 'native'
New-Item -ItemType Directory -Force -Path $dst | Out-Null
Copy-Item $dll (Join-Path $dst 'zhaitos_core.dll') -Force
Write-Host "OK: $dst\zhaitos_core.dll" -ForegroundColor Green
Write-Host 'Siguiente paso: dotnet build ZhaidBrowser.csproj -c Release' -ForegroundColor Gray
