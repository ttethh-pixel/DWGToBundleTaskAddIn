using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Runtime;
using SheetLayoutDistributor.Core;
using SheetLayoutDistributor.Core.Services;
using System;
using System.IO;

namespace SheetLayoutDistributor.Commands
{
    public class SheetLayoutCommands
    {
        [CommandMethod("SHEETS_TO_LAYOUT")]
        public void CreateLayoutsFromModel()
        {
            new LayoutOrchestrator().CreateLayoutsFromModel();
        }

        /// <summary>Полный цикл: рамка → листы → один монохромный PDF рядом с DWG.</summary>
        [CommandMethod("DWG_TO_PDF")]
        public void DwgToPdf()
        {
            var ctx = new CommandContext();
            ctx.InitLogger("export_log.txt");
            try { ProjectReferences.Resolve(ctx, Environment.GetEnvironmentVariable("DWG2PDF_PROJECT_DIR")); }
            catch (System.Exception ex)
            {
                ctx.LogError("Подготовка внешних ссылок: " + ex.Message);
                throw;
            }

            // 1. Раскладка листов (детекция + вьюпорты + настройки печати).
            var sheets = new LayoutOrchestrator().CreateSheets();

            // 2. Экспорт всех листов в PDF (PC3+CTB уже заданы → монохром, 1:1).
            var exporter = new PdfExportService();
            if (sheets.Count == 0) sheets = exporter.GetSheets(ctx);
            string outPdf = ResolveOutputPath(ctx);
            var saved = exporter.ExportSheetsToPdf(ctx, outPdf, sheets);
            string report = Environment.GetEnvironmentVariable("DWG2PDF_PAGE_REPORT");
            if (saved != null && !string.IsNullOrEmpty(report))
                File.WriteAllText(report, sheets.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        private static string ResolveOutputPath(CommandContext ctx)
        {
            string dir = Environment.GetEnvironmentVariable("DWG2PDF_RUN_DIR");
            if (string.IsNullOrWhiteSpace(dir) || !Path.IsPathRooted(dir) || !Directory.Exists(dir))
                throw new IOException("Не указана временная папка задания DWG2PDF_RUN_DIR.");
            string dwg = ctx.Db.Filename;
            if (string.IsNullOrWhiteSpace(dwg))
                throw new IOException("Не определён путь исходного чертежа.");
            string sourceDir = Path.GetDirectoryName(Path.GetFullPath(dwg));
            if (string.Equals(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar), sourceDir, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Временная папка совпадает с папкой чертежа.");
            string target = Environment.GetEnvironmentVariable("DWG2PDF_OUTPUT_NAME");
            return Path.Combine(dir, string.IsNullOrWhiteSpace(target) ? Path.GetFileNameWithoutExtension(dwg) + ".pdf" : Path.GetFileName(target));
        }
    }
}
