using System;

namespace DWGToBundleTaskAddIn
{
    // Единые имена переменных задачи и значения по умолчанию.
    internal static class Cfg
    {
        public const string ContextMenuPath = "DWG2PDM_ContextMenuPath";
        public const string Script      = "DWG2PDM_Script";   // тело .bat прямо в задаче (необяз.)
        public const string BatPath     = "DWG2PDM_BatPath";  // необязательный override пути к bat
        public const string AccoreCon   = "DWG2PDM_Accoreconsole";
        public const string Ghostscript = "DWG2PDM_Ghostscript";
        public const string OutputPath  = "DWG2PDM_OutputPath";
        public const string Prefix      = "DWG2PDM_Prefix";    // префикс имени результата (не зашит)
        public const string Suffix      = "DWG2PDM_Suffix";    // суффикс имени результата (вставляется токеном <Suffix>)
        public const string TimeoutMin  = "DWG2PDM_TimeoutMin";
        public const string ReplaceDupe = "DWG2PDM_ReplaceDupe";
        public const string ErrorLog    = "DWG2PDM_ErrorLogPath";
        public const string StatusVar   = "DWG2PDM_StatusVar";   // имя версии-независимой переменной-признака PDF
        public const string TransitionId = "DWG2PDM_TransitionId";
        public const string LinkRefs    = "DWG2PDM_LinkRefs";    // "1" — связывать PDF с исходным DWG (Связанные файлы)

        // Префикс вставляется в шаблон токеном <Prefix>; по умолчанию пуст — имя = имя чертежа.
        // Суффикс вставляется токеном <Suffix> сразу после имени, перед расширением .pdf.
        public const string DefPrefix   = "";
        // Суффикс по умолчанию — «новый»: имя результата = <имя чертежа>новый.pdf.
        public const string DefSuffix   = "новый";
        // Путь по умолчанию — в хранилище PDM в папке \Архив\Подлинники\Входящие\ (относительно корня хранилища).
        public const string DefOutput = @"\Архив\Подлинники\Входящие";

        public static string OutputFolder(string setting)
        {
            string path = string.IsNullOrWhiteSpace(setting) ? DefOutput : setting.Trim().Replace('/', '\\').TrimEnd('\\');
            const string previous = @"\Архив\Подлинники\Входящие\<SourceId>\<Prefix><FileName><Suffix>";
            if (string.Equals(path, previous, StringComparison.OrdinalIgnoreCase)) return DefOutput;
            if (path.IndexOf("<SourceFolderPath>", StringComparison.OrdinalIgnoreCase) >= 0) return DefOutput;
            int separator = path.LastIndexOf('\\');
            string leaf = path.Substring(separator + 1);
            if (leaf.Contains("<FileName>"))
                return separator <= 0 ? DefOutput : path.Substring(0, separator);
            return path;
        }
        public const int    DefTimeout  = 25;
        // Переменная-признак в карточке исходника: "1" = корректный PDF опубликован, "0" = корректного PDF нет.
        public static string StatusVariable(object value) { return Convert.ToString(value).Trim(); }
        // Имя перехода рабочего процесса, который админ сам выполняет над исходным DWG/DXF
        // СРАЗУ после подтверждения публикации PDF. Это заменяет ненадёжный автопереход в потоке
        // по pdf=1 (поток срабатывает раньше, чем PDF физически создан). Пусто — переход не выполнять.
        public static bool HasLegacyScript(object path, object script)
        {
            return !string.IsNullOrWhiteSpace(Convert.ToString(path)) ||
                !string.IsNullOrWhiteSpace(Convert.ToString(script));
        }

        public static bool ShouldAttemptTransition(int transitionId, string state)
        {
            if (transitionId <= 0) return false;
            string current = string.Join(" ", (state ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries));
            return string.Equals(current, "Для проверки новых PDF из DWG через задачу", StringComparison.OrdinalIgnoreCase);
        }

        public static int ReadTransitionId(object value)
        {
            string text = Convert.ToString(value).Trim();
            if (text.Length == 0) return 0;
            int id;
            if (!int.TryParse(text, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out id) || id < 1)
                throw new ArgumentException("ID перехода должен быть целым положительным числом. Очистите поле, чтобы отключить переход.");
            return id;
        }
    }
}
