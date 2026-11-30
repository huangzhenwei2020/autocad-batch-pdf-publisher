using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using BatchPdfPublisher.Models;

namespace BatchPdfPublisher.Services
{
    internal sealed class ExternalCadBlockCapture
    {
        private ExternalCadBlockCapture(ObjectId definition, ObjectId reference, string name)
        { Definition = definition; Reference = reference; Name = name; }

        private readonly ObjectId Definition, Reference;
        internal readonly string Name;

        internal static List<ExternalCadBlockCapture> Find(Database source, IEnumerable<ObjectId> selection = null)
        {
            using (var read = source.TransactionManager.StartOpenCloseTransaction())
            {
                var blocks = new Dictionary<ObjectId, ExternalCadBlockCapture>();
                void Add(ObjectId id, ObjectId reference)
                {
                    if (id.IsNull || id.IsErased || blocks.ContainsKey(id)) return;
                    var block = (BlockTableRecord)read.GetObject(id, OpenMode.ForRead);
                    if (block.IsLayout || block.IsAnonymous || block.IsDependent || block.IsFromExternalReference
                        || block.IsFromOverlayReference || block.Name.StartsWith("*", StringComparison.Ordinal)
                        || !block.Cast<ObjectId>().Any()) return;
                    blocks.Add(id, new ExternalCadBlockCapture(id, reference, block.Name));
                }

                if (selection == null)
                {
                    var table = (BlockTable)read.GetObject(source.BlockTableId, OpenMode.ForRead);
                    var nested = new HashSet<ObjectId>();
                    var placed = new HashSet<ObjectId>();
                    var blockClass = RXObject.GetClass(typeof(BlockReference));
                    foreach (ObjectId id in table)
                    {
                        var definition = (BlockTableRecord)read.GetObject(id, OpenMode.ForRead);
                        if (definition.IsDependent || definition.IsFromExternalReference || definition.IsFromOverlayReference) continue;
                        var referenced = definition.IsLayout ? placed : nested;
                        foreach (ObjectId child in definition)
                        {
                            if (child.IsErased || !child.ObjectClass.IsDerivedFrom(blockClass)) continue;
                            var reference = (BlockReference)read.GetObject(child, OpenMode.ForRead);
                            var target = DefinitionOf(reference);
                            if (!target.IsNull && target != id) referenced.Add(target);
                        }
                    }
                    foreach (ObjectId id in table)
                        if (!nested.Contains(id) || placed.Contains(id)) Add(id, ObjectId.Null);
                }
                else
                {
                    var blockClass = RXObject.GetClass(typeof(BlockReference));
                    foreach (var id in selection)
                    {
                        if (id.IsNull || id.IsErased || !id.ObjectClass.IsDerivedFrom(blockClass)) continue;
                        var reference = (BlockReference)read.GetObject(id, OpenMode.ForRead);
                        Add(DefinitionOf(reference), id);
                    }
                }
                return blocks.Values.OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            }
        }

        private static ObjectId DefinitionOf(BlockReference reference) => reference.IsDynamicBlock
            ? reference.DynamicBlockTableRecord : reference.BlockTableRecord;

        internal Point3d OriginalBase(Database source)
        {
            using (var read = source.TransactionManager.StartOpenCloseTransaction())
                return Reference.IsNull ? ((BlockTableRecord)read.GetObject(Definition, OpenMode.ForRead)).Origin
                    : ((BlockReference)read.GetObject(Reference, OpenMode.ForRead)).Position;
        }

        internal List<DetailPreviewPrimitive> Preview(Database source)
        {
            using (var read = source.TransactionManager.StartOpenCloseTransaction())
            {
                var ids = Reference.IsNull ? ((BlockTableRecord)read.GetObject(Definition, OpenMode.ForRead)).Cast<ObjectId>() : new[] { Reference };
                return ExternalCadThumbnail.Capture(ids, read, compact: true);
            }
        }

        internal void Save(Database source, string folder, string name, string blockName, Vector3d offset)
        {
            name = ValidateFileName(name);
            blockName = ValidateBlockName(blockName);
            if (ExistingName(folder, name)) throw new InvalidOperationException("图库已有同名 DWG。");
            string version;
            using (var read = source.TransactionManager.StartOpenCloseTransaction())
            {
                var definition = (BlockTableRecord)read.GetObject(Definition, OpenMode.ForRead);
                var entities = Reference.IsNull ? definition.Cast<ObjectId>() : new[] { Reference };
                version = ExternalCadTianzhengVersion.Read(source, entities, read)?.VerifiedVersion;
            }
            ExternalCadLibrary.SaveDrawing(folder, name, copy =>
            {
                copy.Insunits = source.Insunits;
                var cloneId = Reference.IsNull ? Definition : Reference;
                var spaceId = SymbolUtilityServices.GetBlockModelSpaceId(copy);
                ObjectId cloned;
                using (var mapping = new IdMapping())
                {
                    source.WblockCloneObjects(new ObjectIdCollection(new[] { cloneId }), Reference.IsNull ? copy.BlockTableId : spaceId,
                        mapping, DuplicateRecordCloning.Replace, false);
                    cloned = mapping[cloneId].Value;
                }
                using (var write = copy.TransactionManager.StartTransaction())
                {
                    var block = Reference.IsNull ? InsertDefinition(write, spaceId, cloned)
                        : (BlockReference)write.GetObject(cloned, OpenMode.ForRead);
                    var definition = (BlockTableRecord)write.GetObject(DefinitionOf(block), OpenMode.ForRead);
                    if (definition.Name != blockName)
                    {
                        var table = (BlockTable)write.GetObject(copy.BlockTableId, OpenMode.ForRead);
                        if (table.Has(blockName) && table[blockName] != definition.ObjectId)
                            throw new InvalidOperationException("新块名与该 DWG 内的其他块重名，请换一个名称。");
                        definition.UpgradeOpen();
                        definition.Name = blockName;
                    }
                    var basis = block.Position + offset;
                    if (offset.Length > 0 && !block.IsDynamicBlock && !(block is MInsertBlock))
                        RebaseBlock(write, block, definition, basis);
                    copy.Insbase = basis;
                    write.Commit();
                }
                ExternalCadTianzhengVersion.Record(copy, version);
            });
        }

        private static BlockReference InsertDefinition(Transaction write, ObjectId spaceId, ObjectId definitionId)
        {
            var space = (BlockTableRecord)write.GetObject(spaceId, OpenMode.ForWrite);
            var block = new BlockReference(Point3d.Origin, definitionId);
            space.AppendEntity(block);
            write.AddNewlyCreatedDBObject(block, true);
            var definition = (BlockTableRecord)write.GetObject(definitionId, OpenMode.ForRead);
            foreach (ObjectId id in definition)
            {
                if (!(write.GetObject(id, OpenMode.ForRead) is AttributeDefinition attribute) || attribute.Constant) continue;
                var value = new AttributeReference();
                value.SetAttributeFromBlock(attribute, block.BlockTransform);
                value.TextString = attribute.TextString;
                block.AttributeCollection.AppendAttribute(value);
                write.AddNewlyCreatedDBObject(value, true);
            }
            return block;
        }

        private static void RebaseBlock(Transaction write, BlockReference block, BlockTableRecord definition, Point3d basis)
        {
            var origin = basis.TransformBy(block.BlockTransform.Inverse());
            var attributes = block.AttributeCollection.Cast<ObjectId>().ToDictionary(id => id,
                id => ((AttributeReference)write.GetObject(id, OpenMode.ForRead)).Position);
            if (!definition.IsWriteEnabled) definition.UpgradeOpen();
            if (!block.IsWriteEnabled) block.UpgradeOpen();
            definition.Origin = origin;
            block.Position = basis;
            foreach (var entry in attributes)
            {
                var attribute = (AttributeReference)write.GetObject(entry.Key, OpenMode.ForWrite);
                if (!attribute.Position.IsEqualTo(entry.Value))
                    attribute.TransformBy(Matrix3d.Displacement(entry.Value - attribute.Position));
            }
        }

        internal static string ValidateBlockName(string value)
        {
            var name = (value ?? "").Trim();
            try { SymbolUtilityServices.ValidateSymbolName(name, false); }
            catch (Autodesk.AutoCAD.Runtime.Exception) { throw new InvalidOperationException("请输入有效的 CAD 块名。"); }
            if (name.Length == 0) throw new InvalidOperationException("请输入有效的 CAD 块名。");
            return name;
        }

        internal static string ValidateFileName(string value)
        {
            var name = (value ?? "").Trim();
            if (name.EndsWith(ExternalCadLibrary.Suffix, StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - ExternalCadLibrary.Suffix.Length);
            else if (name.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 4);
            name = ExternalCadLibrary.ValidateName(name);
            if (ReservedWindowsName(name)) throw new InvalidOperationException("此名称由 Windows 保留，请更换保存名称。");
            return name;
        }

        private static bool ExistingName(string folder, string name) => File.Exists(Path.Combine(folder, name + ".dwg"))
            || File.Exists(Path.Combine(folder, name + ExternalCadLibrary.Suffix));

        internal static HashSet<string> ExistingNames(string folder)
        {
            return new HashSet<string>(Directory.EnumerateFiles(folder, "*.dwg").Select(Path.GetFileName)
                .Where(name => name.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase))
                .Select(name => name.EndsWith(ExternalCadLibrary.Suffix, StringComparison.OrdinalIgnoreCase)
                    ? name.Substring(0, name.Length - ExternalCadLibrary.Suffix.Length) : Path.GetFileNameWithoutExtension(name)),
                StringComparer.OrdinalIgnoreCase);
        }

        internal static string FileName(string name, ISet<string> used)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var stem = new string(name.Select(value => invalid.Contains(value) ? '_' : value).Take(80).ToArray()).Trim().TrimEnd('.').TrimEnd();
            if (stem.Length == 0) stem = "图块";
            if (ReservedWindowsName(stem))
                stem = "_" + stem.Substring(0, Math.Min(stem.Length, 79));
            var candidate = stem;
            for (var number = 2; !used.Add(candidate); number++)
            {
                var suffix = " (" + number + ")";
                candidate = stem.Substring(0, Math.Min(stem.Length, 80 - suffix.Length)) + suffix;
            }
            return candidate;
        }

        private static bool ReservedWindowsName(string name)
        {
            var prefix = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            return prefix == "CON" || prefix == "PRN" || prefix == "AUX" || prefix == "NUL"
                || (prefix.Length == 4 && (prefix.StartsWith("COM", StringComparison.Ordinal) || prefix.StartsWith("LPT", StringComparison.Ordinal))
                    && "123456789¹²³".IndexOf(prefix[3]) >= 0);
        }
    }
}
