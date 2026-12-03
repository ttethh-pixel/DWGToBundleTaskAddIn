using System;
using System.Collections.Generic;
using EPDM.Interop.epdm;

namespace DWGToBundleTaskAddIn
{
    // Выполняет именованный переход рабочего процесса над исходным DWG/DXF сразу после
    // подтверждения публикации PDF (заменяет ненадёжный автопереход по переменной pdf).
    internal static class SourceWorkflowTransition
    {
        internal static string Perform(IEdmVault11 vault, int sourceId, int folderId, int requestedId, string comment)
        {
            if (requestedId == 0) return "ID перехода не задан.";
            string name = "ID " + requestedId;

            var file = vault.GetObject(EdmObjectType.EdmObject_File, sourceId) as IEdmFile5;
            if (file == null) throw new InvalidOperationException("Исходный DWG/DXF не найден в PDM.");
            file.Refresh();

            IEdmState5 state = file.CurrentState;
            string stateName = state == null ? "" : state.Name ?? "";
            if (!Cfg.ShouldAttemptTransition(requestedId, stateName))
                return "Переход «" + name + "» пропущен. Текущее состояние: «" + stateName + "».";

            List<IEdmTransition5> available = Collect(state);

            IEdmTransition5 transition = available.Find(t => t.ID == requestedId);
            if (transition == null)
                throw new InvalidOperationException("Переход «" + name + "» недоступен из состояния «" + stateName + "».");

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
            return "выполнен переход «" + (transition.Name ?? name) + "»: " + from + " -> " + now;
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

        private static string TargetName(IEdmTransition5 t)
        {
            try { return t.ToState != null ? (t.ToState.Name ?? t.ToStateID.ToString()) : t.ToStateID.ToString(); }
            catch { return t.ToStateID.ToString(); }
        }
    }
}
