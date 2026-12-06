using System;
using System.IO;
using System.Collections.Generic;
using EPDM.Interop.epdm;

namespace DWGToBundleTaskAddIn
{
    internal sealed class PdmPdfArchive : IPdfArchive
    {
        private readonly IEdmVault11 _vault;
        private readonly int _sourceId;
        internal PdmPdfArchive(IEdmVault11 vault, int sourceId) { _vault = vault; _sourceId = sourceId; }

        private const string Owners = "DWGToBundleTaskAddIn.PdfOwners";

        internal void RecordOwner(int pdfId)
        {
            var dictionary = _vault.GetDictionary(Owners, true);
            string owner = _sourceId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!dictionary.LongTestAndSetAt(pdfId, owner))
            {
                string current;
                if (!dictionary.LongGetAt(pdfId, out current) || current != owner)
                    throw new IOException("PDF уже принадлежит другому исходнику. ID PDF=" + pdfId);
            }
        }

        private void RequireOwner(IEdmFile5 file, ArchivePdf pdf)
        {
            var dictionary = _vault.GetDictionary(Owners, true);
            string owner;
            bool recorded = dictionary.LongGetAt(pdf.Id, out owner);
            var current = GetDrawingLabel(_sourceId);
            var matches = new Dictionary<int, string>();
            matches[_sourceId] = current;
            if (recorded && owner != _sourceId.ToString(System.Globalization.CultureInfo.InvariantCulture))
            {
                int previous;
                if (!int.TryParse(owner, out previous)) throw new IOException("Некорректный ID владельца PDF: " + owner);
                matches[previous] = GetDrawingLabel(previous);
            }
            var tree = file.GetReferenceTree(pdf.FolderId, pdf.Version);
            string sourceName = Path.GetFileNameWithoutExtension(((IEdmFile5)_vault.GetObject(EdmObjectType.EdmObject_File, _sourceId)).Name);
            if (tree != null)
            {
                string project = null;
                var pos = tree.GetFirstChildPosition(ref project, true, false, pdf.Version);
                while (pos != null && !pos.IsNull)
                {
                    var child = tree.GetNextChild(pos);
                    if (child == null) continue;
                    string ext = Path.GetExtension(child.Name);
                    if ((string.Equals(ext, ".dwg", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(ext, ".dxf", StringComparison.OrdinalIgnoreCase)) &&
                        string.Equals(Path.GetFileNameWithoutExtension(child.Name), sourceName, StringComparison.OrdinalIgnoreCase))
                        matches[child.FileID] = GetDrawingLabel(child.FileID);
                }
            }
            if (matches.Count > 1)
                throw new IOException("Несколько исходных чертежей претендуют на PDF " + pdf.LocalPath + ": " +
                    string.Join(", ", new List<string>(matches.Values).ToArray()));
            if (!recorded) RecordOwner(pdf.Id);
        }

        private string GetDrawingLabel(int id)
        {
            var file = _vault.GetObject(EdmObjectType.EdmObject_File, id) as IEdmFile5;
            if (file == null) return "ID " + id;
            var pos = file.GetFirstFolderPosition();
            return (pos == null || pos.IsNull ? file.Name : file.GetLocalPath(file.GetNextFolder(pos).ID)) + " | ID " + id;
        }

        public ArchivePdf Find(string output)
        {
            IEdmFolder5 folder;
            var file = _vault.GetFileFromPath(output, out folder);
            if (file == null) return null;
            file.Refresh();
            if (folder == null) throw new IOException("PDM не определил папку PDF.");
            return new ArchivePdf { Id = file.ID, FolderId = folder.ID, Version = file.CurrentVersion,
                Locked = file.IsLocked, LocalPath = file.GetLocalPath(folder.ID) };
        }

        public ArchivePdf Add(string output, string validatedPdf)
        {
            string directory = Path.GetDirectoryName(output);
            var parent = _vault.GetFolderFromPath(directory);
            if (parent == null)
            {
                var create = (IEdmBatchAdd)_vault.CreateUtility(EdmUtility.EdmUtil_BatchAdd);
                create.AddFolderPath(directory, 0);
                EdmFileInfo[] folders = null;
                CheckResults(create.CommitAdd(0, ref folders, 0, new EdmCallbackImpl()), folders);
                parent = _vault.GetFolderFromPath(directory);
            }
            if (parent == null || !parent.HasRightsEx(8)) throw new UnauthorizedAccessException("Нет прав добавить PDF в " + directory);
            PdfPublication.RequireFreeLocalPath(output);
            var add = (IEdmBatchAdd)_vault.CreateUtility(EdmUtility.EdmUtil_BatchAdd);
            add.AddFileFromPath(validatedPdf, parent.ID);
            EdmFileInfo[] added = null;
            CheckResults(add.CommitAdd(0, ref added, 0, new EdmCallbackImpl()), added);
            var result = Find(output);
            bool found = false;
            if (result != null && added != null)
                foreach (var item in added)
                    if (item.mlFileID == result.Id && item.mlFolderID == parent.ID) found = true;
            if (!found) throw new IOException("CommitAdd не подтвердил ожидаемый PDF: " + output);
            return result;
        }

        // IEdmBatchAdd.CommitAdd возвращает ЧИСЛО добавленных объектов (1 = успех),
        // а не код ошибки. Ошибкой является только отрицательный результат либо
        // ненулевой mhResult у конкретного элемента.
        private void CheckResults(int result, EdmFileInfo[] files)
        {
            if (result < 0) throw new IOException("Регистрация в архиве. " + SourcePdfStatus.PdmError(_vault, result));
            if (files != null)
                foreach (var file in files)
                    if (file.mhResult != 0) throw new IOException("Регистрация файла ID=" + file.mlFileID + ". " + SourcePdfStatus.PdmError(_vault, file.mhResult));
        }

        private IEdmFile5 Get(ArchivePdf pdf)
        {
            var file = _vault.GetObject(EdmObjectType.EdmObject_File, pdf.Id) as IEdmFile5;
            if (file == null) throw new IOException("PDF больше не найден в PDM: ID=" + pdf.Id);
            file.Refresh();
            return file;
        }

        // Разрегистрировать существующий файл: IEdmFile5.LockFile.
        public void UnregisterForEditing(ArchivePdf pdf)
        {
            var file = Get(pdf);
            if (file.IsLocked || file.CurrentVersion != pdf.Version) throw new IOException("PDF занят или изменился перед обновлением.");
            RequireOwner(file, pdf);
            // LockFile does not guarantee that this agent already has the latest bytes.
            object version = 0;
            object folder = pdf.FolderId;
            file.GetFileCopy(0, ref version, ref folder, (int)EdmGetFlag.EdmGet_Simple, "");
            file.LockFile(pdf.FolderId, 0);
        }
        // Зарегистрировать новую версию того же ID: IEdmFile5.UnlockFile.
        public void RegisterEditedFile(ArchivePdf pdf) { Get(pdf).UnlockFile(0, "DWG->PDF: проверенный PDF", (int)EdmUnlockFlag.EdmUnlock_ForceUnlock, null); }
        public void CancelUnregistration(ArchivePdf pdf) { Get(pdf).UndoLockFile(0, true); }
        public void ReadVersion(ArchivePdf pdf, string destination)
        {
            object version = pdf.Version;
            object directory = Path.GetDirectoryName(destination) + Path.DirectorySeparatorChar;
            Get(pdf).GetFileCopy(0, ref version, ref directory, (int)EdmGetFlag.EdmGet_Simple, Path.GetFileName(destination));
        }
    }
}
