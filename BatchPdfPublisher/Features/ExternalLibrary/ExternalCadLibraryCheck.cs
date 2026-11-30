using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using BatchPdfPublisher.Models;

namespace BatchPdfPublisher.Services
{
    internal static class ExternalCadLibraryCheck
    {
        internal static void Run(Document doc)
        {
            var root = Environment.GetEnvironmentVariable("WANLUO_EXTERNAL_LIBRARY_QA_ROOT");
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
                throw new InvalidOperationException("此检查需要独立测试目录和临时图纸。");
            var db = doc.Database;
            CheckPickedNames();
            ObjectId first, block, layerId;
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var table = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                var layers = (LayerTable)tr.GetObject(db.LayerTableId, OpenMode.ForWrite);
                var lineLayer = new LayerTableRecord
                {
                    Name = "WL_EXTERNAL_FIXTURE_COLOR",
                    Color = Autodesk.AutoCAD.Colors.Color.FromRgb(231, 69, 38)
                };
                layerId = layers.Add(lineLayer);
                tr.AddNewlyCreatedDBObject(lineLayer, true);
                first = Add(space, tr, new Line(new Point3d(100, 100, 0), new Point3d(6140, 4500, 0))
                    { LayerId = layerId, ColorIndex = 256 });
                var definition = new BlockTableRecord { Name = "WL_EXTERNAL_FIXTURE_BLOCK" };
                var definitionId = table.Add(definition);
                tr.AddNewlyCreatedDBObject(definition, true);
                Add(definition, tr, new Line(Point3d.Origin, new Point3d(1000, 500, 0)) { ColorIndex = 0 });
                var reference = new BlockReference(new Point3d(100, 300, 0), definitionId)
                    { Color = Autodesk.AutoCAD.Colors.Color.FromRgb(48, 182, 107) };
                block = Add(space, tr, reference);
                var attribute = new AttributeReference { Tag = "TEST", TextString = "Block payload", Position = reference.Position, Height = 100 };
                reference.AttributeCollection.AppendAttribute(attribute);
                tr.AddNewlyCreatedDBObject(attribute, true);
                var frame = new BlockTableRecord { Name = "WL_EXTERNAL_FIXTURE_FRAME" };
                table.Add(frame);
                tr.AddNewlyCreatedDBObject(frame, true);
                Add(frame, tr, new Line(Point3d.Origin, new Point3d(420, 297, 0)));
                Add(frame, tr, new Line(new Point3d(380, 0, 0), new Point3d(380, 297, 0)));
                tr.Commit();
            }
            var basis = new Point3d(100, 100, 0);
            var details = ExternalCadLibrary.CaptureFolder(root, "Details");
            var lineFile = ExternalCadLibrary.Save(db, new ObjectIdCollection(new[] { first }), basis, details, "Line");
            ExternalCadLibrary.Save(db, new ObjectIdCollection(new[] { block }), new Point3d(100, 300, 0),
                ExternalCadLibrary.CaptureFolder(root, "Blocks"), "Block");
            var groupFile = ExternalCadLibrary.Save(db, new ObjectIdCollection(new[] { first, block }), basis, details, "Group");
            Check(groupFile == Path.Combine(details, "Group" + ExternalCadLibrary.Suffix) && File.Exists(groupFile),
                "框选收录未写到指定文件夹");
            var folder = Directory.CreateDirectory(Path.Combine(root, "已有图库", "详图")).FullName;
            var ordinaryFile = Path.Combine(folder, "原有详图.DWG");
            File.Copy(lineFile, ordinaryFile);
            File.Copy(lineFile, Path.Combine(folder, "." + Guid.NewGuid().ToString("N") + ".dwg"));
            File.Copy(lineFile, Path.Combine(folder, "备份.bak"));
            var assets = ExternalCadLibrary.Read(root);
            Check(assets.Count == 4, "外部文件夹扫描失败");
            var line = assets.Single(a => a.Path == lineFile);
            var group = assets.Single(a => a.Name == "Group");
            var ordinary = assets.Single(a => a.Path == ordinaryFile);
            CheckCrossDrawing(group, basis);
            Check(line.IsCollected && !ordinary.IsCollected && ordinary.Name == "原有详图"
                && ordinary.Category == Path.Combine("已有图库", "详图"), "普通 DWG 的名称或分类错误");
            var empty = Directory.CreateDirectory(Path.Combine(root, "空分类"));
            Check(ExternalCadLibrary.ReadSubfolders(root, "").SequenceEqual(new[] { "Blocks", "Details", empty.Name, "已有图库" }.OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase)),
                "目录首层未保留独立分类");
            Check(ExternalCadLibrary.ReadFolder(root, "").Count == 0
                && ExternalCadLibrary.ReadFolder(root, "已有图库").Count == 0
                && ExternalCadLibrary.ReadSubfolders(root, "已有图库").Single() == Path.Combine("已有图库", "详图")
                && ExternalCadLibrary.ReadFolder(root, Path.Combine("已有图库", "详图")).Single().Path == ordinaryFile,
                "文件夹浏览混入了后代目录");
            var frameSpec = new FrameDefinition { BlockName = "WL_EXTERNAL_FIXTURE_FRAME", PaperSize = "A3", PaperOrientation = "横向",
                HasLayoutRange = true, LayoutLeftMargin = 10, LayoutRightMargin = 65, LayoutBottomMargin = 10, LayoutTopMargin = 10 };
            var sheet = ExternalCadSheet.Arrange(new[] { ordinary, group }, frameSpec, 25, 10, true, true, true, 11);
            Check(sheet.PageCount == 2 && sheet.Slots[0].Number == "11" && sheet.Slots[1].Number == "12", "图框分页或编号错误");
            CheckFrameInset(frameSpec, ordinary, sheet);
            Check(ordinary.Base.IsEqualTo(basis) && ordinary.Preview.Count == 1, "普通 DWG 丢失基点或预览");
            Check(ExternalCadPreview.Frame(doc, frameSpec, 25).Count >= 2, "真实图框预览错误");
            var rejected = false;
            try { ExternalCadSheet.Arrange(new[] { ordinary, group }, frameSpec, 25, 10, false, true, true, 11); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "关闭分页后仍然插入多张图框");
            var rotate = new Point3d(19000, 21000, 0);
            var turns = ExternalCadPreview.NextClockwiseTurn(0);
            Check(Enumerable.Range(0, 4).Aggregate(0, (angle, _) => ExternalCadPreview.NextClockwiseTurn(angle)) == 0, "右键旋转四次未回到起始方向");
            var singleSheet = new ExternalCadSheet();
            var singlePreview = ExternalCadPreview.Single(singleSheet, ordinary, turns).Single();
            Check(singlePreview.X1 == 0 && singlePreview.Y1 == 0 && singlePreview.X2 == 4400 && singlePreview.Y2 == -6040,
                "顺时针旋转预览方向或基点错误");
            using (var source = ExternalCadLibrary.OpenDrawing(ordinary.Path))
            {
                var cold = ExternalCadLibrary.ReadFolder(root, ordinary.Category).Single();
                ExternalCadLibrary.LoadPreview(cold, source);
                Check(cold.Preview.Single().Rgb == 0xE74526, "预览未保留图层真彩色");
                ExternalCadSheet.Insert(doc, singleSheet, cold, rotate, turns, source);
            }
            Check(group.Preview.Any(part => part.Kind == DetailPreviewPrimitiveKind.Line && part.Rgb == 0x30B66B),
                "预览未继承图块参照颜色");
            var sheetOrigin = new Point3d(30000, 25000, 0);
            var drawingUnit = ExternalCadLibrary.ToUnits(UnitsValue.Millimeters, db.Insunits);
            // An ordinary AutoCAD drawing must place both labels without a TMBZ sample.
            ExternalCadSheet.Insert(doc, sheet, null, sheetOrigin, 0);
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                var entities = ExternalCadLibrary.Entities(db, tr).Cast<ObjectId>().Select(id => tr.GetObject(id, OpenMode.ForRead)).ToList();
                Check(entities.OfType<Line>().Any(value => value.StartPoint.IsEqualTo(rotate)
                    && value.EndPoint.IsEqualTo(rotate + new Vector3d(4400, -6040, 0))), "单项顺时针 90° 旋转或基点错误");
                Check(entities.OfType<BlockReference>().Count(value => value.Position.X >= sheetOrigin.X) >= 3, "图框或源块丢失");
                Check(entities.OfType<BlockReference>().Any(value => value.Position.X >= sheetOrigin.X
                    && value.AttributeCollection.Cast<ObjectId>().Select(id => tr.GetObject(id, OpenMode.ForRead))
                        .OfType<AttributeReference>().Any(attr => attr.TextString == "Block payload")), "块属性丢失");
                var labels = entities.OfType<BlockReference>().SelectMany(reference => reference.AttributeCollection.Cast<ObjectId>()
                    .Select(id => tr.GetObject(id, OpenMode.ForRead) as AttributeReference))
                    .Where(value => value?.Tag == ExternalCadSheet.NumberTag).Select(value => value.TextString).OrderBy(value => value).ToArray();
                Check(labels.SequenceEqual(new[] { "11", "12" }), "编号属性块丢失");
                var drawingNames = entities.OfType<DBText>().Select(value => value.TextString).ToList();
                Check(drawingNames.Count(value => value == "1:25") == 2 && drawingNames.Contains("Group")
                    && drawingNames.Contains(ordinary.Name), "无天正模板时未写入可编辑图名与比例");
                var blocks = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                var indexDefinition = (BlockTableRecord)tr.GetObject(blocks["WL_EXTERNAL_INDEX_V1"], OpenMode.ForRead);
                Check(indexDefinition.Cast<ObjectId>().Select(id => tr.GetObject(id, OpenMode.ForRead))
                    .OfType<Polyline>().Any(value => value.Closed && value.ConstantWidth > 0), "编号圆圈未加粗");
                foreach (var slot in sheet.Slots)
                {
                    var lower = sheetOrigin + new Vector3d((slot.X + slot.Page * (sheet.PageWidth + sheet.PageGap)) * drawingUnit, slot.Y * drawingUnit, 0);
                    var upper = lower + new Vector3d(6040, 4400, 0);
                    Check(entities.OfType<Line>().Any(value => value.StartPoint.IsEqualTo(lower) && value.EndPoint.IsEqualTo(upper)),
                        "实际放置未使用对应页的边框留白");
                }
            }
            Check(File.ReadAllBytes(lineFile).SequenceEqual(File.ReadAllBytes(ordinaryFile)), "读取或插入改写了普通 DWG");
            CheckInsertionModes(doc, ordinary, assets.Single(asset => asset.Name == "Block"), group, layerId);
            CheckComplexPreview(doc, root);
            CheckExistingCopies(doc);
            CheckTianzhengVersions(doc, root);
            doc.Editor.WriteMessage("\nEXTERNAL_FRAME_INSET_OK zero default5 custom10.5 bounds pagination annotation inserted\n");
            doc.Editor.WriteMessage("\nEXTERNAL_CAD_LIBRARY_OK files ordinaryDwg folderScope preview base geometry rotation frames pagination annotations blockAttributes\n");
        }

        private static void CheckTianzhengVersions(Document document, string root)
        {
            Check(ExternalCadTianzhengVersion.ParseProductVersion("T20 天正建筑 V9.0") == "T20 V9.0"
                && ExternalCadTianzhengVersion.ParseProductVersion("TArchT20V9") == "T20 V9.0"
                && ExternalCadTianzhengVersion.ParseProductVersion("TwtT20V10") == "T20 V10.0"
                && ExternalCadTianzhengVersion.ParseProductVersion("T30-PlugInV1.0") == "T30 V1.0"
                && ExternalCadTianzhengVersion.ParseProductVersion("TCH_KERNAL|网址: www.tangent.com.cn") == null
                && ExternalCadTianzhengVersion.ParseProductVersion("TCH_KERNAL|DWG V33.174") == null,
                "未按产品系列识别天正版本");
            var samples = Environment.GetEnvironmentVariable("WANLUO_EXTERNAL_LIBRARY_QA_TIANZHENG");
            if (string.IsNullOrWhiteSpace(samples)) return;
            var expected = Environment.GetEnvironmentVariable("WANLUO_EXTERNAL_LIBRARY_QA_TIANZHENG_EXPECTED");
            var assets = ExternalCadLibrary.ReadFolder(samples, "");
            Check(assets.Count > 0, "未找到要核验天正版本的测试副本");
            var badge = expected == null ? "天正 · 版本未记录" : "天正 · " + expected + " 已核验";
            var installed = ExternalCadTianzhengVersion.ReadLoadedVersion();
            var unavailablePreviews = 0;
            foreach (var asset in assets)
            {
                try
                {
                    ExternalCadLibrary.LoadPreview(asset);
                    if (asset.Preview.Count == 0)
                    {
                        Check(installed == null, asset.Name + " 缺少专业图形预览");
                        unavailablePreviews++;
                    }
                }
                catch (InvalidOperationException ex) when (installed == null && ex.Message == "选中的对象没有可确定的图形边界。")
                {
                    unavailablePreviews++;
                }
                Check(asset.TianzhengBadge == badge, asset.Name + " 天正版本未通过，实际标记 " + asset.TianzhengBadge);
            }
            if (expected != null && installed == expected)
            {
                using (var source = ExternalCadLibrary.OpenDrawing(assets[0].Path))
                {
                    ObjectIdCollection ids;
                    using (var tr = source.TransactionManager.StartOpenCloseTransaction())
                        ids = ExternalCadLibrary.Entities(source, tr);
                    var folder = ExternalCadLibrary.CaptureFolder(root, "Tianzheng capture roundtrip");
                    ExternalCadLibrary.Save(source, ids, assets[0].Base, folder, "Captured");
                    var reopened = ExternalCadLibrary.ReadFolder(folder, "").Single();
                    ExternalCadLibrary.LoadPreview(reopened);
                    Check(reopened.TianzhengBadge == badge, "重新收录后无法复验天正版本");
                }
            }
            document.Editor.WriteMessage("\nEXTERNAL_TIANZHENG_VERSION_OK " + assets.Count + " " + (expected ?? "unrecorded") + "\n");
            if (unavailablePreviews > 0)
                document.Editor.WriteMessage("EXTERNAL_TIANZHENG_NO_PREVIEW " + unavailablePreviews + "\n");
        }

        private static void CheckCrossDrawing(ExternalCadAsset asset, Point3d basis)
        {
            ExternalCadLibrary.LoadPreview(asset);
            using (var db = new Database(true, true))
            {
                db.Insunits = asset.Units;
                var point = new Point3d(9000, 12000, 0);
                var options = new ExternalCadSheet
                {
                    Title = true, SingleTitle = "跨图纸详图", Scale = 50,
                    Number = true, SingleNumber = "7", GroupLooseGeometry = true
                };
                var previous = HostApplicationServices.WorkingDatabase;
                try
                {
                    HostApplicationServices.WorkingDatabase = db;
                    ExternalCadSheet.Insert(db, options, asset, point, 3);
                }
                finally
                {
                    HostApplicationServices.WorkingDatabase = previous;
                }
                using (var tr = db.TransactionManager.StartOpenCloseTransaction())
                {
                    var elements = ExternalCadLibrary.Entities(db, tr).Cast<ObjectId>()
                        .Select(id => tr.GetObject(id, OpenMode.ForRead)).ToArray();
                    var titles = elements.OfType<DBText>().Select(text => text.TextString).ToArray();
                    Check(titles.Contains("跨图纸详图") && titles.Contains("1:50"), "跨图纸插入丢失图名与比例");
                    var blocks = elements.OfType<BlockReference>().ToArray();
                    Check(blocks.Length == 3 && blocks.Any(reference => reference.Position.IsEqualTo(point)),
                        "跨图纸插入丢失原块、散图元块或编号");
                    var group = blocks.Single(reference => reference.Position.IsEqualTo(point));
                    var definition = (BlockTableRecord)tr.GetObject(group.BlockTableRecord, OpenMode.ForRead);
                    var line = (Line)tr.GetObject(definition.Cast<ObjectId>().Single(), OpenMode.ForRead);
                    Check(asset.Base.IsEqualTo(basis) && line.StartPoint.IsEqualTo(basis)
                        && line.StartPoint.TransformBy(group.BlockTransform).IsEqualTo(point)
                        && line.EndPoint.TransformBy(group.BlockTransform).IsEqualTo(point + new Vector3d(4400, -6040, 0)),
                        "跨图纸插入时，图库基点或块坐标变换错误");
                }
            }
        }

        private static void CheckInsertionModes(Document doc, ExternalCadAsset loose, ExternalCadAsset block, ExternalCadAsset mixed, ObjectId layer)
        {
            var db = doc.Database;
            var currentLayer = db.Clayer;
            var target = new Point3d(12000, 15000, 0);
            ObjectId[] Insert(ExternalCadAsset asset, ExternalCadSheet options, int turns = 0)
            {
                ExternalCadLibrary.LoadPreview(asset);
                ObjectId[] before;
                using (var tr = db.TransactionManager.StartOpenCloseTransaction())
                    before = ExternalCadLibrary.Entities(db, tr).Cast<ObjectId>().ToArray();
                ExternalCadSheet.Insert(doc, options, asset, target, turns);
                using (var tr = db.TransactionManager.StartOpenCloseTransaction())
                    return ExternalCadLibrary.Entities(db, tr).Cast<ObjectId>().Except(before).ToArray();
            }

            var ungrouped = Insert(loose, new ExternalCadSheet { UseCurrentLayer = true }).Single();
            var settings = new ExternalCadSheet { GroupLooseGeometry = true, InsertionLayer = layer };
            var grouped = Insert(loose, settings, 3).Single();
            var preserved = Insert(block, settings).Single();
            var combination = Insert(mixed, settings);
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                Check(tr.GetObject(ungrouped, OpenMode.ForRead) is Line raw && raw.LayerId == currentLayer,
                    "散图元原样插入或当前图层错误");
                var wrapper = (BlockReference)tr.GetObject(grouped, OpenMode.ForRead);
                var contents = (BlockTableRecord)tr.GetObject(wrapper.BlockTableRecord, OpenMode.ForRead);
                var line = (Line)tr.GetObject(contents.Cast<ObjectId>().Single(), OpenMode.ForRead);
                Check(wrapper.LayerId == layer && wrapper.Position.IsEqualTo(target)
                    && line.StartPoint.TransformBy(wrapper.BlockTransform).IsEqualTo(target)
                    && line.EndPoint.TransformBy(wrapper.BlockTransform).IsEqualTo(target + new Vector3d(4400, -6040, 0)),
                    "组块后图层、旋转或基点错误");
                var original = (BlockReference)tr.GetObject(preserved, OpenMode.ForRead);
                Check(original.LayerId == layer && original.AttributeCollection.Count == 1, "已有图块被重新组块或丢失属性");
                var refs = combination.Select(id => (BlockReference)tr.GetObject(id, OpenMode.ForRead)).ToArray();
                Check(refs.Length == 2 && refs.All(item => item.LayerId == layer)
                    && refs.Sum(item => item.AttributeCollection.Count) == 1 && db.Clayer == currentLayer,
                    "混合插入未保留独立原图块或更改了当前图层");
            }
            Check(loose.BlockCount == 0 && loose.LooseCount == 1 && block.BlockCount == 1 && block.LooseCount == 0
                && mixed.BlockCount == 1 && mixed.LooseCount == 1, "图库图块分类错误");
            doc.Editor.WriteMessage("\nEXTERNAL_INSERT_OPTIONS_OK loose grouped preserved mixed rotation targetLayer currentLayer\n");
        }

        private static void CheckPickedNames()
        {
            using (var text = new DBText { TextString = "  A-A / B-B  %%p0.000  " })
            using (var mtext = new MText { Contents = @"{\C1;屋面}\P雨篷" })
            using (var attribute = new AttributeReference { Tag = "DRAWING_NAME", TextString = "檐口大样" })
            using (var leader = new MLeader { ContentType = ContentType.MTextContent })
            using (var line = new Line())
            {
                leader.MText = mtext;
                Check(ExternalCadLibrary.ReadPickedName(text) == "A-A ／ B-B ±0.000", "单行文字转图名错误");
                Check(ExternalCadLibrary.ReadPickedName(mtext) == "屋面 雨篷", "多行文字转图名错误");
                Check(ExternalCadLibrary.ReadPickedName(attribute) == "檐口大样", "块属性转图名错误");
                Check(ExternalCadLibrary.ReadPickedName(leader) == "屋面 雨篷", "多重引线文字转图名错误");
                Check(string.IsNullOrWhiteSpace(ExternalCadLibrary.ReadPickedName(line)), "非文字被用作图名");
            }
        }

        private static void CheckFrameInset(FrameDefinition frame, ExternalCadAsset asset, ExternalCadSheet baseline)
        {
            var standard = ExternalCadSheet.Arrange(new[] { asset }, frame, 25, 10, true, false, false, 1, 0);
            var custom = ExternalCadSheet.Arrange(new[] { asset }, frame, 25, 10, true, false, false, 1, 10.5);
            foreach (var pair in new[] { (Sheet: baseline, Inset: 5d), (Sheet: custom, Inset: 10.5) })
            {
                var offset = pair.Inset * pair.Sheet.Scale;
                Check(pair.Sheet.Left - standard.Left == offset && standard.Right - pair.Sheet.Right == offset
                    && pair.Sheet.Bottom - standard.Bottom == offset && standard.Top - pair.Sheet.Top == offset
                    && pair.Sheet.PageWidth == standard.PageWidth && pair.Sheet.PageHeight == standard.PageHeight,
                    "输入的留白未作为纸面单位应用到登记排版范围四边");
            }
            var preview = ExternalCadPreview.Page(custom, 0, Array.Empty<DetailPreviewPrimitive>()).Single();
            Check(preview.X1 == custom.Left && Math.Abs(preview.Y2 - custom.Top) < 1e-7, "预览未使用留白后的左、上边界");

            var narrow = new ExternalCadAsset { Name = "近边界测试", Preview = new List<DetailPreviewPrimitive>(),
                Units = UnitsValue.Millimeters, Bounds = new Extents3d(Point3d.Origin, new Point3d(170, 252.7, 0)) };
            var noInset = ExternalCadSheet.Arrange(new[] { narrow, narrow }, frame, 1, 0, true, true, true, 9999998, 0);
            var withInset = ExternalCadSheet.Arrange(new[] { narrow, narrow }, frame, 1, 0, true, true, true, 9999998);
            Check(noInset.PageCount == 1 && withInset.PageCount == 2, "留白缩小可用空间后未重新分页");
            var labels = ExternalCadPreview.Page(withInset, 1, Array.Empty<DetailPreviewPrimitive>());
            Check(labels.Any() && labels.All(part => Math.Min(part.Y1, part.Y2) >= withInset.Bottom - 1e-7
                && Math.Min(part.X1, part.X2) >= withInset.Left - 1e-7 && Math.Max(part.X1, part.X2) <= withInset.Right + 1e-7),
                "随图标注越过留白边界");
        }

        private static void CheckComplexPreview(Document doc, string root)
        {
            const int count = 3200;
            var path = Path.Combine(root, "密集预览.dwg");
            using (var db = new Database(true, true))
            {
                db.Insunits = doc.Database.Insunits;
                using (var tr = db.TransactionManager.StartTransaction())
                {
                    var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                    for (var i = 0; i < count; i++)
                        Add(space, tr, new Line(new Point3d(i, 0, 0), new Point3d(i, i + 1, 0)));
                    tr.Commit();
                }
                db.SaveAs(path, DwgVersion.Current);
            }
            var dense = ExternalCadLibrary.ReadFolder(root, "").Single();
            var sheet = new ExternalCadSheet();
            var origin = new Point3d(40000, 45000, 0);
            using (var source = ExternalCadLibrary.OpenDrawing(dense.Path))
            {
                ExternalCadLibrary.LoadPreview(dense, source);
                var arrangement = ExternalCadSheet.Arrange(new[] { dense }, null, 25, 10, true, false, false, 1);
                var frameLines = Enumerable.Range(0, count).Select(i =>
                    ExternalCadSheet.Shape(DetailPreviewPrimitiveKind.Line, i, 0, i, 1)).ToArray();
                Check(dense.Bounds.MaxPoint.Y == count && dense.Preview.Count == count
                    && dense.Preview.Max(part => part.Y2) == count
                    && ExternalCadPreview.Single(sheet, dense, 0).Count() == count
                    && ExternalCadPreview.Page(arrangement, 0, frameLines).Count() == 2 * count
                    && ExternalCadPreview.BatchPlacement(arrangement, frameLines).Count() == 4,
                    "密集图元或整页图形被抽样，或大量对象的拖动轮廓错误");
                ExternalCadSheet.Insert(doc, sheet, dense, origin, 0, source);
            }
            using (var tr = doc.Database.TransactionManager.StartOpenCloseTransaction())
                Check(ExternalCadLibrary.Entities(doc.Database, tr).Cast<ObjectId>()
                    .Select(id => tr.GetObject(id, OpenMode.ForRead)).OfType<Line>()
                    .Count(line => Math.Abs(line.StartPoint.Y - origin.Y) < 1e-7 && line.StartPoint.X >= origin.X) == count,
                    "缩减拖动预览影响了 CAD 实际插入对象");
            doc.Editor.WriteMessage("\nEXTERNAL_PERFORMANCE_OK clockwise fullPreview3200 fullPage6400 dragOutlines fullInsertion3200\n");
        }

        private static void CheckExistingCopies(Document doc)
        {
            var folder = Environment.GetEnvironmentVariable("WANLUO_EXTERNAL_LIBRARY_QA_EXISTING");
            if (string.IsNullOrWhiteSpace(folder)) return;
            var assets = ExternalCadLibrary.Read(folder);
            Check(assets.Count >= 2 && assets.All(a => !a.IsCollected), "未读到普通 DWG 样本");
            var bytes = assets.ToDictionary(a => a.Path, a => File.ReadAllBytes(a.Path));
            foreach (var asset in assets)
            {
                ExternalCadLibrary.LoadPreview(asset);
                Check(asset.Preview.Count > 0, "样本缺少实际几何预览：" + asset.Name);
            }
            var plan = ExternalCadSheet.Arrange(assets, null, 25, 10, true, false, false, 1);
            ExternalCadSheet.Insert(doc, new ExternalCadSheet(), assets[0], new Point3d(70000, 25000, 0), 1);
            ExternalCadSheet.Insert(doc, plan, null, new Point3d(100000, 25000, 0), 0);
            Check(assets.All(a => bytes[a.Path].SequenceEqual(File.ReadAllBytes(a.Path))), "插入改写了已有图库样本");
            doc.Editor.WriteMessage("\nEXTERNAL_EXISTING_DWG_OK " + assets.Count + " previews single batch readOnly\n");
        }

        private static ObjectId Add(BlockTableRecord target, Transaction tr, Entity value)
        {
            var id = target.AppendEntity(value);
            tr.AddNewlyCreatedDBObject(value, true);
            return id;
        }
        private static void Check(bool result, string message) { if (!result) throw new InvalidOperationException(message); }
    }
}
