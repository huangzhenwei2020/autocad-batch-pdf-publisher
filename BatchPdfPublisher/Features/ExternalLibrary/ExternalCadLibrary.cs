using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using BatchPdfPublisher.Models;

namespace BatchPdfPublisher.Services
{
    internal sealed class ExternalCadAsset
    {
        internal string Path, Name, Category;
        internal bool IsCollected => Path.EndsWith(ExternalCadLibrary.Suffix, StringComparison.OrdinalIgnoreCase);
        internal Point3d Base;
        internal Extents3d Bounds;
        internal UnitsValue Units;
        internal List<DetailPreviewPrimitive> Preview;
        internal List<DetailPreviewPrimitive> BrowsePreview;
        internal string Error;
        internal ExternalCadTianzhengVersion Tianzheng;
        internal string CachedTianzhengBadge, CachedTianzhengHint;
        internal string TianzhengBadge => Tianzheng?.Badge ?? (BrowsePreview == null && Preview == null ? CachedTianzhengBadge : null);
        internal string TianzhengHint => Tianzheng?.Hint ?? (BrowsePreview == null && Preview == null ? CachedTianzhengHint : null);
        internal bool HasNativeTitle;
        internal int BlockCount, LooseCount;
        internal long Size;
        internal DateTime LastWriteUtc;
    }

    internal static class ExternalCadLibrary
    {
        internal const string Suffix = ".wlblock.dwg";
        internal static string LocationFile => Path.Combine(UserDataPaths.RootDirectory, "external-cad-library.txt");

        internal static string ReadPickedName(ObjectId id)
        {
            using (var tr = id.Database.TransactionManager.StartOpenCloseTransaction())
                return ReadPickedName(tr.GetObject(id, OpenMode.ForRead) as Entity) ?? "";
        }

        internal static string ReadPickedName(Entity entity)
        {
            if (entity is DBText text) return NormalizePickedName(text.TextString);
            if (entity is MText mtext) return NormalizePickedName(mtext.Text);
            if (entity is MLeader leader && leader.ContentType == ContentType.MTextContent)
            {
                using (var content = leader.MText)
                    return NormalizePickedName(content?.Text);
            }
            if (entity == null) return null;

            var proxy = entity as ProxyEntity;
            var dxf = proxy?.OriginalDxfName ?? entity.GetRXClass().DxfName ?? "";
            if (!dxf.StartsWith("TCH_", StringComparison.OrdinalIgnoreCase)) return null;
            var isTitle = string.Equals(dxf, TianzhengTitleService.DrawingNameDxfName, StringComparison.OrdinalIgnoreCase);
            if (!isTitle && dxf.IndexOf("TEXT", StringComparison.OrdinalIgnoreCase) < 0
                && dxf.IndexOf("WORD", StringComparison.OrdinalIgnoreCase) < 0) return null;

            // Tianzheng titles expose name and scale as text when read as display geometry.
            // Avoid COM property probing and recursive native calls from the pick handler.
            var fragments = DetailLayoutService.ReadExplodedText(entity, maxDepth: 0, maxParts: 64)
                .Select(value => Regex.Replace(value ?? "", @"\s+", " ").Trim()).Where(value => value.Length > 0);
            var name = isTitle
                ? fragments.Where(value => !Regex.IsMatch(value, @"^(?:比例\s*[:：]?\s*)?1\s*[:：]\s*\d+(?:\.\d+)?$"))
                    .OrderByDescending(value => value.Length).FirstOrDefault()
                : string.Join(" ", fragments);
            return NormalizePickedName(name);
        }

        private static string NormalizePickedName(string value)
        {
            var text = Regex.Replace(DecodeCadTextSymbols(value), @"\s+", " ").Trim().TrimEnd('.').TrimEnd();
            // Preserve punctuation in the title using its full-width form where Windows disallows it in filenames.
            return Regex.Replace(text, @"[<>:""/\\|?*]", match => ((char)(match.Value[0] + 0xFEE0)).ToString());
        }

        internal static string DecodeCadTextSymbols(string value)
        {
            return Regex.Replace(value ?? "", @"%%[dpcou%]", match =>
            {
                switch (char.ToLowerInvariant(match.Value[2]))
                {
                    case 'd': return "°";
                    case 'p': return "±";
                    case 'c': return "Ø";
                    case '%': return "%";
                    default: return "";
                }
            }, RegexOptions.IgnoreCase);
        }

        internal static List<ExternalCadAsset> Read(string root)
        {
            if (!Directory.Exists(root)) return new List<ExternalCadAsset>();
            return Scan(root, "").OrderBy(asset => asset.Category, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(asset => asset.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        internal static List<ExternalCadAsset> ReadFolder(string root, string category) =>
            ScanFolder(Path.Combine(root, category), category)
                .OrderBy(asset => asset.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

        internal static List<string> ReadSubfolders(string root, string category) =>
            Directory.EnumerateDirectories(Path.Combine(root, category))
                .Where(path => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
                .Select(path => Path.Combine(category, Path.GetFileName(path)))
                .OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase).ToList();

        private static IEnumerable<ExternalCadAsset> Scan(string directory, string category)
        {
            foreach (var asset in ScanFolder(directory, category)) yield return asset;
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
                foreach (var asset in Scan(child, Path.Combine(category, Path.GetFileName(child)))) yield return asset;
            }
        }

        private static IEnumerable<ExternalCadAsset> ScanFolder(string directory, string category)
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.dwg"))
            {
                if (!string.Equals(Path.GetExtension(file), ".dwg", StringComparison.OrdinalIgnoreCase)) continue;
                var fileName = Path.GetFileName(file);
                var name = Path.GetFileNameWithoutExtension(fileName);
                // Save writes a staging drawing in the same folder before publishing its final name.
                if (name.Length == 33 && name[0] == '.' && Guid.TryParseExact(name.Substring(1), "N", out _)) continue;
                if (fileName.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase))
                    name = fileName.Substring(0, fileName.Length - Suffix.Length);
                var info = new FileInfo(file);
                if (!info.Exists) continue;
                yield return new ExternalCadAsset { Path = file, Name = name, Category = category, Size = info.Length, LastWriteUtc = info.LastWriteTimeUtc };
            }
        }

        internal static Database OpenDrawing(string path)
        {
            var database = new Database(false, true);
            try
            {
                database.ReadDwgFile(path, FileOpenMode.OpenForReadAndAllShare, false, "");
                database.CloseInput(true);
                return database;
            }
            catch { database.Dispose(); throw; }
        }

        internal static ObjectIdCollection Entities(Database db, Transaction transaction)
        {
            var table = (BlockTable)transaction.GetObject(db.BlockTableId, OpenMode.ForRead);
            var space = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
            return new ObjectIdCollection(space.Cast<ObjectId>().Where(id => !id.IsErased).ToArray());
        }

        internal static void LoadPreview(ExternalCadAsset asset)
        {
            if (asset.Preview != null) return;
            var file = new FileInfo(asset.Path);
            asset.Size = file.Length;
            asset.LastWriteUtc = file.LastWriteTimeUtc;
            using (var source = OpenDrawing(asset.Path))
                LoadPreview(asset, source);
        }

        internal static void LoadBrowsePreview(ExternalCadAsset asset)
        {
            if (asset.BrowsePreview != null) return;
            RequireSameDrawing(asset);
            using (var source = OpenDrawing(asset.Path))
            using (var transaction = source.TransactionManager.StartOpenCloseTransaction())
            {
                var ids = Entities(source, transaction);
                ReadAssetInfo(asset, source, ids, transaction);
                var preview = ExternalCadThumbnail.CaptureBrowse(ids.Cast<ObjectId>(), transaction, source.Extmin, source.Extmax);
                RequireSameDrawing(asset);
                asset.BrowsePreview = preview;
            }
        }

        internal static void LoadPreview(ExternalCadAsset asset, Database source)
        {
            RequireSameDrawing(asset);
            using (var transaction = source.TransactionManager.StartOpenCloseTransaction())
            {
                var ids = Entities(source, transaction);
                ReadAssetInfo(asset, source, ids, transaction);
                asset.Bounds = Measure(ids, transaction);
                var preview = ExternalCadThumbnail.Capture(ids.Cast<ObjectId>(), transaction);
                RequireSameDrawing(asset);
                asset.Preview = preview;
            }
        }

        private static void ReadAssetInfo(ExternalCadAsset asset, Database source, ObjectIdCollection ids, Transaction transaction)
        {
            asset.Base = source.Insbase;
            asset.Units = source.Insunits;
            asset.Tianzheng = ExternalCadTianzhengVersion.Read(source, ids.Cast<ObjectId>(), transaction);
            var blockType = RXObject.GetClass(typeof(BlockReference));
            var tableType = RXObject.GetClass(typeof(Table));
            asset.BlockCount = 0;
            asset.HasNativeTitle = false;
            foreach (ObjectId id in ids)
            {
                var type = id.ObjectClass;
                if (type == null) continue;
                if (type.IsDerivedFrom(blockType) && !type.IsDerivedFrom(tableType)) asset.BlockCount++;
                if (string.Equals(type.DxfName, TianzhengTitleService.DrawingNameDxfName, StringComparison.OrdinalIgnoreCase))
                    asset.HasNativeTitle = true;
            }
            asset.LooseCount = ids.Count - asset.BlockCount;
        }

        internal static bool IsBlockReference(DBObject entity) => entity is BlockReference && !(entity is Table);

        internal static void RequireSameDrawing(ExternalCadAsset asset)
        {
            var file = new FileInfo(asset.Path);
            if (!file.Exists || file.Length != asset.Size || file.LastWriteTimeUtc != asset.LastWriteUtc)
                throw new InvalidOperationException("“" + asset.Name + "”已变更，请刷新图库后重新插入。");
        }

        internal static bool NeedsBlockTransform(ObjectId id)
        {
            var kind = id.ObjectClass?.DxfName ?? "";
            return kind.Equals("ACAD_PROXY_ENTITY", StringComparison.OrdinalIgnoreCase)
                || kind.StartsWith("TCH_", StringComparison.OrdinalIgnoreCase)
                || kind.StartsWith("TARCH", StringComparison.OrdinalIgnoreCase)
                || kind.StartsWith("TWT", StringComparison.OrdinalIgnoreCase);
        }

        internal static Extents3d Measure(ObjectIdCollection ids, Transaction transaction)
        {
            Extents3d? bounds = null;
            foreach (ObjectId id in ids)
            {
                var entity = transaction.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity == null) continue;
                try
                {
                    var actual = entity.GeometricExtents;
                    if (!HasFiniteExtents(actual)) continue;
                    var combined = bounds ?? actual;
                    combined.AddExtents(actual);
                    if (HasFiniteExtents(combined)) bounds = combined;
                }
                catch (Autodesk.AutoCAD.Runtime.Exception ex) when (
                    ex.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.InvalidExtents || NeedsBlockTransform(id)) { }
            }
            return bounds ?? throw new InvalidOperationException("选中的对象没有可确定的图形边界。");
        }

        private static bool HasFiniteExtents(Extents3d extents)
        {
            bool ValidAxis(double minimum, double maximum)
            {
                var span = maximum - minimum;
                return span >= 0 && !double.IsInfinity(span);
            }
            return ValidAxis(extents.MinPoint.X, extents.MaxPoint.X)
                && ValidAxis(extents.MinPoint.Y, extents.MaxPoint.Y)
                && ValidAxis(extents.MinPoint.Z, extents.MaxPoint.Z);
        }

        internal static string CaptureFolder(string root, string category)
        {
            var folder = ExternalCadFolders.Normalize(root);
            ExternalCadFolders.RequireDirectory(folder, folder);
            foreach (var part in (category ?? "").Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
            {
                folder = Path.Combine(folder, ValidateName(part));
                if (Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("请选择实际的图库子文件夹。");
            }
            return folder;
        }

        internal static string Save(Database source, ObjectIdCollection ids, Point3d basePoint, string folder, string name)
        {
            return SaveDrawing(folder, name, copy =>
            {
                string verifiedVersion;
                using (var read = source.TransactionManager.StartOpenCloseTransaction())
                    verifiedVersion = ExternalCadTianzhengVersion.Read(source, ids.Cast<ObjectId>(), read)?.VerifiedVersion;
                copy.Insunits = source.Insunits;
                copy.Insbase = basePoint;
                using (var mapping = new IdMapping())
                    source.WblockCloneObjects(ids, SymbolUtilityServices.GetBlockModelSpaceId(copy), mapping, DuplicateRecordCloning.Replace, false);
                ExternalCadTianzhengVersion.Record(copy, verifiedVersion);
            });
        }

        internal static string SaveDrawing(string folder, string name, Action<Database> populate)
        {
            name = ValidateName(name);
            Directory.CreateDirectory(folder);
            var target = Path.Combine(folder, name + Suffix);
            if (File.Exists(target)) throw new InvalidOperationException("这个分类已有同名对象，请换一个名称。");
            var temp = Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".dwg");
            try
            {
                using (var copy = new Database(true, true))
                {
                    populate(copy);
                    copy.SaveAs(temp, DwgVersion.Current);
                }
                using (var saved = OpenDrawing(temp))
                using (var tr = saved.TransactionManager.StartOpenCloseTransaction())
                    if (Entities(saved, tr).Count == 0)
                        throw new InvalidOperationException("收录文件中没有可插入的图元，请重新选择。");
                File.Move(temp, target);
                return target;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        internal static string ValidateName(string value)
        {
            var name = (value ?? "").Trim();
            if (name.Length == 0 || name.Length > 80 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || name.EndsWith(".", StringComparison.Ordinal) || name == "." || name == "..")
                throw new InvalidOperationException("请输入有效的名称，长度不超过 80 个字符。");
            return name;
        }

        internal static double ToUnits(UnitsValue from, UnitsValue to) =>
            from == UnitsValue.Undefined || to == UnitsValue.Undefined || from == to ? 1d : UnitsConverter.GetConversionFactor(from, to);
    }
}
