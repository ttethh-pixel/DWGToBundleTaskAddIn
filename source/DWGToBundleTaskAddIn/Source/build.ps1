# Офлайн-сборка DWGToBundleTaskAddIn.dll через csc.exe (.NET Framework 4.x).
# Не требует .NET SDK / NuGet.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc  = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$fw   = Split-Path $csc
$out  = Join-Path $root 'bin\DWGToBundleTaskAddIn.dll'

# EPDM-интероп: сначала стандартный путь PDM, иначе поиск.
$epdm = 'C:\Program Files\SOLIDWORKS PDM\EPDM.Interop.epdm.dll'
if (-not (Test-Path $epdm)) {
    $epdm = Join-Path $root '..\..\..\runtime\EPDM.Interop.epdm.dll'
    if (-not (Test-Path $epdm)) { throw 'EPDM.Interop.epdm.dll not found' }
}

$refs = @(
    "/r:`"$([IO.Path]::Combine($fw,'System.dll'))`"",
    "/r:`"$([IO.Path]::Combine($fw,'System.Core.dll'))`"",
    "/r:`"$([IO.Path]::Combine($fw,'System.Drawing.dll'))`"",
    "/r:`"$([IO.Path]::Combine($fw,'System.Windows.Forms.dll'))`"",
    "/r:`"$([IO.Path]::Combine($fw,'System.Xml.dll'))`"",
    "/r:`"$epdm`""
)

$srcs = @(Get-ChildItem -Path (Join-Path $root '*.cs'),(Join-Path $root 'Properties\*.cs') | ForEach-Object { "`"$($_.FullName)`"" })

# Вложенные ресурсы движка: NETLOAD-плагин встраивается внутрь DLL.
$resDll = Join-Path $root 'Resources\SheetLayoutDistributor.dll'
if (-not (Test-Path $resDll)) { throw "not found: $resDll" }
$res = @(
    "/resource:`"$resDll`",DWGToBundleTaskAddIn.Resources.SheetLayoutDistributor.dll"
)

New-Item -ItemType Directory -Force -Path (Split-Path $out) | Out-Null

$cmd = @("/nologo","/target:library","/platform:anycpu","/optimize+","/codepage:65001","/out:`"$out`"") + $refs + $res + $srcs
Write-Host "csc ... -> $out"
Write-Host "EPDM: $epdm"
& $csc @cmd
if ($LASTEXITCODE -ne 0) { throw "csc EXIT=$LASTEXITCODE" }
Write-Host "OK: $((Get-Item $out).Length) bytes"
