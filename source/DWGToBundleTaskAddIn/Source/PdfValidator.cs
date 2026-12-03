using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace DWGToBundleTaskAddIn
{
    // Checks rendered page coverage, not compressed file size or PDF text objects.
    internal static class PdfValidator
    {
        internal const string DefaultGhostscript = @"C:\Program Files\PDFCreator\Ghostscript\bin\gswin32c.exe";
        private static readonly Regex CoverageLine = new Regex(
            @"^\s*([0-9]+\.[0-9]+)\s+([0-9]+\.[0-9]+)\s+([0-9]+\.[0-9]+)\s+([0-9]+\.[0-9]+)\s+CMYK\s+OK\s*$",
            RegexOptions.CultureInvariant);

        internal static string ResolveGhostscript(string configured)
        {
            string path = configured;
            if (string.IsNullOrWhiteSpace(path)) path = Environment.GetEnvironmentVariable("DWG2PDF_GS");
            if (string.IsNullOrWhiteSpace(path)) path = DefaultGhostscript;
            path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (!File.Exists(path))
                throw new FileNotFoundException("Не найден Ghostscript для проверки PDF. Укажите путь в настройках задачи или DWG2PDF_GS.", path);
            return Path.GetFullPath(path);
        }

        internal static int Validate(string pdf, string ghostscript, string tempDirectory, int timeoutMilliseconds)
        {
            if (!File.Exists(pdf) || new FileInfo(pdf).Length == 0)
                throw new InvalidDataException("PDF отсутствует или имеет нулевой размер.");
            if (timeoutMilliseconds <= 0) throw new TimeoutException("Истёк таймаут до проверки PDF.");
            string report = Path.Combine(tempDirectory, "ink-" + Guid.NewGuid().ToString("N") + ".txt");
            var diagnostics = new StringBuilder();
            object sync = new object();
            var psi = new ProcessStartInfo(ghostscript,
                "-dSAFER -dBATCH -dNOPAUSE -dPDFSTOPONERROR -dUseCropBox -r150 -sDEVICE=inkcov " +
                "-sOutputFile=" + Quote(report) + " -f " + Quote(Path.GetFullPath(pdf)))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            try
            {
                int exit;
                using (var process = new Process())
                {
                    process.StartInfo = psi;
                    DataReceivedEventHandler capture = (sender, e) =>
                    {
                        if (e.Data == null) return;
                        lock (sync) { if (diagnostics.Length < 32000) diagnostics.AppendLine(e.Data); }
                    };
                    process.OutputDataReceived += capture;
                    process.ErrorDataReceived += capture;
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    if (!process.WaitForExit(timeoutMilliseconds))
                    {
                        try { process.Kill(); process.WaitForExit(5000); } catch { }
                        throw new TimeoutException("Истёк таймаут проверки PDF через Ghostscript.");
                    }
                    process.WaitForExit(); // drain redirected streams before evaluating the result
                    exit = process.ExitCode;
                }
                string log; lock (sync) log = diagnostics.ToString();
                if (exit != 0)
                    throw new InvalidDataException("Ghostscript не смог проверить PDF (код " + exit + "): " + log.Trim());
                if (!File.Exists(report)) throw new InvalidDataException("Ghostscript не выдал отчёт проверки PDF.");
                return ParseCoverage(File.ReadAllText(report));
            }
            finally { try { File.Delete(report); } catch { } }
        }

        // Some archives rewrite PDF metadata. Compare the visible pages and the entire
        // paper separately, including pixel dimensions, margins, orientation and order.
        internal static void RequireSamePages(string original, string archived, string gs, string scratch, int budget)
        {
            string root = Directory.CreateDirectory(Path.Combine(scratch, "compare-" + Guid.NewGuid().ToString("N"))).FullName;
            var timer = Stopwatch.StartNew();
            try
            {
                foreach (string box in new[] { "", "-dUseCropBox " })
                {
                    string[] first = RenderPages(original, "a", root, gs, box, timer, budget);
                    string[] second = RenderPages(archived, "b", root, gs, box, timer, budget);
                    if (first.Length == 0 || first.Length != second.Length)
                        throw new InvalidDataException("Страниц в созданном PDF: " + first.Length + ", в архивном: " + second.Length + ".");
                    for (int i = 0; i < first.Length; i++)
                        if (first[i] != second[i]) throw new InvalidDataException("Отличается архивная страница " + (i + 1) + ".");
                }
            }
            finally { try { Directory.Delete(root, true); } catch (IOException) { } }
        }

        private static string[] RenderPages(string pdf, string prefix, string directory, string gs,
            string box, Stopwatch timer, int budget)
        {
            string pattern = Path.Combine(directory, prefix + "-%08d.png");
            var psi = new ProcessStartInfo(gs, "-q -dSAFER -dBATCH -dNOPAUSE -dPDFSTOPONERROR " +
                box + "-sDEVICE=png16m -r300 -sOutputFile=" + Quote(pattern) + " -f " + Quote(Path.GetFullPath(pdf)))
                { UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(psi))
            {
                int remaining = (int)Math.Max(0L, budget - timer.ElapsedMilliseconds);
                if (!p.WaitForExit(remaining))
                {
                    try { p.Kill(); p.WaitForExit(5000); } catch { }
                    throw new TimeoutException("Истёк таймаут сравнения архивного PDF.");
                }
                if (p.ExitCode != 0) throw new InvalidDataException("Ghostscript не смог отрисовать PDF для сравнения.");
            }
            string[] paths = Directory.GetFiles(directory, prefix + "-*.png");
            Array.Sort(paths, StringComparer.Ordinal);
            var hashes = new List<string>();
            foreach (string page in paths)
            {
                hashes.Add(PdfPublication.Hash(page));
                File.Delete(page);
            }
            return hashes.ToArray();
        }

        internal static void RequirePageCount(int pages, string report)
        {
            int expected;
            if (!File.Exists(report)) throw new InvalidDataException("Отсутствует отчёт AutoCAD о числе листов.");
            string value = File.ReadAllText(report).Trim();
            if (!int.TryParse(value, out expected) || expected < 1)
                throw new InvalidDataException("AutoCAD записал некорректное число листов: «" + value + "».");
            if (pages != expected)
                throw new InvalidDataException("Выбрано листов AutoCAD: " + expected + ", страниц в PDF: " + pages + ".");
        }

        // Fail closed: no pages, an unreadable report, or any white page rejects the whole PDF.
        internal static int ParseCoverage(string report)
        {
            int pages = 0;
            var blankPages = new List<string>();
            using (var reader = new StringReader(report ?? ""))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    Match match = CoverageLine.Match(line);
                    if (!match.Success) throw new InvalidDataException("Некорректный отчёт покрытия PDF: " + line);
                    pages++;
                    double total = 0;
                    for (int i = 1; i <= 4; i++)
                    {
                        double value = double.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture);
                        if (double.IsInfinity(value) || value < 0 || value > 1)
                            throw new InvalidDataException("Некорректное значение покрытия PDF.");
                        total += value;
                    }
                    if (total == 0) blankPages.Add(pages.ToString(CultureInfo.InvariantCulture));
                }
            }
            if (pages == 0) throw new InvalidDataException("PDF не содержит страниц, доступных для печати.");
            if (blankPages.Count > 0)
                throw new InvalidDataException("Белые страницы PDF: " + string.Join(", ", blankPages.ToArray()) + ".");
            return pages;
        }

        private static string Quote(string value)
        {
            if (value.IndexOf('"') >= 0) throw new ArgumentException("Недопустимые кавычки в пути.");
            return "\"" + value + "\"";
        }
    }
}
