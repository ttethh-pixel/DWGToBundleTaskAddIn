using System;
using System.IO;
using Autodesk.AutoCAD.DatabaseServices;

namespace SheetLayoutDistributor.Core.Services
{
    internal static class ProjectReferences
    {
        internal static void Resolve(CommandContext ctx, string directory)
        {
            if (string.IsNullOrEmpty(directory)) return;
            var db = ctx.Db;
            using var docLock = ctx.Doc.LockDocument();
            using var reload = new ObjectIdCollection();
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var blocks = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId id in blocks)
                {
                    var block = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                    if (!(block.IsFromExternalReference || block.IsFromOverlayReference) ||
                        block.IsDependent || block.XrefStatus == XrefStatus.Unloaded ||
                        block.XrefStatus == XrefStatus.Unreferenced) continue;
                    string path = Locate(directory, block.PathName, block.XrefStatus == XrefStatus.Resolved);
                    if (path == null) continue;
                    block.UpgradeOpen();
                    block.PathName = path;
                    reload.Add(id);
                }

                var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                foreach (string key in new[] { "ACAD_IMAGE_DICT", "ACAD_PDFDEFINITIONS", "ACAD_DWFDEFINITIONS", "ACAD_DGNDEFINITIONS" })
                {
                    if (!nod.Contains(key)) continue;
                    var definitions = (DBDictionary)tr.GetObject(nod.GetAt(key), OpenMode.ForRead);
                    foreach (DBDictionaryEntry entry in definitions)
                    {
                        var obj = tr.GetObject(entry.Value, OpenMode.ForRead);
                        if (obj is RasterImageDef image && !string.IsNullOrWhiteSpace(image.SourceFileName))
                        {
                            string path = Locate(directory, image.SourceFileName, image.IsLoaded);
                            if (path == null) continue;
                            image.UpgradeOpen();
                            image.SourceFileName = path;
                            image.Load();
                        }
                        else if (obj is UnderlayDefinition underlay)
                        {
                            string path = Locate(directory, underlay.SourceFileName, underlay.Loaded);
                            if (path == null) continue;
                            underlay.UpgradeOpen();
                            underlay.SourceFileName = path;
                            underlay.Load("");
                            if (!underlay.Loaded) throw new IOException("Не удалось загрузить подложку: " + path);
                        }
                    }
                }
                tr.Commit();
            }

            if (reload.Count == 0) return;
            db.ReloadXrefs(reload);
            using var check = db.TransactionManager.StartOpenCloseTransaction();
            foreach (ObjectId id in reload)
            {
                var block = (BlockTableRecord)check.GetObject(id, OpenMode.ForRead);
                if (block.XrefStatus != XrefStatus.Resolved)
                    throw new IOException("Не удалось загрузить внешнюю ссылку: " + block.PathName + " (" + block.XrefStatus + ").");
            }
        }

        // Keep a reference already resolved by AutoCAD's own search paths if the
        // stored project-relative location does not exist on the task host.
        private static string Locate(string directory, string stored, bool loaded)
        {
            if (string.IsNullOrWhiteSpace(stored)) return null;
            string path = Path.GetFullPath(Path.Combine(directory, stored));
            if (File.Exists(path)) return loaded && Path.IsPathRooted(stored) ? null : path;
            if (loaded) return null;
            throw new FileNotFoundException("Исполнитель не нашёл файл внешней ссылки: " + path, path);
        }
    }
}
