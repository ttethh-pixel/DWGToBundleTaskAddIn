using System;
using System.Collections.Generic;
using System.Text;
using EPDM.Interop.epdm;

namespace DWGToBundleTaskAddIn
{
    // Выполняет именованный переход рабочего процесса над исходным DWG/DXF сразу после
    // подтверждения публикации PDF (заменяет ненадёжный автопереход по переменной pdf).
    internal static class SourceWorkflowTransition
    {
        internal static string Perform(IEdmVault11 vault, int sourceId, int folderId, string transitionName, string comment)
        {
            if (string.IsNullOrWhiteSpace(transitionName))
                throw new ArgumentException("Имя перехода не задано.", "transitionName");
            string name = transitionName.Trim();

            var file = vault.GetObject(EdmObjectType.EdmObject_File, sourceId) as IEdmFile5;
            if (file == null) throw new InvalidOperationException("Исходный DWG/DXF не найден в PDM.");
            file.Refresh();

            IEdmState5 state = file.CurrentState;
            string stateName = state == null ? "" : state.Name ?? "";
            if (!Cfg.ShouldAttemptTransition(name, stateName))
                return "Переход «" + name + "» пропущен. Текущее состояние: «" + stateName + "».";

            if (state == null)
                throw new InvalidOperationException("У исходного файла нет текущего состояния (рабочий процесс не настроен).");

            List<IEdmTransition5> available = Collect(state);
            string dump = Describe(available);

            IEdmTransition5 transition = Match(available, name);
            if (transition == null)
                throw new InvalidOperationException("Переход «" + name + "» недоступен из состояния «" + stateName + "». Доступны: " + dump);

            if (!transition.CheckPermission())
                throw new UnauthorizedAccessException("Нет прав на переход «" + name + "».");

            string from = stateName;
            string to = TargetName(transition);
            object toStateId = transition.ToStateID;
            var named = file as IEdmFile13;
            if (named != null)
            {
                object transitionId = transition.ID;
                named.ChangeState3(ref toStateId, ref transitionId, folderId, comment ?? string.Empty, 0, (int)EdmStateFlags.EdmState_Simple, "");
            }
            else
            {
                if (available.FindAll(t => t.ToStateID == transition.ToStateID).Count != 1)
                    throw new InvalidOperationException("Несколько переходов ведут в одно состояние. PDM не позволяет выбрать переход по ID.");
                file.ChangeState(ref toStateId, folderId, comment ?? string.Empty, 0, (int)EdmStateFlags.EdmState_Simple);
            }

            file.Refresh();
            string now = file.CurrentState != null ? file.CurrentState.Name : "?";
            if (file.CurrentState == null || file.CurrentState.ID != transition.ToStateID)
                throw new InvalidOperationException("Переход не подтверждён: ожидалось «" + to + "», получено «" + now + "».");
            return "выполнен переход «" + (transition.Name ?? name) + "»: " + from + " -> " + now +
                   " [было доступно: " + dump + "]";
        }

        // Только исходящие переходы текущего состояния.
        private static List<IEdmTransition5> Collect(IEdmState5 state)
        {
            var result = new List<IEdmTransition5>();
            IEdmPos5 pos = state.GetFirstTransitionPosition(true);
            while (pos != null && !pos.IsNull)
            {
                var t = state.GetNextTransition(pos) as IEdmTransition5;
                if (t != null) result.Add(t);
            }
            return result;
        }

        private static IEdmTransition5 Match(List<IEdmTransition5> transitions, string name)
        {
            foreach (var t in transitions)
                if (string.Equals((t.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase)) return t;
            string norm = Normalize(name);
            foreach (var t in transitions)
                if (string.Equals(Normalize(t.Name), norm, StringComparison.OrdinalIgnoreCase)) return t;
            return null;
        }

        private static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) if (!char.IsWhiteSpace(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }

        private static string TargetName(IEdmTransition5 t)
        {
            try { return t.ToState != null ? (t.ToState.Name ?? t.ToStateID.ToString()) : t.ToStateID.ToString(); }
            catch { return t.ToStateID.ToString(); }
        }

        private static string Describe(List<IEdmTransition5> transitions)
        {
            if (transitions.Count == 0) return "(нет доступных переходов)";
            var sb = new StringBuilder();
            for (int i = 0; i < transitions.Count; i++)
            {
                var t = transitions[i];
                if (i > 0) sb.Append("; ");
                sb.Append("«").Append(t.Name ?? "(без имени)").Append("» -> ").Append(TargetName(t));
                try { if (!t.CheckPermission()) sb.Append(" [нет прав]"); } catch { }
            }
            return sb.ToString();
        }
    }
}
