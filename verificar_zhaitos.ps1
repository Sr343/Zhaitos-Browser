# Zhaitos Browser - Fase 13: verificacion completa local. Genera verificacion.log para enviarlo.
# Uso:  powershell -ExecutionPolicy Bypass -File .\verificar_zhaitos.ps1
param([switch]$SoloExports)
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$log  = Join-Path $root 'verificacion.log'
$fallos = 0
function Paso($nombre, [scriptblock]$cmd) {
    "`n===== $nombre =====" | Tee-Object -FilePath $log -Append | Out-Host
    & $cmd 2>&1 | Tee-Object -FilePath $log -Append | Out-Host
    if ($LASTEXITCODE -ne 0) { $script:fallos++; "!! FALLO: $nombre (codigo $LASTEXITCODE)" | Tee-Object -FilePath $log -Append | Out-Host }
    $global:LASTEXITCODE = 0
}
function ComprobarExports {
    # Cada [DllImport]/EntryPoint de RustCore.cs debe existir como #[no_mangle] en ffi.rs
    $cs = Get-Content (Join-Path $root 'Core\RustCore.cs') -Raw
    $rs = Get-Content (Join-Path $root 'rust\zhaitos_core\src\ffi.rs') -Raw
    $imp = [regex]::Matches($cs, 'static extern [^(]+?\b(zh_\w+)\s*\(') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
    $exp = [regex]::Matches($rs, 'pub (?:unsafe )?extern "C" fn (zh_\w+)') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
    $faltan = $imp | Where-Object { $_ -notin $exp }
    "Imports C#: $($imp.Count) - Exports Rust: $($exp.Count)"
    if ($faltan) { "Faltan en Rust: $($faltan -join ', ')"; $global:LASTEXITCODE = 1 } else { 'OK: todas las funciones importadas existen en Rust' }
}
if ($SoloExports) { ComprobarExports; exit $LASTEXITCODE }

Remove-Item $log -ErrorAction SilentlyContinue
"Verificacion Zhaitos $(Get-Date -Format 'yyyy-MM-dd HH:mm')" | Out-File $log
Paso 'Versiones' { cargo --version; dotnet --version }
Paso 'Exports C# <-> Rust' { ComprobarExports }
Push-Location (Join-Path $root 'rust\zhaitos_core')
Paso 'cargo test' { cargo test --release }
Paso 'cargo build DLL' { cargo build --release --target x86_64-pc-windows-msvc }
Paso 'benchmark Rust' { cargo run --release --example bench }
Pop-Location
Paso 'copiar DLL' { New-Item -ItemType Directory -Force (Join-Path $root 'native') | Out-Null; Copy-Item (Join-Path $root 'rust\zhaitos_core\target\x86_64-pc-windows-msvc\release\zhaitos_core.dll') (Join-Path $root 'native') -Force }
Paso 'dotnet build' { dotnet build (Join-Path $root 'ZhaidBrowser.csproj') -c Release -v minimal }
"`n===== RESUMEN: $fallos paso(s) con fallos =====" | Tee-Object -FilePath $log -Append | Out-Host
Write-Host "Envia este archivo: $log" -ForegroundColor Yellow
