using System;
using System.Collections.Generic;
using System.IO;

namespace DWGToBundleTaskAddIn
{
    internal static class PdfOwnership
    {
        internal static HashSet<string> ConflictingPaths(IEnumerable<KeyValuePair<string, int>> outputs)
        {
            var owners = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in outputs)
            {
                int first;
                if (owners.TryGetValue(pair.Key, out first) && first != pair.Value)
                    conflicts.Add(pair.Key);
                else owners[pair.Key] = pair.Value;
            }
            return conflicts;
        }

        internal static void RequireLegacyOwner(IEnumerable<int> drawingIds, int sourceId)
        {
            bool found = false;
            foreach (int id in drawingIds)
            {
                if (id != sourceId) throw new IOException("Существующий PDF связан с другим чертежом. ID=" + id);
                found = true;
            }
            if (!found) throw new IOException("Владелец существующего PDF не подтверждён. Выберите другой путь или свяжите PDF с исходным DWG в PDM.");
        }
    }
}
