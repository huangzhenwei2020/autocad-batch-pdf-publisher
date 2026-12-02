using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Views;

namespace BatchPdfPublisher.Services
{
    public sealed class FrameProjectScanIssue
    {
        public string FilePath { get; set; }
        public string BlockName { get; set; }
        public string DuplicateTags { get; set; }
        public string DisplayText => System.IO.Path.GetFileName(FilePath) + " / " + BlockName + "：" + DuplicateTags;
        public override string ToString() => DisplayText;
    }

    public sealed class FrameProjectScanReport
    {
        public int ScannedFiles { get; set; }
        public int MatchingFiles { get; set; }
        public int VariantCount { get; set; }
        public List<FrameProjectScanIssue> Issues { get; } = new List<FrameProjectScanIssue>();
        public List<string> Failures { get; } = new List<string>();
        public string Summary => "已扫描 " + ScannedFiles + " 个工程 CAD；" + MatchingFiles + " 个文件含同名图块；识别到 " + VariantCount + " 个版本；重复 TAG " + Issues.Count + " 处" + (Failures.Count > 0 ? "；读取失败 " + Failures.Count + " 个" : string.Empty) + "。";
    }

    public sealed class FrameRegistrationService
    {
        internal void PickAndRegister(Document document)
        {
            var options = new PromptEntityOptions("\n请选择要登记的图框图块: ");
            options.SetRejectMessage("\n请选择一个图块参照。");
            options.AddAllowedClass(typeof(BlockReference), true);
            var result = document.Editor.GetEntity(options);
            if (result.Status == PromptStatus.OK) Register(document, result.ObjectId);
        }

        public void Register(Document document, ObjectId objectId)
        {
            var context = ReadReference(document, objectId);
            if (context == null) return;
            if (!ConfirmUniqueAttributeTags(document, context)) return;

            var store = new PublishPlanStore();
            var frames = store.LoadFrames();
            var sameName = frames.Where(x => x.MatchesBlockName(context.BlockName)).ToList();
            var sameVariant = sameName.FirstOrDefault(x => FrameIdentityService.IsSameVariant(x, context.AttributeTagSignature, context.DefinitionSignature, context.AspectRatio));
            if (sameVariant != null)
            {
                var templatePath = UserDataPaths.ResolveFromRoot(sameVariant.TemplateRelativePath);
                if (string.IsNullOrWhiteSpace(templatePath) || !System.IO.File.Exists(templatePath))
                {
                    string legacyTemplateError;
                    if (!FrameTemplateStore.TrySave(document, objectId, sameVariant, out legacyTemplateError))
                    { MessageBox.Show("无法为旧登记补建便携图框模板。\r\n" + legacyTemplateError, "登记图框", MessageBoxButton.OK, MessageBoxImage.Warning); return; }
                    store.SaveFrames(frames);
                    MessageBox.Show("已为旧登记补建系统图框模板。之后可以直接插入此图框。", "登记图框", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                MessageBox.Show("图块“" + context.BlockName + "”的这个版本已经登记。请在图框登记窗口中选择对应项修改。", "重复图框", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (sameName.Count > 0 && MessageBox.Show("已存在同名图框，但当前图块的属性或几何定义不同。是否把它登记为同名图块的另一个版本？", "同名图框版本", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;

            var definition = ShowDialog(document, context, null, out _);
            if (definition == null) return;
            string templateError;
            if (!FrameTemplateStore.TrySave(document, objectId, definition, out templateError))
            {
                MessageBox.Show("图框登记未保存：无法生成便携图框模板。\r\n" + templateError, "登记图框", MessageBoxButton.OK, MessageBoxImage.Warning); return;
            }
            frames.Add(definition);
            store.SaveFrames(frames);
            MessageBox.Show(FrameLayoutRangeService.HasValidRange(definition) ? "图框及排版范围登记成功。" : "图框登记成功；排版范围尚未写入。", "登记图框", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        public void Edit(Document document, FrameDefinition existing) =>
            EditRegistration(document, existing, updateCompany: false);

        internal void EditRegistration(Document document, FrameDefinition existing, bool updateCompany)
        {
            if (document == null || existing == null) return;
            var companyAlias = FrameIdentityService.CompanyBlockAlias(existing);
            if (existing.IsCompanyFrame && !updateCompany)
            {
                existing = existing.Copy();
                existing.IsCompanyFrame = false;
                existing.CompanyName = null;
                existing.RegistrationId = null;
                existing.TemplateRelativePath = null;
            }
            FrameContext context;
            using (document.LockDocument()) context = FindReference(document, existing, companyAlias);
            if (!ConfirmUniqueAttributeTags(document, context)) return;
            var definition = ShowDialog(document, context, existing, out var rangeUpdated);
            if (definition == null) return;
            definition.TemplateRelativePath = existing.TemplateRelativePath;

            var store = new PublishPlanStore();
            if (existing.IsCompanyFrame)
            {
                SaveWithBlockRename(document, existing, definition, context.ReferenceId,
                    () => store.ReplaceCompanyFrameRegistration(existing, definition, rangeUpdated));
                MessageBox.Show("公司图框登记已保存。", "修改图框登记", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var reuseTemplate = FrameTemplatePaths.ExistingSnapshot(existing) != null
                && !string.IsNullOrWhiteSpace(existing.DefinitionSignature)
                && string.Equals(existing.DefinitionSignature, context.DefinitionSignature, StringComparison.Ordinal);
            SaveWithBlockRename(document, existing, definition, context.ReferenceId, () =>
            {
                var frames = store.LoadFrames();
                var index = frames.FindIndex(x => !string.IsNullOrWhiteSpace(existing.RegistrationId) && string.Equals(x.RegistrationId, existing.RegistrationId, StringComparison.OrdinalIgnoreCase));
                if (index < 0) index = frames.FindIndex(x => ReferenceMatchesLegacy(x, existing));
                if (!string.Equals(existing.BlockName, definition.BlockName, StringComparison.OrdinalIgnoreCase) &&
                    frames.Where((item, position) => position != index).Any(item =>
                        string.Equals(item.BlockName, definition.BlockName, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("本项目已存在名为「" + definition.BlockName + "」的图框。");
                if (!context.ReferenceId.IsNull && !reuseTemplate &&
                    !FrameTemplateStore.TrySave(document, context.ReferenceId, definition, out var templateError))
                    throw new InvalidOperationException("无法更新图框模板：" + templateError);
                if (index < 0) frames.Add(definition);
                else frames[index] = definition;
                store.SaveFrames(frames);
            });
            MessageBox.Show(rangeUpdated ? "图框登记和排版范围已保存。" : "图框登记已保存。", "修改图框登记", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private static void SaveWithBlockRename(Document document, FrameDefinition existing, FrameDefinition definition,
            ObjectId referenceId, Action save)
        {
            if (string.Equals(existing.BlockName, definition.BlockName, StringComparison.Ordinal))
            {
                save();
                return;
            }
            definition.PreviousBlockNames = (existing.PreviousBlockNames ?? new List<string>()).Concat(new[] { existing.BlockName })
                .Where(name => !string.IsNullOrWhiteSpace(name) && !string.Equals(name, definition.BlockName, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            using (document.LockDocument())
            using (var transaction = document.Database.TransactionManager.StartTransaction())
            {
                var recordId = RenameTarget(document, transaction, referenceId, definition.BlockName);
                if (!recordId.IsNull)
                {
                    var record = (BlockTableRecord)transaction.GetObject(recordId, OpenMode.ForWrite);
                    record.Name = definition.BlockName;
                }
                save();
                transaction.Commit();
            }
        }

        private static ObjectId RenameTarget(Document document, Transaction transaction, ObjectId referenceId, string name)
        {
            var table = (BlockTable)transaction.GetObject(document.Database.BlockTableId, OpenMode.ForRead);
            var recordId = ObjectId.Null;
            if (!referenceId.IsNull)
            {
                var reference = (BlockReference)transaction.GetObject(referenceId, OpenMode.ForRead);
                recordId = reference.IsDynamicBlock ? reference.DynamicBlockTableRecord : reference.BlockTableRecord;
            }
            if (table.Has(name) && table[name] != recordId)
                throw new InvalidOperationException("当前图纸已存在名为「" + name + "」的图块。");
            return recordId;
        }

        private static void ValidateBlockRename(Document document, FrameDefinition existing, ObjectId referenceId, string name)
        {
            try { SymbolUtilityServices.ValidateSymbolName(name, false); }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            { throw new ArgumentException("「" + name + "」不是有效的 CAD 图块名称。"); }
            var store = new PublishPlanStore();
            var registrations = existing.IsCompanyFrame
                ? store.LoadCompanyFrameLibraries().Where(library => library.Name == existing.CompanyName)
                    .SelectMany(library => library.Frames)
                : store.LoadFrames();
            if (!string.Equals(existing.BlockName, name, StringComparison.OrdinalIgnoreCase) && registrations.Any(frame =>
                string.Equals(frame.BlockName, name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("当前图框库已存在名为「" + name + "」的登记。");
            using (document.LockDocument())
            using (var transaction = document.Database.TransactionManager.StartOpenCloseTransaction())
                RenameTarget(document, transaction, referenceId, name);
        }

        private static FrameDefinition ShowDialog(Document document, FrameContext context, FrameDefinition existing, out bool rangeUpdated)
        {
            rangeUpdated = false;
            var dialog = new FrameRegistrationWindow(existing?.BlockName ?? context.BlockName, context.Guess, context.Attributes, existing,
                context.AttributeTagSignature, context.DefinitionSignature, context.AspectRatio,
                () => ScanProjectCadFiles(document, context.BlockName),
                name => ValidateBlockRename(document, existing, context.ReferenceId, name));
            var accepted = Autodesk.AutoCAD.ApplicationServices.Application.ShowModalWindow(dialog) == true;
            if (dialog.RequestedIssues.Count > 0) ScheduleIssueAction(dialog.RequestedIssues, dialog.OpenAllRequested);
            if (!accepted) return null;
            if (dialog.PickLayoutRangeRequested)
            {
                try
                {
                    var rangeFrame = dialog.Definition.Copy();
                    rangeFrame.BlockName = existing?.BlockName ?? context.BlockName;
                    rangeUpdated = PromptLayoutRange(document, rangeFrame);
                    if (rangeUpdated)
                        FrameLayoutRangeService.SetRange(dialog.Definition, rangeFrame.LayoutLeftMargin, rangeFrame.LayoutRightMargin,
                            rangeFrame.LayoutTopMargin, rangeFrame.LayoutBottomMargin);
                }
                catch (Exception exception) { MessageBox.Show("排版范围未写入：" + exception.Message, "登记图框", MessageBoxButton.OK, MessageBoxImage.Warning); }
            }
            return dialog.Definition;
        }

        private static bool PromptLayoutRange(Document document, FrameDefinition definition)
        {
            if (document == null || definition == null) return false;
            var anchor = DetailLayoutService.InsertFrameForRange(document, definition, 1);
            if (anchor == null) return false;
            var selected = DetailLayoutService.PromptLayoutRange(document, definition, 1, anchor, new DetailLayoutOptions());
            if (selected == null) return false;
            FrameLayoutRangeService.SetRange(definition, selected.LeftMargin, selected.RightMargin, selected.TopMargin, selected.BottomMargin);
            document.Editor.WriteMessage("\n已记录图框排版范围：" + FrameLayoutRangeService.Describe(definition) + "。\n");
            return true;
        }

        private static FrameProjectScanReport ScanProjectCadFiles(Document currentDocument, string blockName)
        {
            var report = new FrameProjectScanReport();
            var project = new PublishPlanStore().GetActiveProject();
            var paths = new HashSet<string>((project?.CadFiles ?? new List<string>()).Where(x => !string.IsNullOrWhiteSpace(x)), StringComparer.OrdinalIgnoreCase);
            var currentPath = SafeDocumentPath(currentDocument);
            if (!string.IsNullOrWhiteSpace(currentPath)) paths.Add(currentPath);
            var signatures = new HashSet<string>(StringComparer.Ordinal);
            foreach (var path in paths)
            {
                try
                {
                    var open = FindOpenDocument(path);
                    FrameFileScan scan;
                    if (open != null)
                    {
                        if (ReferenceEquals(open, Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument)) scan = ScanDatabase(open.Database, path, blockName);
                        else using (open.LockDocument()) scan = ScanDatabase(open.Database, path, blockName);
                    }
                    else
                    {
                        if (!System.IO.File.Exists(path)) { report.Failures.Add(System.IO.Path.GetFileName(path) + "：文件不存在"); continue; }
                        using (var database = new Database(false, true))
                        {
                            database.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, true, string.Empty);
                            scan = ScanDatabase(database, path, blockName);
                        }
                    }
                    report.ScannedFiles++;
                    if (scan.Found) report.MatchingFiles++;
                    foreach (var signature in scan.Signatures) signatures.Add(signature);
                    foreach (var issue in scan.Issues)
                        if (!report.Issues.Any(x => string.Equals(x.FilePath, issue.FilePath, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(x.BlockName, issue.BlockName, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(x.DuplicateTags, issue.DuplicateTags, StringComparison.OrdinalIgnoreCase))) report.Issues.Add(issue);
                }
                catch (Exception exception) { report.Failures.Add(System.IO.Path.GetFileName(path) + "：" + exception.Message); }
            }
            report.VariantCount = signatures.Count;
            return report;
        }

        private static FrameFileScan ScanDatabase(Database database, string path, string blockName)
        {
            var result = new FrameFileScan();
            using (var transaction = database.TransactionManager.StartTransaction())
            {
                var blockTable = transaction.GetObject(database.BlockTableId, OpenMode.ForRead) as BlockTable;
                if (blockTable == null) return result;
                foreach (ObjectId recordId in blockTable)
                {
                    var space = transaction.GetObject(recordId, OpenMode.ForRead) as BlockTableRecord;
                    if (space == null || !space.IsLayout) continue;
                    foreach (ObjectId id in space)
                    {
                        BlockReference reference;
                        try { reference = transaction.GetObject(id, OpenMode.ForRead, false) as BlockReference; } catch { continue; }
                        if (reference == null) continue;
                        BlockTableRecord definition;
                        try { definition = transaction.GetObject(reference.IsDynamicBlock ? reference.DynamicBlockTableRecord : reference.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord; } catch { continue; }
                        if (definition == null || !string.Equals(definition.Name, blockName, StringComparison.OrdinalIgnoreCase)) continue;
                        result.Found = true;
                        var definitionCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        foreach (ObjectId entityId in definition)
                        {
                            AttributeDefinition attributeDefinition;
                            try { attributeDefinition = transaction.GetObject(entityId, OpenMode.ForRead, false) as AttributeDefinition; } catch { continue; }
                            if (attributeDefinition == null || string.IsNullOrWhiteSpace(attributeDefinition.Tag)) continue;
                            var definitionTag = attributeDefinition.Tag.Trim();
                            definitionCounts[definitionTag] = definitionCounts.TryGetValue(definitionTag, out var definitionCount) ? definitionCount + 1 : 1;
                        }
                        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                        foreach (ObjectId attributeId in reference.AttributeCollection)
                        {
                            AttributeReference attribute;
                            try { attribute = transaction.GetObject(attributeId, OpenMode.ForRead, false) as AttributeReference; } catch { continue; }
                            if (attribute == null || string.IsNullOrWhiteSpace(attribute.Tag)) continue;
                            var tag = attribute.Tag.Trim(); counts[tag] = counts.TryGetValue(tag, out var count) ? count + 1 : 1;
                        }
                        var duplicateTags = counts.Where(x => x.Value > 1).Select(x => x.Key)
                            .Concat(definitionCounts.Where(x => x.Value > 1).Select(x => x.Key))
                            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
                        if (duplicateTags.Count > 0) result.Issues.Add(new FrameProjectScanIssue { FilePath = path, BlockName = blockName, DuplicateTags = string.Join("、", duplicateTags) });
                        var attributeSignature = FrameIdentityService.AttributeSignature(counts.Keys);
                        result.Signatures.Add(FrameIdentityService.DefinitionSignature(reference, transaction) + "|" + attributeSignature);
                    }
                }
            }
            return result;
        }

        private static Document FindOpenDocument(string path)
        {
            var full = NormalizePath(path);
            var documents = new List<Document>();
            foreach (Document document in Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager)
            {
                documents.Add(document);
                if (string.Equals(NormalizePath(SafeDocumentPath(document)), full, StringComparison.OrdinalIgnoreCase)) return document;
            }
            // Some vertical products report a document name while the project
            // remembers its resolved path. A unique file-name match still refers
            // to the already open database and avoids a second ReadDwgFile call.
            var fileName = System.IO.Path.GetFileName(path ?? string.Empty);
            var sameNames = documents.Where(x => string.Equals(System.IO.Path.GetFileName(SafeDocumentPath(x)), fileName, StringComparison.OrdinalIgnoreCase)).ToList();
            return sameNames.Count == 1 ? sameNames[0] : null;
        }

        private static string SafeDocumentPath(Document document)
        {
            try { return string.IsNullOrWhiteSpace(document?.Database?.Filename) ? document?.Name : document.Database.Filename; }
            catch { return string.Empty; }
        }

        private static string NormalizePath(string path)
        {
            try { return System.IO.Path.GetFullPath((path ?? string.Empty).Trim()); }
            catch { return (path ?? string.Empty).Trim(); }
        }

        private static void ScheduleIssueAction(IList<FrameProjectScanIssue> issues, bool openAll)
        {
            if (issues == null || issues.Count == 0) return;
            EventHandler handler = null;
            handler = (sender, args) =>
            {
                Autodesk.AutoCAD.ApplicationServices.Application.Idle -= handler;
                try
                {
                    var targets = (openAll ? issues : issues.Take(1)).GroupBy(x => NormalizePath(x.FilePath), StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList();
                    Document first = null;
                    foreach (var issue in targets)
                    {
                        var document = FindOpenDocument(issue.FilePath);
                        if (document == null && System.IO.File.Exists(issue.FilePath)) document = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.Open(issue.FilePath, false);
                        if (first == null) first = document;
                    }
                    var selected = issues[0];
                    var editDocument = FindOpenDocument(selected.FilePath) ?? first;
                    if (editDocument != null)
                    {
                        Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument = editDocument;
                        Autodesk.AutoCAD.ApplicationServices.Application.ShowModalDialog(new AttributeDefinitionEditorForm(editDocument, selected.BlockName));
                    }
                }
                catch (Exception exception) { Autodesk.AutoCAD.ApplicationServices.Application.ShowAlertDialog("打开问题图框失败：" + exception.Message); }
            };
            Autodesk.AutoCAD.ApplicationServices.Application.Idle += handler;
        }

        private sealed class FrameFileScan
        {
            public bool Found { get; set; }
            public HashSet<string> Signatures { get; } = new HashSet<string>(StringComparer.Ordinal);
            public List<FrameProjectScanIssue> Issues { get; } = new List<FrameProjectScanIssue>();
        }

        private static FrameContext FindReference(Document document, FrameDefinition existing, string companyAlias)
        {
            using (var transaction = document.Database.TransactionManager.StartTransaction())
            {
                var blockTable = (BlockTable)transaction.GetObject(document.Database.BlockTableId, OpenMode.ForRead);
                var blockReferenceClass = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(BlockReference));
                foreach (ObjectId spaceId in blockTable)
                {
                    var space = (BlockTableRecord)transaction.GetObject(spaceId, OpenMode.ForRead);
                    if (!space.IsLayout) continue;
                    foreach (ObjectId id in space)
                    {
                        if (!id.ObjectClass.IsDerivedFrom(blockReferenceClass)) continue;
                        var reference = (BlockReference)transaction.GetObject(id, OpenMode.ForRead);
                        var recordId = reference.IsDynamicBlock ? reference.DynamicBlockTableRecord : reference.BlockTableRecord;
                        var record = (BlockTableRecord)transaction.GetObject(recordId, OpenMode.ForRead);
                        if (!existing.MatchesBlockName(record.Name) &&
                            !string.Equals(record.Name, companyAlias, StringComparison.OrdinalIgnoreCase)) continue;
                        var candidate = CreateContext(reference, record.Name, transaction); candidate.ReferenceId = reference.ObjectId;
                        if (FrameIdentityService.IsSameVariant(existing, candidate.AttributeTagSignature, candidate.DefinitionSignature, candidate.AspectRatio)) return candidate;
                    }
                }
            }

            return new FrameContext
            {
                BlockName = existing.BlockName,
                Guess = new FrameSizeGuess
                {
                    PaperSize = existing.PaperSize,
                    Extension = existing.Extension,
                    PaperOrientation = PaperSizeCatalog.DefaultOrientation(existing.PaperSize),
                    PrintScale = string.IsNullOrWhiteSpace(existing.DefaultPrintScale) ? "1:1" : existing.DefaultPrintScale,
                    MeasuredSize = "当前图中未找到该图块实例"
                },
                Attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            };
        }

        private static FrameContext ReadReference(Document document, ObjectId objectId)
        {
            using (var transaction = document.Database.TransactionManager.StartTransaction())
            {
                var reference = transaction.GetObject(objectId, OpenMode.ForRead) as BlockReference;
                if (reference == null) return null;
                var record = (BlockTableRecord)transaction.GetObject(reference.DynamicBlockTableRecord, OpenMode.ForRead);
                var context = CreateContext(reference, record.Name, transaction); context.ReferenceId = reference.ObjectId; return context;
            }
        }

        private static FrameContext CreateContext(BlockReference reference, string blockName, Transaction transaction)
        {
            var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var tagCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (ObjectId id in reference.AttributeCollection)
            {
                var attribute = transaction.GetObject(id, OpenMode.ForRead) as AttributeReference;
                if (attribute == null || string.IsNullOrWhiteSpace(attribute.Tag)) continue;
                var tag = attribute.Tag.Trim();
                tagCounts[tag] = tagCounts.TryGetValue(tag, out var count) ? count + 1 : 1;
                if (!attributes.ContainsKey(tag)) attributes[tag] = attribute.TextString;
            }
            var definitionCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var definition = transaction.GetObject(reference.IsDynamicBlock ? reference.DynamicBlockTableRecord : reference.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
            if (definition != null)
            {
                foreach (ObjectId id in definition)
                {
                    var attribute = transaction.GetObject(id, OpenMode.ForRead, false) as AttributeDefinition;
                    if (attribute == null || string.IsNullOrWhiteSpace(attribute.Tag)) continue;
                    var tag = attribute.Tag.Trim();
                    definitionCounts[tag] = definitionCounts.TryGetValue(tag, out var count) ? count + 1 : 1;
                    if (!attributes.ContainsKey(tag)) attributes[tag] = attribute.TextString;
                }
            }
            var scaleTags = new[] { "比例", "SCALE", "PRINTSCALE" };
            var knownScale = attributes.FirstOrDefault(x => scaleTags.Any(tag => string.Equals(tag, x.Key, StringComparison.OrdinalIgnoreCase))).Value;
            return new FrameContext
            {
                BlockName = blockName,
                Guess = FrameSizeDetector.Guess(reference.GeometricExtents, knownScale, blockName),
                Attributes = attributes,
                AttributeTagSignature = FrameIdentityService.AttributeSignature(attributes.Keys),
                DefinitionSignature = FrameIdentityService.DefinitionSignature(reference, transaction),
                AspectRatio = FrameIdentityService.AspectRatio(reference.GeometricExtents),
                DuplicateAttributeTags = tagCounts.Where(x => x.Value > 1).Select(x => x.Key)
                    .Concat(definitionCounts.Where(x => x.Value > 1).Select(x => x.Key))
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList()
            };
        }

        private static bool ConfirmUniqueAttributeTags(Document document, FrameContext context)
        {
            if (context?.DuplicateAttributeTags == null || context.DuplicateAttributeTags.Count == 0) return true;
            var tags = string.Join("、", context.DuplicateAttributeTags);
            var message = "图框“" + context.BlockName + "”中存在重复的属性标记：" + tags
                + "。\r\n\r\n同一个图块中的每个属性 TAG 必须唯一，否则扫描时无法判断应读取哪一个。"
                + "请在块编辑器中修改其中一个属性定义的 TAG，然后执行 ATTSYNC 同步现有图块。\r\n\r\n是否现在打开这个图块的块编辑器？";
            if (MessageBox.Show(message, "图框属性标记重复", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            {
                var name = (context.BlockName ?? string.Empty).Replace("\"", "\"\"");
                document.SendStringToExecute("_.BEDIT \"" + name + "\" ", true, false, false);
            }
            return false;
        }

        public bool RegisterCreated(Document document, ObjectId objectId, string note, out string error)
        {
            error = null;
            try
            {
                var context = ReadReference(document, objectId);
                if (context == null) { error = "无法读取刚创建的图框块实例。"; return false; }
                if (context.DuplicateAttributeTags.Count > 0)
                {
                    error = "图框中存在重复属性 TAG：" + string.Join("、", context.DuplicateAttributeTags);
                    return false;
                }
                var definition = new FrameDefinition
                {
                    RegistrationId = Guid.NewGuid().ToString("N"),
                    BlockName = context.BlockName,
                    AttributeTagSignature = context.AttributeTagSignature,
                    DefinitionSignature = context.DefinitionSignature,
                    ReferenceAspectRatio = context.AspectRatio,
                    PaperSize = context.Guess.PaperSize,
                    Extension = context.Guess.Extension,
                    PaperOrientation = PaperSizeCatalog.DefaultOrientation(context.Guess.PaperSize),
                    Note = note,
                    BuildingAttributeTag = MatchAttributeTag(context.Attributes.Keys, "子项目名称", "楼栋", "BUILDING", "栋号", "SUBPROJECT", "SUBPROJECTNAME") ?? "子项目名称",
                    SheetNumberAttributeTag = MatchAttributeTag(context.Attributes.Keys, "图号", "SHEETNO", "SHEET_NO", "DRAWINGNO", "DRAWING_NO") ?? "图号",
                    PageNumberAttributeTag = FramePageNumber.FindTag(context.Attributes.Keys),
                    SheetNameAttributeTag = MatchAttributeTag(context.Attributes.Keys, "图名", "图纸名称", "SHEETNAME", "SHEET_NAME", "DRAWINGNAME", "DRAWING_NAME") ?? "图名",
                    PrintScaleAttributeTag = MatchAttributeTag(context.Attributes.Keys, "比例", "SCALE", "PRINTSCALE", "PRINT_SCALE") ?? "比例",
                    DefaultPrintScale = context.Guess.PrintScale
                };
                var store = new PublishPlanStore();
                if (!FrameTemplateStore.TrySave(document, objectId, definition, out error)) return false;
                var frames = store.LoadFrames();
                frames.RemoveAll(x => string.Equals(x.BlockName, definition.BlockName, StringComparison.OrdinalIgnoreCase)
                    && FrameIdentityService.IsSameVariant(x, definition.AttributeTagSignature, definition.DefinitionSignature, definition.ReferenceAspectRatio));
                frames.Add(definition);
                store.SaveFrames(frames);
                return true;
            }
            catch (Exception exception) { error = exception.Message; return false; }
        }

        private static bool ReferenceMatchesLegacy(FrameDefinition left, FrameDefinition right) =>
            string.Equals(left.BlockName, right.BlockName, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.PaperSize, right.PaperSize, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.Extension, right.Extension, StringComparison.OrdinalIgnoreCase)
            && string.Equals(left.Note, right.Note, StringComparison.OrdinalIgnoreCase);

        private static string MatchAttributeTag(IEnumerable<string> tags, params string[] aliases)
        {
            var available = (tags ?? Enumerable.Empty<string>()).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            foreach (var alias in aliases)
            {
                var exact = available.FirstOrDefault(tag => string.Equals(alias, tag, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }
            foreach (var alias in aliases)
            {
                var normalizedAlias = NormalizeAttributeTag(alias);
                var normalized = available.FirstOrDefault(tag => string.Equals(normalizedAlias, NormalizeAttributeTag(tag), StringComparison.OrdinalIgnoreCase));
                if (normalized != null) return normalized;
            }
            return null;
        }

        private static string NormalizeAttributeTag(string value)
        {
            return new string((value ?? string.Empty).Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        }

        private sealed class FrameContext
        {
            public ObjectId ReferenceId { get; set; } = ObjectId.Null;
            public string BlockName { get; set; }
            public FrameSizeGuess Guess { get; set; }
            public IDictionary<string, string> Attributes { get; set; }
            public string AttributeTagSignature { get; set; }
            public string DefinitionSignature { get; set; }
            public double AspectRatio { get; set; }
            public List<string> DuplicateAttributeTags { get; set; } = new List<string>();
        }
    }
}
