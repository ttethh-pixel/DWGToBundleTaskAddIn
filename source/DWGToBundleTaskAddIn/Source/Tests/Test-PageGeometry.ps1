param(
    [Parameter(Mandatory)] [string] $BaselineDll,
    [Parameter(Mandatory)] [string] $CandidateDll,
    [Parameter(Mandatory)] [string] $Ghostscript,
    [Parameter(Mandatory)] [string] $Scratch
)
$ErrorActionPreference = 'Stop'
$gs = (Resolve-Path -LiteralPath $Ghostscript).Path
$root = [IO.Directory]::CreateDirectory((Join-Path $Scratch ([guid]::NewGuid().ToString('N')))).FullName

# The stub supplies already-plotted pages. The actual embedded batch performs the monochrome pass.
$stub = @'
using System;
using System.IO;
class PlotFixture {
    static void Main(string[] args) {
        string source = args[Array.IndexOf(args, "/i") + 1];
        string run = Environment.GetEnvironmentVariable("DWG2PDF_RUN_DIR") ?? Path.GetDirectoryName(source);
        File.Copy(Environment.GetEnvironmentVariable("FIXTURE_PDF"),
            Path.Combine(run, Path.GetFileNameWithoutExtension(source) + ".pdf"));
    }
}
'@
[IO.File]::WriteAllText((Join-Path $root 'PlotFixture.cs'), $stub)
$exe = Join-Path $root 'PlotFixture.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$exe" (Join-Path $root 'PlotFixture.cs')
if ($LASTEXITCODE) { throw 'Cannot build fixture.' }

$parts = @()
foreach ($size in @(@(595,842), @(1191,842), @(2384,842))) {
    $w,$h = $size
    $ps = Join-Path $root "$w.ps"
    $pdf = Join-Path $root "$w.pdf"
    # Unequal corner marks distinguish a 180-degree rotation from the original.
    $drawing = "<< /PageSize [$w $h] >> setpagedevice 0 setgray 2 setlinewidth 5 5 $($w-10) $($h-10) rectstroke 12 12 21 41 rectfill $($w-50) $($h-33) 38 17 rectfill 71 43 moveto 140 97 lineto stroke showpage"
    [IO.File]::WriteAllText($ps,$drawing)
    & $gs -q -dBATCH -dNOPAUSE -sDEVICE=pdfwrite "-sOutputFile=$pdf" $ps
    if ($LASTEXITCODE) { throw 'Cannot prepare page.' }
    $parts += $pdf
}

function Test-Bundle($dll, $label) {
    $dir = [IO.Directory]::CreateDirectory((Join-Path $root $label)).FullName
    $run = [IO.Directory]::CreateDirectory((Join-Path $dir 'run')).FullName
    $batch = Join-Path $dir 'dwg2pdf.bat'
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $dll).Path))
    $resource = $assembly.GetManifestResourceStream('DWGToBundleTaskAddIn.Resources.dwg2pdf.bat')
    $file = [IO.File]::Create($batch)
    try { $resource.CopyTo($file) } finally { $file.Dispose(); $resource.Dispose() }

    $fixture = Join-Path $dir 'fixture.pdf'
    $strict = @()
    if ($label -eq 'candidate') { $strict = @('-dPDFSTOPONERROR','-dPDFSTOPONWARNING') }
    & $gs -q -dNOPAUSE -dBATCH @strict -sDEVICE=pdfwrite '-dAutoRotatePages=/None' '-dCompatibilityLevel=1.5' '-dPDFSETTINGS=/prepress' "-sOutputFile=$fixture" @parts
    if ($LASTEXITCODE) { throw 'Cannot merge pages.' }
    $dwg = Join-Path $dir 'drawing.dwg'
    [IO.File]::WriteAllText($dwg,'fixture')
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = 'cmd.exe'
    $start.Arguments = '/d /c ""{0}" "{1}" "{2}" "{3}""' -f $batch,$dwg,$exe,$gs
    $start.WorkingDirectory = $dir
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.EnvironmentVariables['FIXTURE_PDF'] = $fixture
    $start.EnvironmentVariables.Remove('DWG2PDF_RUN_DIR')
    $outputDir = $dir
    if ($label -eq 'candidate') {
        $start.EnvironmentVariables['DWG2PDF_RUN_DIR'] = $run
        $outputDir = $run
        foreach ($name in 'drawing.pdf','drawing.run.tmp.scr','drawing~mono.tmp.pdf') {
            [IO.File]::WriteAllText((Join-Path $dir $name),'user data')
        }
        $adjacent = [IO.Directory]::CreateDirectory((Join-Path $dir 'drawing.parts')).FullName
        [IO.File]::WriteAllText((Join-Path $adjacent 'sheet.txt'),'user data')
    }
    $proc = [Diagnostics.Process]::Start($start)
    try {
        if (!$proc.WaitForExit(60000) -or $proc.ExitCode -ne 0) { throw "Batch failed: $label" }
    } finally { $proc.Dispose() }
    if ($label -eq 'candidate') {
        foreach ($name in 'drawing.pdf','drawing.run.tmp.scr','drawing~mono.tmp.pdf','drawing.parts/sheet.txt') {
            if ([IO.File]::ReadAllText((Join-Path $dir $name)) -ne 'user data') { throw "Changed adjacent file: $name" }
        }
    }
    & $gs -q -dNOPAUSE -dBATCH -dUseCropBox -sDEVICE=ppmraw -r144 "-sOutputFile=$dir/page-%d.ppm" (Join-Path $outputDir 'drawing~mono.tmp.pdf')
    if ($LASTEXITCODE) { throw "Rasterization failed: $label" }
}

Test-Bundle $BaselineDll baseline
Test-Bundle $CandidateDll candidate
foreach ($label in 'baseline','candidate') {
    if (@(Get-ChildItem (Join-Path $root $label) -Filter 'page-*.ppm').Count -ne 3) { throw "Wrong page count: $label" }
}
foreach ($n in 1..3) {
    $baseline = (Get-FileHash -LiteralPath (Join-Path $root "baseline/page-$n.ppm")).Hash
    $candidate = (Get-FileHash -LiteralPath (Join-Path $root "candidate/page-$n.ppm")).Hash
    if ($baseline -ne $candidate) { throw "Page $n differs from baseline" }
    Write-Host "PASS page $n, exact 144-dpi raster match $candidate"
}
Write-Host 'PASS adjacent PDF, script, intermediate and parts directory preserved'
