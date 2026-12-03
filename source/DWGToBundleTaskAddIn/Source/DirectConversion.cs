using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace DWGToBundleTaskAddIn
{
    internal static class DirectConversion
    {
        private const string DefaultAutoCad = @"D:\Program Files\AutoCAD\AutoCAD 2020\accoreconsole.exe";

        [DllImport("kernel32.dll")]
        private static extern uint GetOEMCP();

        internal static string ResolveAutoCad(string configured)
        {
            string path = string.IsNullOrWhiteSpace(configured)
                ? Environment.GetEnvironmentVariable("DWG2PDF_ACCORECONSOLE") : configured;
            if (string.IsNullOrWhiteSpace(path)) path = DefaultAutoCad;
            path = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
            if (!File.Exists(path)) throw new FileNotFoundException("Не найден accoreconsole.exe. Укажите путь в настройках задачи.", path);
            return path;
        }

        internal static string ConvertDrawing(string autoCad, string ghostscript, string plugin, string drawing,
            string runDir, string pageReport, Stopwatch elapsed, int timeoutMs, string projectDirectory)
        {
            drawing = Path.GetFullPath(drawing);
            string name = Path.GetFileNameWithoutExtension(drawing);
            string color = Path.Combine(runDir, name + ".pdf");
            string mono = Path.Combine(runDir, "grayscale", "result.pdf");
            string script = Path.Combine(runDir, name + ".run.tmp.scr");
            if (File.Exists(color) || File.Exists(mono) || File.Exists(script) || File.Exists(pageReport))
                throw new IOException("Во временной папке уже есть файлы конвертации: " + runDir);
            string workDir = Path.GetFullPath(projectDirectory);

            // Keep the command order and OEM script encoding of the 1.0.3.0 bundle.
            Encoding encoding = Encoding.GetEncoding((int)GetOEMCP(), EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            string commands = string.Join("\r\n", new[] { "SECURELOAD", "0", "FILEDIA", "0", "CMDDIA", "0",
                "NETLOAD", plugin, "DWG_TO_PDF", "QUIT", "Y" }) + "\r\n";
            File.WriteAllBytes(script, encoding.GetBytes(commands));

            var plot = ProcessInfo(autoCad, "/i " + Quote(drawing) + " /s " + Quote(script) + " /l en-US", workDir);
            plot.EnvironmentVariables["DWG2PDF_PROJECT_DIR"] = workDir;
            plot.EnvironmentVariables["SLD_HEADLESS"] = "1";
            plot.EnvironmentVariables["DWG2PDF_RUN_DIR"] = runDir;
            plot.EnvironmentVariables["DWG2PDF_PAGE_REPORT"] = pageReport;
            plot.EnvironmentVariables["DWG2PDF_ACCORECONSOLE"] = autoCad;
            // Use the same resolved Ghostscript for sheet merging and grayscale conversion.
            plot.EnvironmentVariables["DWG2PDF_GS"] = ghostscript;
            string diagnostics = Path.Combine(runDir, "export-diagnostics.txt");
            plot.EnvironmentVariables["DWG2PDF_TASK_DIAGNOSTICS"] = diagnostics;
            plot.EnvironmentVariables["DWG2PDF_OUTPUT_NAME"] = Path.GetFileName(color);
            string console;
            try { console = Run(plot, elapsed, timeoutMs); }
            catch (Exception ex)
            {
                throw new InvalidDataException(ex.Message + (File.Exists(diagnostics) ? ExportReason(diagnostics, "") : ""), ex);
            }
            File.Delete(script);
            if (!File.Exists(color))
                throw new InvalidDataException("AutoCAD не создал PDF." + ExportReason(diagnostics, console));
            // Keep the flags and their order, including -sOutputFile before -c for Ghostscript 9.52.
            Directory.CreateDirectory(Path.GetDirectoryName(mono));
            var grayscale = ProcessInfo(ghostscript,
                "-dSAFER -dPDFSTOPONERROR -dNOPAUSE -dBATCH -sDEVICE=pdfwrite " +
                "-dProcessColorModel=/DeviceGray -dColorConversionStrategy=/Gray -dOverrideICC=true " +
                "-sOutputFile=" + Quote(mono) + " -c " +
                Quote("{ 0.98 ge { 1.0 } { 0.0 } ifelse } bind settransfer") + " -f " + Quote(color), workDir);
            Run(grayscale, elapsed, timeoutMs);
            File.Delete(color);
            return mono;
        }

        internal static int Remaining(Stopwatch elapsed, int timeoutMs)
        {
            return (int)Math.Max(0L, timeoutMs - elapsed.ElapsedMilliseconds);
        }

        private static ProcessStartInfo ProcessInfo(string exe, string arguments, string workDir)
        {
            if (!string.Equals(Path.GetExtension(exe), ".exe", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Укажите путь к исполняемому файлу .exe: " + exe);
            return new ProcessStartInfo(exe, arguments)
            {
                WorkingDirectory = workDir, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
        }

        private static string Quote(string value)
        {
            if (value.IndexOf('"') >= 0) throw new ArgumentException("Кавычки внутри аргумента: " + value);
            return "\"" + value + "\"";
        }

        internal static string ExportReason(string path, string console)
        {
            var errors = new System.Collections.Generic.List<string>();
            var warnings = new System.Collections.Generic.List<string>();
            try
            {
                if (File.Exists(path)) foreach (string line in File.ReadLines(path))
                {
                    bool error = line.Contains("[ERROR]");
                    var list = error ? errors : warnings;
                    if (!list.Contains(line)) list.Add(line);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            var reasons = errors.Count > 0 ? errors : warnings;
            if (reasons.Count > 0) return " " + string.Join(" | ", reasons.ToArray());
            console = (console ?? "").Trim();
            if (console.Length > 500) console = console.Substring(console.Length - 500);
            return console.Length == 0 ? " Процесс не передал текст ошибки." : " Вывод консоли: " + console;
        }

        private static string Run(ProcessStartInfo info, Stopwatch elapsed, int timeoutMs)
        {
            string name = Path.GetFileName(info.FileName);
            if (Remaining(elapsed, timeoutMs) == 0) throw new TimeoutException("Истёк таймаут перед запуском " + name);
            var log = new StringBuilder();
            var stdout = new TaskCompletionSource<bool>();
            var stderr = new TaskCompletionSource<bool>();
            using (var process = new Process { StartInfo = info })
            {
                process.OutputDataReceived += (s, e) => Capture(e, stdout, log);
                process.ErrorDataReceived += (s, e) => Capture(e, stderr, log);
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if (!process.WaitForExit(Remaining(elapsed, timeoutMs)))
                {
                    StopProcessTree(process);
                    throw new TimeoutException("Истекло время выполнения " + name + " (" + elapsed.Elapsed.ToString(@"hh\:mm\:ss") + "). " + Tail(log));
                }
                if (!Task.WaitAll(new Task[] { stdout.Task, stderr.Task }, Remaining(elapsed, timeoutMs)))
                    throw new TimeoutException("Истекло время чтения вывода " + name + ". " + Tail(log));
                Logger.Log(name + ": код " + process.ExitCode + Environment.NewLine + log);
                if (process.ExitCode != 0)
                    throw new InvalidDataException(name + ": код завершения " + process.ExitCode + "." + ExportReason(null, log.ToString()));
                return log.ToString();
            }
        }

        private static string Tail(StringBuilder log)
        {
            lock (log) return ExportReason(null, log.ToString());
        }

        private static void Capture(DataReceivedEventArgs e, TaskCompletionSource<bool> completed, StringBuilder log)
        {
            if (e.Data == null) { completed.TrySetResult(true); return; }
            lock (log)
            {
                const int limit = 32000;
                log.AppendLine(e.Data);
                if (log.Length > limit) log.Remove(0, log.Length - limit);
            }
        }

        private static void StopProcessTree(Process process)
        {
            try
            {
                string taskkill = Path.Combine(Environment.SystemDirectory, "taskkill.exe");
                var info = new ProcessStartInfo(taskkill, "/T /F /PID " + process.Id) { UseShellExecute = false, CreateNoWindow = true };
                using (var stop = Process.Start(info)) stop.WaitForExit(5000);
            }
            catch (Exception ex) { Logger.Log("taskkill.exe: " + ex.Message, Logger.LogLevel.Warning); }
            try { if (!process.HasExited) { process.Kill(); process.WaitForExit(5000); } }
            catch (Exception ex) { Logger.Log("Остановка процесса: " + ex.Message, Logger.LogLevel.Warning); }
        }
    }
}
