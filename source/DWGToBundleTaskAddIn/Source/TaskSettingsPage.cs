using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using EPDM.Interop.epdm;

namespace DWGToBundleTaskAddIn
{
    // Страница настроек задачи. EPDM берёт Handle (EdmTaskSetupPage.mlPageHwnd)
    // и вызывает LoadData/StoreData по IDispatch.
    [ComVisible(true)]
    public class TaskSettingsPage : UserControl
    {
        private TextBox txtAcc, txtGs, txtOut, txtLog, txtStatusVar, txtTransitionId, txtContextMenu;
        private NumericUpDown numTimeout;
        private CheckBox migrateLegacy;

        public TaskSettingsPage()
        {
            Name = "Печать DWG в PDF";
            Font = System.Drawing.SystemFonts.MessageBoxFont;
            Size = new System.Drawing.Size(520, 470);

            var layout = new TableLayoutPanel
            {
                ColumnCount = 2,
                RowCount = 13,
                Dock = DockStyle.Fill,
                Padding = new Padding(12)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int r = 0; r < 13; r++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            migrateLegacy = new CheckBox
            {
                Text = "Заменить сохранённый BAT прямым запуском AutoCAD и Ghostscript",
                Dock = DockStyle.Fill, AutoSize = true, Visible = false
            };
            AddCell(layout, 0, "", migrateLegacy);
            txtAcc = AddRow(layout, 2, "accoreconsole.exe (необяз.):", "Пусто — из переменной окружения или стандартного пути");
            txtGs  = AddRow(layout, 3, "gswin64c.exe (необяз.):", "Пусто — из переменной окружения или стандартного пути");
            txtOut = AddRow(layout, 4, "Папка PDF в хранилище:", @"Например \Архив\Подлинники\Входящие. Имя результата: <имя чертежа>новый.pdf.");
            numTimeout = new NumericUpDown { Minimum = 1, Maximum = 28, Value = Cfg.DefTimeout, Dock = DockStyle.Fill };
            AddCell(layout, 6, "Таймаут, мин (<= 28):", numTimeout);
            AddCell(layout, 7, "", new Label { Text = "Существующий PDF обновляется новой версией без удаления из PDM.", Dock = DockStyle.Fill, AutoSize = true });
            txtLog = AddRow(layout, 8, "Папка журнала в архиве (необяз.):", "Например \\\\server\\vault\\Logs\\DWG2PDF");
            txtStatusVar = AddRow(layout, 9, "Переменная‑признак PDF (карточка исходника):",
                "Имя версии‑независимой переменной в карточке DWG/DXF. Задаёт «1» при корректном PDF и «0», когда корректного PDF нет. По умолчанию: pdf.");
            txtTransitionId = AddRow(layout, 10, "ID перехода PDM (необяз.):",
                "Числовой ID перехода из состояния «Для проверки новых PDF из DWG через задачу». Пусто — пропустить переход.");

            txtContextMenu = AddRow(layout, 11, "Команда в контекстном меню:", @"Например: Печать\DWG в PDF (AutoCAD)");
            AddCell(layout, 12, "", new Label {
                Text = @"Пример: Печать\DWG в PDF (AutoCAD). Оставьте пустым, чтобы скрыть команду.",
                AutoSize = true, Dock = DockStyle.Fill
            });

            var hint = new Label
            {
                Text = "Аддин запускает AutoCAD и Ghostscript напрямую.",
                Dock = DockStyle.Fill, AutoSize = true, ForeColor = System.Drawing.Color.DimGray
            };
            AddCell(layout, 1, "", hint);
            Controls.Add(layout);
        }

        private TextBox AddRow(TableLayoutPanel p, int row, string label, string tip)
        {
            p.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, AutoSize = true }, 0, row);
            var tb = new TextBox { Dock = DockStyle.Fill };
            if (!string.IsNullOrEmpty(tip)) tb.AccessibleDescription = tip;
            p.Controls.Add(tb, 1, row);
            return tb;
        }

        private void AddCell(TableLayoutPanel p, int row, string label, Control c)
        {
            if (!string.IsNullOrEmpty(label))
                p.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, AutoSize = true }, 0, row);
            p.Controls.Add(c, 1, row);
        }

        // --- контракт страницы настроек EPDM (вызывается по IDispatch) ---
        public void LoadData(ref EdmCmd poCmd)
        {
            try
            {
                var tp = poCmd.mpoExtra as IEdmTaskProperties;
                if (tp == null) return;
                migrateLegacy.Checked = false;
                migrateLegacy.Visible = Cfg.HasLegacyScript(tp.GetValEx(Cfg.BatPath), tp.GetValEx(Cfg.Script));
                txtContextMenu.Text = Str(tp.GetValEx(Cfg.ContextMenuPath), "");
                txtAcc.Text = Str(tp.GetValEx(Cfg.AccoreCon), "");
                txtGs.Text  = Str(tp.GetValEx(Cfg.Ghostscript), "");
                txtOut.Text = Cfg.OutputFolder(Str(tp.GetValEx(Cfg.OutputPath), Cfg.DefOutput));
                txtLog.Text = Str(tp.GetValEx(Cfg.ErrorLog), "");
                txtStatusVar.Text = Str(tp.GetValEx(Cfg.StatusVar), Cfg.DefStatusVar);
                txtTransitionId.Text = Str(tp.GetValEx(Cfg.TransitionId), "");
                int t;
                if (int.TryParse(Str(tp.GetValEx(Cfg.TimeoutMin), Cfg.DefTimeout.ToString()), out t))
                    numTimeout.Value = Math.Min(numTimeout.Maximum, Math.Max(numTimeout.Minimum, t));
            }
            catch (Exception ex) { Logger.Log("LoadData: " + ex, Logger.LogLevel.Error); }
        }

        public void StoreData(ref EdmCmd poCmd)
        {
            try
            {
                var tp = poCmd.mpoExtra as IEdmTaskProperties;
                if (tp == null) return;
                poCmd.mbCancel = 0;
                int transitionId = Cfg.ReadTransitionId(txtTransitionId.Text);
                string menuPath = txtContextMenu.Text.Trim();
                if (menuPath.Length > 0)
                    foreach (string part in menuPath.Split('\\'))
                        if (string.IsNullOrWhiteSpace(part))
                            throw new ArgumentException("Укажите название для каждого уровня меню или очистите поле.");

                if (migrateLegacy.Checked)
                {
                    tp.SetValEx(Cfg.Script, "");
                    tp.SetValEx(Cfg.BatPath, "");
                }
                tp.SetValEx(Cfg.AccoreCon, txtAcc.Text.Trim());
                tp.SetValEx(Cfg.Ghostscript, txtGs.Text.Trim());
                tp.SetValEx(Cfg.OutputPath, string.IsNullOrWhiteSpace(txtOut.Text) ? Cfg.DefOutput : txtOut.Text.Trim());
                tp.SetValEx(Cfg.TimeoutMin, (int)numTimeout.Value);
                tp.SetValEx(Cfg.ErrorLog, txtLog.Text.Trim());
                tp.SetValEx(Cfg.StatusVar, string.IsNullOrWhiteSpace(txtStatusVar.Text) ? Cfg.DefStatusVar : txtStatusVar.Text.Trim());
                tp.SetValEx(Cfg.TransitionId, transitionId == 0 ? "" : transitionId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                DwgBundleAddIn.SetTaskMenu(tp, menuPath);
                tp.SetValEx(Cfg.ContextMenuPath, menuPath);
            }
            catch (Exception ex)
            {
                poCmd.mbCancel = 1;
                Logger.Log("Сохранение настроек: " + ex, Logger.LogLevel.Error);
                MessageBox.Show(this, ex.Message, "Не удалось сохранить настройки задачи", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static string Str(object o, string def)
        {
            if (o == null || o is System.DBNull) return def;
            var s = o.ToString();
            return string.IsNullOrEmpty(s) ? def : s;
        }

    }
}
