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
            string runDir, string pageReport, Stopwatch elapsed, int timeoutMs, bool configureMergeGhostscript)
        {
            drawing = Path.GetFullPath(drawing);
            string name = Path.GetFileNameWithoutExtension(drawing);
            string color = Path.Combine(runDir, name + ".pdf");
            string mono = Path.Combine(runDir, "grayscale", "result.pdf");
            string script = Path.Combine(runDir, name + ".run.tmp.scr");
            if (File.Exists(color) || File.Exists(mono) || File.Exists(script) || File.Exists(pageReport))
                throw new IOException("Во временной папке уже есть файлы конвертации: " + runDir);
            string workDir = Path.GetDirectoryName(drawing);

            // Keep the command order and OEM script encoding of the 1.0.3.0 bundle.
            Encoding encoding = Encoding.GetEncoding((int)GetOEMCP(), EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            string commands = string.Join("\r\n", new[] { "SECURELOAD", "0", "FILEDIA", "0", "CMDDIA", "0",
                "NETLOAD", plugin, "DWG_TO_PDF", "QUIT", "Y" }) + "\r\n";
            File.WriteAllBytes(script, encoding.GetBytes(commands));

            var plot = ProcessInfo(autoCad, "/i " + Quote(drawing) + " /s " + Quote(script) + " /l en-US", workDir);
            plot.EnvironmentVariables["SLD_HEADLESS"] = "1";
            plot.EnvironmentVariables["DWG2PDF_RUN_DIR"] = runDir;
            plot.EnvironmentVariables["DWG2PDF_PAGE_REPORT"] = pageReport;
            plot.EnvironmentVariables["DWG2PDF_ACCORECONSOLE"] = autoCad;
            // Match the bundle: a blank setting lets the AutoCAD plugin resolve Ghostscript for merging.
            if (configureMergeGhostscript) plot.EnvironmentVariables["DWG2PDF_GS"] = ghostscript;
            Run(plot, elapsed, timeoutMs);
            File.Delete(script);
            if (!File.Exists(color))
                throw new InvalidDataException("AutoCAD не создал цветной PDF. Журнал экспорта на компьютере задачи: " +
                    Path.Combine(Path.GetDirectoryName(plugin), "logs", "export_log.txt") +
                    ". Вывод accoreconsole.exe: " + Logger.LogPath);
            if (!File.Exists(pageReport))
                throw new InvalidDataException("AutoCAD не создал отчёт о числе листов.");

            // Keep the flags and their order, including -sOutputFile before -c for Ghostscript 9.52.
            Directory.CreateDirectory(Path.GetDirectoryName(mono));
            var grayscale = ProcessInfo(ghostscript,
                "-dSAFER -dPDFSTOPONERROR -dPDFSTOPONWARNING -dNOPAUSE -dBATCH -sDEVICE=pdfwrite " +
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

        private static void Run(ProcessStartInfo info, Stopwatch elapsed, int timeoutMs)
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
                    throw new TimeoutException("Истёк таймаут " + name);
                }
                if (!Task.WaitAll(new Task[] { stdout.Task, stderr.Task }, Remaining(elapsed, timeoutMs)))
                    throw new TimeoutException("Истёк таймаут чтения вывода " + name);
                Logger.Log(name + ": код " + process.ExitCode + Environment.NewLine + log);
                if (process.ExitCode != 0)
                    throw new InvalidDataException(name + ": код завершения " + process.ExitCode + ".");
            }
        }

        private static void Capture(DataReceivedEventArgs e, TaskCompletionSource<bool> completed, StringBuilder log)
        {
            if (e.Data == null) { completed.TrySetResult(true); return; }
            lock (log)
            {
                const int limit = 32000;
                int space = limit - log.Length;
                if (space > 0) log.Append(e.Data, 0, Math.Min(space, e.Data.Length));
                if (log.Length < limit) log.AppendLine();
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
