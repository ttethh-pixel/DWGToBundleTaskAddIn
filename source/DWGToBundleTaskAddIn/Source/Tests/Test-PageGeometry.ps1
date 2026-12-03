param(
    [Parameter(Mandatory)] [string] $BaselineDll,
    [Parameter(Mandatory)] [string] $CandidateDll,
    [Parameter(Mandatory)] [string] $Ghostscript,
    [Parameter(Mandatory)] [string] $Scratch
)
$ErrorActionPreference = 'Stop'
$gs = (Resolve-Path -LiteralPath $Ghostscript).Path
$root = [IO.Directory]::CreateDirectory((Join-Path $Scratch ([guid]::NewGuid().ToString('N')))).FullName

# The stub supplies already-plotted pages. Each release performs its own monochrome pass.
$stub = @'
using System;
using System.IO;
class PlotFixture {
    static void Main(string[] args) {
        string source = args[Array.IndexOf(args, "/i") + 1];
        string run = Environment.GetEnvironmentVariable("DWG2PDF_RUN_DIR") ?? Path.GetDirectoryName(source);
        string project = Environment.GetEnvironmentVariable("DWG2PDF_PROJECT_DIR");
        if (Environment.CurrentDirectory != (project ?? Path.GetDirectoryName(source))) Environment.Exit(31);
        if (project != null && (Path.GetDirectoryName(source) == project || File.ReadAllText(source) != "archive")) Environment.Exit(33);
        if (Path.GetFileNameWithoutExtension(source).StartsWith("fail")) {
            string diag = Environment.GetEnvironmentVariable("DWG2PDF_TASK_DIAGNOSTICS");
            if (!string.IsNullOrEmpty(diag)) File.WriteAllText(diag, "[ERROR] sheet-2 eInvalidPlotInfo");
            Environment.Exit(35);
        }
        string report = Environment.GetEnvironmentVariable("DWG2PDF_PAGE_REPORT");
        if (!string.IsNullOrEmpty(report)) {
            string script = args[Array.IndexOf(args, "/s") + 1];
            string[] commands = File.ReadAllLines(script);
            if (string.Join("|", commands) != "SECURELOAD|0|FILEDIA|0|CMDDIA|0|NETLOAD|SheetLayoutDistributor.dll|DWG_TO_PDF|QUIT|Y")
                Environment.Exit(32);
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DWG2PDF_TASK_DIAGNOSTICS"))) File.WriteAllText(report, "3");
        }
        File.Copy(Environment.GetEnvironmentVariable("FIXTURE_PDF"),
            Path.Combine(run, Path.GetFileNameWithoutExtension(source) + ".pdf"));
    }
}
'@
[IO.File]::WriteAllText((Join-Path $root 'PlotFixture.cs'), $stub)
$exe = Join-Path $root 'PlotFixture.exe'
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$exe" (Join-Path $root 'PlotFixture.cs')
if ($LASTEXITCODE) { throw 'Cannot build fixture.' }

$runnerCode = @'
using System;
using System.Diagnostics;
using System.Reflection;
class FixtureRunner {
    static void Main(string[] args) {
        var assembly = Assembly.LoadFrom(args[0]);
        var converter = assembly.GetType("DWGToBundleTaskAddIn.DirectConversion", true);
        var method = converter.GetMethod("ConvertDrawing", BindingFlags.Static | BindingFlags.NonPublic);
        object last = true;
        string input = args[3];
        if (method.GetParameters()[8].ParameterType == typeof(string)) {
            last = System.IO.Path.GetDirectoryName(input);
            input = System.IO.Path.Combine(System.IO.Directory.CreateDirectory(System.IO.Path.Combine(args[4], "snapshot")).FullName, System.IO.Path.GetFileName(input));
            System.IO.File.WriteAllText(input, "archive");
        }
        method.Invoke(null, new object[] {
            args[1], args[2], "SheetLayoutDistributor.dll", input, args[4], args[5],
            Stopwatch.StartNew(), 55000, last
        });
    }
}
'@
$runnerSource = Join-Path $root 'FixtureRunner.cs'
$runner = Join-Path $root 'FixtureRunner.exe'
[IO.File]::WriteAllText($runnerSource, $runnerCode)
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo "/out:$runner" $runnerSource
if ($LASTEXITCODE) { throw 'Cannot build conversion test runner.' }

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
    if ($resource) {
        $file = [IO.File]::Create($batch)
        try { $resource.CopyTo($file) } finally { $file.Dispose(); $resource.Dispose() }
    }

    $fixture = Join-Path $dir 'fixture.pdf'
    $strict = @()
    if ($label -eq 'candidate') { $strict = @('-dPDFSTOPONERROR','-dPDFSTOPONWARNING') }
    & $gs -q -dNOPAUSE -dBATCH @strict -sDEVICE=pdfwrite '-dAutoRotatePages=/None' '-dCompatibilityLevel=1.5' '-dPDFSETTINGS=/prepress' "-sOutputFile=$fixture" @parts
    if ($LASTEXITCODE) { throw 'Cannot merge pages.' }
    $name = if ($resource) { 'drawing' } else { 'drawing %TEMP% & space' }
    $dwg = Join-Path $dir ($name + '.dwg')
    [IO.File]::WriteAllText($dwg,'fixture')
    $start = New-Object Diagnostics.ProcessStartInfo
    $report = Join-Path $run 'expected-pages.txt'
    if ($resource) {
        $start.FileName = 'cmd.exe'
        $start.Arguments = '/d /c ""{0}" "{1}" "{2}" "{3}""' -f $batch,$dwg,$exe,$gs
    } else {
        $start.FileName = $runner
        $start.Arguments = '"{0}" "{1}" "{2}" "{3}" "{4}" "{5}"' -f (Resolve-Path -LiteralPath $dll).Path,$exe,$gs,$dwg,$run,$report
    }
    $start.WorkingDirectory = $dir
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.EnvironmentVariables['FIXTURE_PDF'] = $fixture
    $start.EnvironmentVariables.Remove('DWG2PDF_RUN_DIR')
    $start.EnvironmentVariables.Remove('DWG2PDF_PAGE_REPORT')
    $outputDir = $run
    $start.EnvironmentVariables['DWG2PDF_RUN_DIR'] = $run
    if ($label -eq 'candidate') {
        foreach ($adjacentName in ($name + '.pdf'),($name + '.run.tmp.scr'),($name + '~mono.tmp.pdf')) {
            [IO.File]::WriteAllText((Join-Path $dir $adjacentName),'user data')
        }
        $adjacent = [IO.Directory]::CreateDirectory((Join-Path $dir ($name + '.parts'))).FullName
        [IO.File]::WriteAllText((Join-Path $adjacent 'sheet.txt'),'user data')
    }
    if (!$resource) { $start.RedirectStandardError = $true }
    $proc = [Diagnostics.Process]::Start($start)
    try {
        $diagnostics = if (!$resource) { $proc.StandardError.ReadToEndAsync() }
        if (!$proc.WaitForExit(60000) -or $proc.ExitCode -ne 0) { throw "Conversion failed (${label}): $($diagnostics.Result)" }
    } finally { $proc.Dispose() }
    if ($label -eq 'candidate') {
        foreach ($adjacentName in ($name + '.pdf'),($name + '.run.tmp.scr'),($name + '~mono.tmp.pdf'),($name + '.parts/sheet.txt')) {
            if ([IO.File]::ReadAllText((Join-Path $dir $adjacentName)) -ne 'user data') { throw "Changed adjacent file: $adjacentName" }
        }
    }
    if (!$resource) {
        if ($label -eq 'baseline' -and [IO.File]::Exists($report) -and [IO.File]::ReadAllText($report) -ne '3') { throw "Wrong plot report: $label" }
        $failedDwg = Join-Path $dir 'fail.dwg'
        $failedRun = [IO.Directory]::CreateDirectory((Join-Path $dir 'failed-run')).FullName
        $failedReport = Join-Path $failedRun 'expected-failed.txt'
        [IO.File]::WriteAllText($failedDwg,'fixture')
        $start.Arguments = '"{0}" "{1}" "{2}" "{3}" "{4}" "{5}"' -f (Resolve-Path -LiteralPath $dll).Path,$exe,$gs,$failedDwg,$failedRun,$failedReport
        $start.RedirectStandardError = $true
        $failedProcess = [Diagnostics.Process]::Start($start)
        try {
            $errorOutput = $failedProcess.StandardError.ReadToEnd()
            if ($label -eq 'candidate' -and $errorOutput -notmatch 'sheet-2 eInvalidPlotInfo') { throw 'Missing plot failure detail' }
            if (!$failedProcess.WaitForExit(60000) -or $failedProcess.ExitCode -eq 0 -or $errorOutput -notmatch '35' -or
                (Test-Path (Join-Path $failedRun 'grayscale/result.pdf'))) { throw 'AutoCAD failure was not propagated' }
        } finally { $failedProcess.Dispose() }
        Write-Host "PASS direct conversion with shell metacharacters and AutoCAD failure ($label)"
    }
    $pdfPath = if ($resource) { Join-Path $outputDir ($name + '~mono.tmp.pdf') } else { Join-Path $run 'grayscale/result.pdf' }
    & $gs -q -dNOPAUSE -dBATCH -dUseCropBox -sDEVICE=ppmraw -r144 "-sOutputFile=$dir/page-%d.ppm" $pdfPath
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
