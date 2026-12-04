using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using BatchPdfPublisher.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace BatchPdfPublisher.Services
{
    internal static class DetailLayoutService
    {
        public static DetailLayoutItem PromptForDetail(Document document, int number)
        {
            if (document == null) return null;
            var editor = document.Editor;
            var selectionOptions = new PromptSelectionOptions
            {
                MessageForAdding = "\n框选一个大样，可继续增选；切换减选可移除选错对象，回车完成: ",
                MessageForRemoval = "\n请选择要从当前大样中移除的对象: ",
                AllowDuplicates = false,
                RejectObjectsOnLockedLayers = false
            };
            var selection = editor.GetSelection(selectionOptions);
            if (selection.Status != PromptStatus.OK || selection.Value.Count == 0)
                throw new InvalidOperationException("框选范围内没有可排版对象。");

            var item = new DetailLayoutItem { Name = "大样" + Math.Max(1, number).ToString(CultureInfo.InvariantCulture) };
            string detectedTitle = null; string detectedScale = null;
            var hasBounds = false;
            var bounds = new Extents3d();
            using (var transaction = document.Database.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (var id in selection.Value.GetObjectIds().Where(x => !x.IsNull && x.IsValid).Distinct())
                {
                    Entity entity = null;
                    try { entity = transaction.GetObject(id, OpenMode.ForRead, false) as Entity; }
                    catch { }
                    if (entity == null || entity.IsErased) continue;
                    try
                    {
                        var extents = entity.GeometricExtents;
                        if (!Finite(extents.MinPoint) || !Finite(extents.MaxPoint)) continue;
                        if (!hasBounds) { bounds = extents; hasBounds = true; }
                        else bounds.AddExtents(extents);
                        item.ObjectIds.Add(id);
                        if (TianzhengTitleService.IsDrawingName(entity)) TryReadDrawingName(entity, ref detectedTitle, ref detectedScale);
                        CapturePreview(entity, item.Preview, 0);
                    }
                    catch { }
                }
            }
            if (!hasBounds || item.ObjectIds.Count == 0) throw new InvalidOperationException("所选对象没有可计算的几何边界。");
            item.MinPoint = bounds.MinPoint;
            item.MaxPoint = bounds.MaxPoint;
            if (!string.IsNullOrWhiteSpace(detectedTitle)) item.Name = detectedTitle;
            item.ScaleText = detectedScale;
            if (item.Width <= 1e-6 || item.Height <= 1e-6) throw new InvalidOperationException("大样边界宽度或高度无效。");
            return item;
        }

        public static DetailLayoutPlan ComputeLayout(IList<DetailLayoutItem> source, FrameDefinition frame, int scale, DetailLayoutOptions options)
        {
            if (frame == null || string.IsNullOrWhiteSpace(frame.BlockName)) throw new InvalidOperationException("请选择登记图框。");
            var items = (source ?? new List<DetailLayoutItem>()).Where(value => value != null).ToList();
            if (items.Count == 0) throw new InvalidOperationException("请先框选至少一个大样。");
            scale = Math.Max(1, scale);
            options = options ?? new DetailLayoutOptions();
            if (!FrameLayoutRangeService.HasValidRange(frame)) throw new InvalidOperationException("当前图框尚未登记排版范围，请点击“登记排版范围”。");
            var paper = PaperSizeCatalog.GetSize(frame.PaperSize, frame.Extension, string.IsNullOrWhiteSpace(frame.PaperOrientation) ? "横向" : frame.PaperOrientation);
            var pageWidth = paper[0] * scale;
            var pageHeight = paper[1] * scale;
            var plan = new DetailLayoutPlan
            {
                Frame = frame,
                Scale = scale,
                PageWidth = pageWidth,
                PageHeight = pageHeight,
                ContentLeft = frame.LayoutLeftMargin * scale,
                ContentRight = pageWidth - frame.LayoutRightMargin * scale,
                ContentBottom = frame.LayoutBottomMargin * scale,
                ContentTop = pageHeight - frame.LayoutTopMargin * scale
            };
            if (plan.ContentRight <= plan.ContentLeft || plan.ContentTop <= plan.ContentBottom)
                throw new InvalidOperationException("排版范围无效，请检查四周边距。");

            var gap = Math.Max(0d, options.ItemGap) * scale;
            var numberReserve = Math.Max(8d * scale, 80d);
            var contentWidth = plan.ContentRight - plan.ContentLeft;
            var contentHeight = plan.ContentTop - plan.ContentBottom;
            var grid = FindBestGrid(items, contentWidth, contentHeight, gap, numberReserve);
            if (grid == null)
                throw new InvalidOperationException("所选大样无法放进排版范围，请扩大排版范围、缩小大样间距或选择更大图框。");
            plan.Columns = grid.Columns; plan.Rows = grid.Rows;
            var extraWidth = Math.Max(0d, contentWidth - grid.ColumnWidths.Sum()) / grid.Columns;
            var extraHeight = Math.Max(0d, contentHeight - grid.RowHeights.Sum()) / grid.Rows;
            plan.ColumnWidths.AddRange(grid.ColumnWidths.Select(value => value + extraWidth));
            plan.RowHeights.AddRange(grid.RowHeights.Select(value => value + extraHeight));
            var perPage = plan.Columns * plan.Rows;
            for (var itemIndex = 0; itemIndex < items.Count; itemIndex++)
            {
                var item = items[itemIndex]; var page = itemIndex / perPage; var pageIndex = itemIndex % perPage;
                var row = pageIndex / plan.Columns; var column = pageIndex % plan.Columns;
                var cellWidth = plan.ColumnWidths[column]; var cellHeight = plan.RowHeights[row];
                var cellX = plan.ContentLeft + plan.ColumnWidths.Take(column).Sum();
                var cellY = plan.ContentTop - plan.RowHeights.Take(row + 1).Sum();
                var reserve = item.AddIndexNumber ? numberReserve : 0d;
                var groupWidth = item.Width + reserve;
                var x = cellX + (cellWidth - groupWidth) / 2d + reserve;
                var y = cellY + (cellHeight - item.Height) / 2d;
                plan.Slots.Add(new DetailLayoutSlot { Item = item, Page = page, X = x, Y = y, Width = item.Width, Height = item.Height, CellX = cellX, CellY = cellY, CellWidth = cellWidth, CellHeight = cellHeight });
            }
            plan.PageCount = (int)Math.Ceiling((double)items.Count / perPage);
            return plan;
        }

        private static GridCandidate FindBestGrid(IList<DetailLayoutItem> items, double contentWidth, double contentHeight, double gap, double numberReserve)
        {
            GridCandidate best = null;
            var targetAspect = contentWidth / Math.Max(1d, contentHeight);
            for (var columns = 1; columns <= items.Count; columns++)
            {
                for (var rows = 1; rows <= items.Count; rows++)
                {
                    var capacity = columns * rows;
                    var widths = new double[columns]; var heights = new double[rows];
                    for (var index = 0; index < items.Count; index++)
                    {
                        var position = index % capacity; var column = position % columns; var row = position / columns;
                        var item = items[index];
                        widths[column] = Math.Max(widths[column], item.Width + (item.AddIndexNumber ? numberReserve : 0d) + gap);
                        heights[row] = Math.Max(heights[row], item.Height + gap);
                    }
                    var requiredWidth = widths.Sum(); var requiredHeight = heights.Sum();
                    if (requiredWidth > contentWidth + 0.01d || requiredHeight > contentHeight + 0.01d) continue;
                    var pages = (int)Math.Ceiling((double)items.Count / capacity);
                    var placedPerPage = Math.Min(items.Count, capacity);
                    var emptyCells = pages * capacity - items.Count;
                    var naturalAspect = requiredWidth / Math.Max(1d, requiredHeight);
                    var aspectError = Math.Abs(Math.Log(Math.Max(1e-6d, naturalAspect / targetAspect)));
                    var candidate = new GridCandidate { Columns = columns, Rows = rows, Pages = pages, Capacity = placedPerPage, EmptyCells = emptyCells, AspectError = aspectError, ColumnWidths = widths, RowHeights = heights };
                    if (best == null || candidate.Pages < best.Pages
                        || (candidate.Pages == best.Pages && candidate.Capacity > best.Capacity)
                        || (candidate.Pages == best.Pages && candidate.Capacity == best.Capacity && candidate.EmptyCells < best.EmptyCells)
                        || (candidate.Pages == best.Pages && candidate.Capacity == best.Capacity && candidate.EmptyCells == best.EmptyCells && candidate.AspectError < best.AspectError))
                        best = candidate;
                }
            }
            return best;
        }

        private sealed class GridCandidate
        {
            public int Columns, Rows, Pages, Capacity, EmptyCells;
            public double AspectError;
            public double[] ColumnWidths, RowHeights;
        }

        public static DetailLayoutFrameAnchor InsertFrameForRange(Document document, FrameDefinition frame, int scale)
        {
            if (document == null) throw new ArgumentNullException("document");
            if (frame == null || string.IsNullOrWhiteSpace(frame.BlockName)) throw new InvalidOperationException("请选择登记图框。");
            scale = Math.Max(1, scale);
            var definitionId = FrameTemplateStore.EnsureAvailable(document, frame);
            var point = document.Editor.GetPoint("\n指定大样排版图框的左下角插入点: ");
            if (point.Status != PromptStatus.OK) return null;
            var anchor = new DetailLayoutFrameAnchor { Origin = point.Value, FrameRegistrationId = frame.RegistrationId, FrameBlockName = frame.BlockName, Scale = scale };
            using (var documentLock = AcquireWriteLock(document))
            using (var transaction = document.Database.TransactionManager.StartTransaction())
            {
                var database = document.Database;
                var frameLayer = DraftingStandardService.EnsureFrameLayer(database, transaction);
                var definition = (BlockTableRecord)transaction.GetObject(definitionId, OpenMode.ForRead);
                var space = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForWrite);
                anchor.ReferenceId = AddFrame(space, transaction, definition, definitionId, frame, point.Value, scale, frameLayer, 1, includePaperLabel: false);
                transaction.Commit();
            }
            return anchor;
        }

        public static DetailLayoutOptions PromptLayoutRange(Document document, FrameDefinition frame, int scale, DetailLayoutFrameAnchor anchor, DetailLayoutOptions current)
        {
            if (document == null) throw new ArgumentNullException("document");
            if (!AnchorMatches(anchor, frame, scale)) throw new InvalidOperationException("请先按当前图框和比例插入图框。");
            try
            {
                var first = document.Editor.GetPoint("\n指定图框内排版范围的第一角点: ");
                if (first.Status != PromptStatus.OK) return null;
                var second = document.Editor.GetCorner(new PromptCornerOptions("\n指定排版范围的对角点: ", first.Value));
                if (second.Status != PromptStatus.OK) return null;
                var minX = Math.Min(first.Value.X, second.Value.X); var maxX = Math.Max(first.Value.X, second.Value.X);
                var minY = Math.Min(first.Value.Y, second.Value.Y); var maxY = Math.Max(first.Value.Y, second.Value.Y);
                var paper = PaperSizeCatalog.GetSize(frame.PaperSize, frame.Extension, string.IsNullOrWhiteSpace(frame.PaperOrientation) ? "横向" : frame.PaperOrientation);
                var pageWidth = paper[0] * scale; var pageHeight = paper[1] * scale;
                var left = minX - anchor.Origin.X; var right = anchor.Origin.X + pageWidth - maxX;
                var bottom = minY - anchor.Origin.Y; var top = anchor.Origin.Y + pageHeight - maxY;
                if (left < -0.01d || right < -0.01d || bottom < -0.01d || top < -0.01d || maxX - minX <= 1e-6 || maxY - minY <= 1e-6)
                    throw new InvalidOperationException("框选范围必须位于刚插入的图框范围内。");
                current = current ?? new DetailLayoutOptions();
                return new DetailLayoutOptions
                {
                    HasExplicitRange = true,
                    LeftMargin = Math.Max(0d, left / scale), RightMargin = Math.Max(0d, right / scale),
                    TopMargin = Math.Max(0d, top / scale), BottomMargin = Math.Max(0d, bottom / scale),
                    ItemGap = current.ItemGap, PageGap = current.PageGap
                };
            }
            finally { DeleteTemporaryFrame(document, anchor); }
        }

        public static int Insert(Document document, IList<DetailLayoutItem> items, FrameDefinition frame, int scale, DetailLayoutOptions options, DetailLayoutFrameAnchor anchor = null)
            => Insert(document, items, frame, scale, options, anchor, null);

        internal static int Insert(Document document, IList<DetailLayoutItem> items, FrameDefinition frame, int scale,
            DetailLayoutOptions options, DetailLayoutFrameAnchor anchor, FrameProjectTitle projectTitle)
        {
            if (document == null) throw new ArgumentNullException("document");
            var plan = ComputeLayout(items, frame, scale, options);
            var definitionId = FrameTemplateStore.EnsureAvailable(document, frame);
            var point = document.Editor.GetPoint("\n指定正式大样排版第一张图框的左下角插入点: ");
            if (point.Status != PromptStatus.OK) return 0;
            projectTitle?.VerifyCurrent();
            return InsertPlan(document, plan, frame, scale, options, point.Value, definitionId, projectTitle);
        }

        public static int InsertWithoutFrame(Document document,
            IList<DetailLayoutItem> items, int scale, DetailLayoutOptions options)
        {
            if (document == null) throw new ArgumentNullException("document");
            var first = document.Editor.GetPoint("\n指定无图框排版范围第一个角点: ");
            if (first.Status != PromptStatus.OK) return 0;
            var second = document.Editor.GetCorner(new PromptCornerOptions(
                "\n指定无图框排版范围另一个角点: ", first.Value));
            if (second.Status != PromptStatus.OK) return 0;
            var min = new Point3d(Math.Min(first.Value.X, second.Value.X),
                Math.Min(first.Value.Y, second.Value.Y), first.Value.Z);
            var width = Math.Abs(second.Value.X - first.Value.X);
            var height = Math.Abs(second.Value.Y - first.Value.Y);
            if (width <= 1e-6 || height <= 1e-6)
                throw new InvalidOperationException("框选的排版范围宽度或高度无效。");
            var plan = ComputeLayoutInRange(items, Math.Max(1, scale), options,
                width, height);
            if (plan.PageCount != 1)
                throw new InvalidOperationException(
                    "所选内容无法全部放进框选范围，请扩大排版范围或缩小大样间距。");
            return InsertPlan(document, plan, null, Math.Max(1, scale), options,
                min, ObjectId.Null);
        }

        private static DetailLayoutPlan ComputeLayoutInRange(
            IList<DetailLayoutItem> source, int scale, DetailLayoutOptions options,
            double width, double height)
        {
            var items = (source ?? new List<DetailLayoutItem>())
                .Where(value => value != null).ToList();
            if (items.Count == 0)
                throw new InvalidOperationException("请先添加大样或框选平面。");
            options = options ?? new DetailLayoutOptions();
            var plan = new DetailLayoutPlan
            {
                Scale = scale,
                PageWidth = width,
                PageHeight = height,
                ContentLeft = 0d,
                ContentRight = width,
                ContentBottom = 0d,
                ContentTop = height
            };
            var gap = Math.Max(0d, options.ItemGap) * scale;
            var numberReserve = Math.Max(8d * scale, 80d);
            var grid = FindBestGrid(items, width, height, gap, numberReserve);
            if (grid == null)
                throw new InvalidOperationException(
                    "所选内容无法放进框选范围，请扩大排版范围或缩小大样间距。");
            plan.Columns = grid.Columns;
            plan.Rows = grid.Rows;
            var extraWidth = Math.Max(0d, width - grid.ColumnWidths.Sum()) / grid.Columns;
            var extraHeight = Math.Max(0d, height - grid.RowHeights.Sum()) / grid.Rows;
            plan.ColumnWidths.AddRange(grid.ColumnWidths.Select(value => value + extraWidth));
            plan.RowHeights.AddRange(grid.RowHeights.Select(value => value + extraHeight));
            var perPage = plan.Columns * plan.Rows;
            for (var itemIndex = 0; itemIndex < items.Count; itemIndex++)
            {
                var item = items[itemIndex];
                var page = itemIndex / perPage;
                var pageIndex = itemIndex % perPage;
                var row = pageIndex / plan.Columns;
                var column = pageIndex % plan.Columns;
                var cellWidth = plan.ColumnWidths[column];
                var cellHeight = plan.RowHeights[row];
                var cellX = plan.ColumnWidths.Take(column).Sum();
                var cellY = height - plan.RowHeights.Take(row + 1).Sum();
                var reserve = item.AddIndexNumber ? numberReserve : 0d;
                var x = cellX + (cellWidth - item.Width - reserve) / 2d + reserve;
                var y = cellY + (cellHeight - item.Height) / 2d;
                plan.Slots.Add(new DetailLayoutSlot
                {
                    Item = item,
                    Page = page,
                    X = x,
                    Y = y,
                    Width = item.Width,
                    Height = item.Height,
                    CellX = cellX,
                    CellY = cellY,
                    CellWidth = cellWidth,
                    CellHeight = cellHeight
                });
            }
            plan.PageCount = (int)Math.Ceiling((double)items.Count / perPage);
            return plan;
        }

        private static int InsertPlan(Document document, DetailLayoutPlan plan,
            FrameDefinition frame, int scale, DetailLayoutOptions options,
            Point3d insertionOrigin, ObjectId definitionId, FrameProjectTitle projectTitle = null)
        {
            options = options ?? new DetailLayoutOptions();

            var copied = 0;
            var includeFrame = !definitionId.IsNull;
            var cachedPlans = new List<CachedPlanInsertion>();
            using (var documentLock = AcquireWriteLock(document))
            using (var transaction = document.Database.TransactionManager.StartTransaction())
            {
                var database = document.Database;
                var frameLayer = ObjectId.Null;
                BlockTableRecord definition = null;
                if (includeFrame)
                {
                    frameLayer = DraftingStandardService.EnsureFrameLayer(database, transaction);
                    definition = (BlockTableRecord)transaction.GetObject(definitionId, OpenMode.ForRead);
                    projectTitle?.VerifyAttributes(definition, transaction);
                }
                var space = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForWrite);
                var pageGap = includeFrame ? Math.Max(0d, options.PageGap) * scale : 0d;
                var separatorLayer = EnsureSeparatorLayer(database, transaction);
                var indexLayer = EnsureIndexLayer(database, transaction);

                for (var page = 0; page < plan.PageCount; page++)
                {
                    var pageOrigin = new Point3d(insertionOrigin.X + page * (plan.PageWidth + pageGap), insertionOrigin.Y, insertionOrigin.Z);
                    if (includeFrame)
                        AddFrame(space, transaction, definition, definitionId, frame,
                            pageOrigin, scale, frameLayer, page + 1, projectTitle: projectTitle);
                    AddGrid(space, transaction, pageOrigin, plan, separatorLayer);
                }
                var detailNumber = 0;
                foreach (var slot in plan.Slots)
                {
                    var pageOrigin = new Point3d(insertionOrigin.X + slot.Page * (plan.PageWidth + pageGap), insertionOrigin.Y, insertionOrigin.Z);
                    var targetMin = new Point3d(pageOrigin.X + slot.X, pageOrigin.Y + slot.Y, pageOrigin.Z);
                    var displacement = targetMin - slot.Item.MinPoint;
                    if (slot.Item.IsCachedPlan)
                    {
                        cachedPlans.Add(new CachedPlanInsertion
                        {
                            Item = slot.Item,
                            Target = targetMin
                        });
                    }
                    else
                    {
                        foreach (var id in slot.Item.ObjectIds)
                        {
                            Entity source = null;
                            try { source = transaction.GetObject(id, OpenMode.ForRead, false) as Entity; }
                            catch { }
                            if (source == null || source.IsErased) continue;
                            Entity clone = null;
                            try
                            {
                                clone = source.Clone() as Entity;
                                if (clone == null) continue;
                                clone.TransformBy(Matrix3d.Displacement(displacement));
                                space.AppendEntity(clone);
                                transaction.AddNewlyCreatedDBObject(clone, true);
                                copied++;
                            }
                            catch { if (clone != null) clone.Dispose(); }
                        }
                    }
                    if (slot.Item.AddIndexNumber)
                    {
                        detailNumber++;
                        var indexCenter = new Point3d(targetMin.X - Math.Max(4d * scale, 40d), targetMin.Y + Math.Max(3.5d * scale, 35d), targetMin.Z);
                        AddIndexMarker(space, transaction, indexCenter, detailNumber.ToString(CultureInfo.InvariantCulture), scale, indexLayer);
                    }
                }
                if (options.DeleteSources)
                {
                    foreach (var id in plan.Slots.SelectMany(x => x.Item.ObjectIds).Where(x => !x.IsNull && x.IsValid).Distinct())
                    {
                        try
                        {
                            var source = transaction.GetObject(id, OpenMode.ForWrite, false) as Entity;
                            if (source != null && !source.IsErased) source.Erase();
                        }
                        catch { }
                    }
                }
                transaction.Commit();
            }
            copied += InsertCachedPlans(document, cachedPlans);
            document.Editor.WriteMessage("\n已排版 " + plan.Slots.Count
                + " 个项目" + (includeFrame ? "，共 " + plan.PageCount + " 页" : "（无图框）")
                + "，复制 " + copied + " 个 CAD 对象。\n");
            return plan.Slots.Count;
        }

        private static int InsertCachedPlans(Document document,
            IEnumerable<CachedPlanInsertion> insertions)
        {
            var values = (insertions ?? Enumerable.Empty<CachedPlanInsertion>()).ToList();
            if (values.Count == 0) return 0;
            var bridge = AppDomain.CurrentDomain.GetAssemblies()
                .Select(assembly => assembly.GetType(
                    "WL.Stair.Cad2022.DetailLayoutPlanBridge", false))
                .FirstOrDefault(type => type != null);
            var method = bridge == null ? null : bridge.GetMethod("Insert");
            if (method == null)
                throw new InvalidOperationException("楼梯小平面模块尚未加载，不能插入小平面缓存。");
            var count = 0;
            foreach (var value in values)
            {
                try
                {
                    count += Convert.ToInt32(method.Invoke(null, new object[]
                    {
                        document,
                        value.Item.CacheRelativePath,
                        value.Target.X,
                        value.Target.Y,
                        value.Target.Z,
                        value.Item.CacheLayoutOffsetX,
                        value.Item.CacheLayoutOffsetY
                    }), CultureInfo.InvariantCulture);
                }
                catch (System.Reflection.TargetInvocationException exception)
                {
                    throw exception.InnerException ?? exception;
                }
            }
            return count;
        }

        private sealed class CachedPlanInsertion
        {
            public DetailLayoutItem Item;
            public Point3d Target;
        }

        internal static void InsertRegisteredFramesAt(
            Document document,
            FrameDefinition frame,
            int scale,
            Point3d insertionOrigin,
            int pageCount,
            double pageGap, FrameProjectTitle projectTitle = null)
        {
            if (document == null) throw new ArgumentNullException("document");
            if (frame == null || string.IsNullOrWhiteSpace(frame.BlockName))
                throw new InvalidOperationException("请选择登记图框。");
            if (!FrameLayoutRangeService.HasValidRange(frame))
                throw new InvalidOperationException("当前图框尚未登记排版范围。");
            scale = Math.Max(1, scale);
            pageCount = Math.Max(1, pageCount);
            projectTitle?.VerifyCurrent();
            var definitionId = FrameTemplateStore.EnsureAvailable(document, frame);
            var paper = PaperSizeCatalog.GetSize(frame.PaperSize, frame.Extension,
                string.IsNullOrWhiteSpace(frame.PaperOrientation) ? "横向" : frame.PaperOrientation);
            var pageWidth = paper[0] * scale;
            using (var documentLock = AcquireWriteLock(document))
            using (var transaction = document.Database.TransactionManager.StartTransaction())
            {
                var database = document.Database;
                var frameLayer = DraftingStandardService.EnsureFrameLayer(database, transaction);
                var definition = (BlockTableRecord)transaction.GetObject(definitionId, OpenMode.ForRead);
                projectTitle?.VerifyAttributes(definition, transaction);
                var space = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForWrite);
                for (var page = 0; page < pageCount; page++)
                {
                    var origin = new Point3d(
                        insertionOrigin.X + page * (pageWidth + Math.Max(0d, pageGap) * scale),
                        insertionOrigin.Y,
                        insertionOrigin.Z);
                    AddFrame(space, transaction, definition, definitionId, frame, origin, scale, frameLayer, page + 1, projectTitle: projectTitle);
                }
                transaction.Commit();
            }
        }

        internal static ObjectId AddFrame(BlockTableRecord space, Transaction transaction, BlockTableRecord definition, ObjectId definitionId, FrameDefinition frame, Point3d origin, int scale, ObjectId layer, int page, double units = 1d, string sheetName = null, bool includePaperLabel = true, FrameProjectTitle projectTitle = null)
        {
            var placement = FrameBlockPlacementService.Measure(definition, transaction, frame, scale);
            placement.Factor *= units;
            var reference = new BlockReference(placement.PositionForLowerLeft(origin), definitionId)
            {
                ScaleFactors = new Scale3d(placement.Factor),
                LayerId = layer
            };
            space.AppendEntity(reference);
            transaction.AddNewlyCreatedDBObject(reference, true);
            foreach (ObjectId id in definition)
            {
                var attributeDefinition = transaction.GetObject(id, OpenMode.ForRead, false) as AttributeDefinition;
                if (attributeDefinition == null || attributeDefinition.Constant) continue;
                var attribute = new AttributeReference();
                attribute.SetAttributeFromBlock(attributeDefinition, reference.BlockTransform);
                attribute.LayerId = layer;
                var tag = (attributeDefinition.Tag ?? string.Empty).Trim();
                var value = attributeDefinition.TextString;
                if (TagMatches(tag, frame.PrintScaleAttributeTag, "比例")) value = "1:" + scale;
                else if (TagMatches(tag, frame.SheetNameAttributeTag, "图纸名称", "图名")) value = (sheetName ?? "大样图") + "（" + page + "）";
                else if (TagMatches(tag, frame.BuildingAttributeTag, "子项目名称") && !string.IsNullOrWhiteSpace(frame.DefaultBuilding)) value = frame.DefaultBuilding;
                if (projectTitle?.Apply(attribute, tag) != true)
                    attribute.TextString = string.IsNullOrWhiteSpace(value) || value.StartsWith("<", StringComparison.Ordinal) ? tag : value;
                reference.AttributeCollection.AppendAttribute(attribute);
                transaction.AddNewlyCreatedDBObject(attribute, true);
            }
            projectTitle?.Write(reference, transaction);
            if (includePaperLabel)
                FramePaperSizeLabel.Append(space, transaction, FramePaperSizeLabel.Format(frame.PaperSize, frame.Extension),
                    origin, placement.DefinitionWidth * placement.Factor, placement.DefinitionHeight * placement.Factor);
            return reference.ObjectId;
        }

        private static bool AnchorMatches(DetailLayoutFrameAnchor anchor, FrameDefinition frame, int scale)
        {
            if (anchor == null || frame == null || anchor.Scale != Math.Max(1, scale)) return false;
            return !string.IsNullOrWhiteSpace(anchor.FrameRegistrationId)
                ? string.Equals(anchor.FrameRegistrationId, frame.RegistrationId, StringComparison.OrdinalIgnoreCase)
                : string.Equals(anchor.FrameBlockName, frame.BlockName, StringComparison.OrdinalIgnoreCase);
        }

        private static bool TagMatches(string tag, string configured, params string[] aliases)
        {
            if (!string.IsNullOrWhiteSpace(configured) && string.Equals(tag, configured.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
            return aliases.Any(x => string.Equals(tag, x, StringComparison.OrdinalIgnoreCase) || tag.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private static ObjectId EnsureSeparatorLayer(Database database, Transaction transaction)
        {
            // 分隔图层改由制图标准提供，不再写死颜色与线宽；
            // 线型也随标准（默认 Continuous），如需虚线请在 BZS 里改该图层的线型。
            return DraftingStandardService.EnsureLayerFor(database, transaction, DraftingStandardProfile.DetailSeparatorLayerKey);
        }

        private static ObjectId EnsureIndexLayer(Database database, Transaction transaction)
        {
            return DraftingStandardService.EnsureLayerFor(database, transaction, DraftingStandardProfile.DetailIndexLayerKey);
        }

        private static void AddGrid(BlockTableRecord space, Transaction transaction, Point3d pageOrigin, DetailLayoutPlan plan, ObjectId layer)
        {
            var x = pageOrigin.X + plan.ContentLeft;
            AppendGridLine(space, transaction, new Point3d(x, pageOrigin.Y + plan.ContentBottom, pageOrigin.Z), new Point3d(x, pageOrigin.Y + plan.ContentTop, pageOrigin.Z), layer);
            foreach (var width in plan.ColumnWidths)
            {
                x += width;
                AppendGridLine(space, transaction, new Point3d(x, pageOrigin.Y + plan.ContentBottom, pageOrigin.Z), new Point3d(x, pageOrigin.Y + plan.ContentTop, pageOrigin.Z), layer);
            }
            var y = pageOrigin.Y + plan.ContentTop;
            AppendGridLine(space, transaction, new Point3d(pageOrigin.X + plan.ContentLeft, y, pageOrigin.Z), new Point3d(pageOrigin.X + plan.ContentRight, y, pageOrigin.Z), layer);
            foreach (var height in plan.RowHeights)
            {
                y -= height;
                AppendGridLine(space, transaction, new Point3d(pageOrigin.X + plan.ContentLeft, y, pageOrigin.Z), new Point3d(pageOrigin.X + plan.ContentRight, y, pageOrigin.Z), layer);
            }
        }

        private static void AppendGridLine(BlockTableRecord space, Transaction transaction, Point3d start, Point3d end, ObjectId layer)
        { var line = new Line(start, end) { LayerId = layer, ColorIndex = 8 }; space.AppendEntity(line); transaction.AddNewlyCreatedDBObject(line, true); }

        private static void AddIndexMarker(BlockTableRecord space, Transaction transaction, Point3d center, string number, int scale, ObjectId layer)
        {
            var radius = Math.Max(3.5d * scale, 35d);
            var circle = new Circle(center, Vector3d.ZAxis, radius) { LayerId = layer };
            space.AppendEntity(circle); transaction.AddNewlyCreatedDBObject(circle, true);
            var text = new MText { Contents = number, Location = center, Attachment = AttachmentPoint.MiddleCenter, TextHeight = Math.Max(3.5d * scale, 35d), LayerId = layer };
            space.AppendEntity(text); transaction.AddNewlyCreatedDBObject(text, true);
        }

        private static void DeleteTemporaryFrame(Document document, DetailLayoutFrameAnchor anchor)
        {
            if (document == null || anchor == null || anchor.ReferenceId.IsNull || !anchor.ReferenceId.IsValid) return;
            try
            {
                using (var documentLock = AcquireWriteLock(document)) using (var transaction = document.Database.TransactionManager.StartTransaction())
                {
                    var reference = transaction.GetObject(anchor.ReferenceId, OpenMode.ForWrite, false) as BlockReference;
                    if (reference != null && !reference.IsErased) reference.Erase();
                    transaction.Commit();
                }
                anchor.ReferenceId = ObjectId.Null;
            }
            catch { }
        }

        private static bool Finite(Point3d point)
        { return !double.IsNaN(point.X) && !double.IsInfinity(point.X) && !double.IsNaN(point.Y) && !double.IsInfinity(point.Y) && !double.IsNaN(point.Z) && !double.IsInfinity(point.Z); }

        private static DocumentLock AcquireWriteLock(Document document)
        {
            var mode = document.LockMode();
            return mode == DocumentLockMode.Write || mode == DocumentLockMode.ExclusiveWrite
                || mode == DocumentLockMode.ProtectedAutoWrite || mode == DocumentLockMode.AutoWrite
                ? null
                : document.LockDocument();
        }

        private static void TryReadDrawingName(Entity entity, ref string title, ref string scale)
        {
            foreach (var raw in ReadExplodedText(entity))
            {
                var value = CleanText(raw);
                if (string.IsNullOrWhiteSpace(value)) continue;
                var ratio = Regex.Match(value, @"1\s*[:：]\s*\d+");
                if (ratio.Success) { if (string.IsNullOrWhiteSpace(scale)) scale = ratio.Value.Replace(" ", string.Empty).Replace('：', ':'); continue; }
                if (string.IsNullOrWhiteSpace(title) || value.Length > title.Length) title = value;
            }
            if (string.IsNullOrWhiteSpace(scale))
            {
                try
                {
                    var com = entity.AcadObject;
                    var value = com.GetType().InvokeMember("Scale", System.Reflection.BindingFlags.GetProperty, null, com, null, CultureInfo.CurrentCulture);
                    var number = Convert.ToDouble(value, CultureInfo.CurrentCulture);
                    if (number > 0d) scale = "1:" + number.ToString("0", CultureInfo.InvariantCulture);
                }
                catch { }
            }
        }

        internal static List<string> ReadExplodedText(Entity entity, int maxDepth = 2, int maxParts = int.MaxValue)
        {
            var texts = new List<string>();
            using (var exploded = new DBObjectCollection())
            {
                try { entity.Explode(exploded); CollectExplodedText(exploded, texts, maxDepth, ref maxParts); }
                catch (Autodesk.AutoCAD.Runtime.Exception) { }
                finally { foreach (DBObject value in exploded) value.Dispose(); }
            }
            return texts;
        }

        private static void CollectExplodedText(DBObjectCollection values, IList<string> output, int depth, ref int remaining)
        {
            foreach (DBObject value in values)
            {
                if (remaining-- <= 0) return;
                var text = value as DBText; if (text != null) { output.Add(text.TextString); continue; }
                var mtext = value as MText; if (mtext != null) { output.Add(mtext.Text); continue; }
                var entity = value as Entity;
                if (entity == null || depth == 0) continue;
                using (var nested = new DBObjectCollection())
                {
                    try { entity.Explode(nested); CollectExplodedText(nested, output, depth - 1, ref remaining); }
                    catch (Autodesk.AutoCAD.Runtime.Exception) { }
                    finally { foreach (DBObject child in nested) child.Dispose(); }
                }
            }
        }

        private static string CleanText(string value)
        {
            var text = (value ?? string.Empty).Replace("\\P", " ").Replace("{", string.Empty).Replace("}", string.Empty);
            text = Regex.Replace(text, @"\\[A-Za-z][^;]*;", string.Empty);
            return text.Trim();
        }

        internal static void CapturePreview(Entity entity, IList<DetailPreviewPrimitive> output, int depth, bool traceCurves = false)
        {
            if (entity == null || output == null || output.Count >= 2500) return;
            var line = entity as Line;
            if (line != null) { output.Add(LinePrimitive(line.StartPoint, line.EndPoint)); return; }
            if (traceCurves && entity is Curve curve && !(entity is Circle) && !(entity is Xline) && !(entity is Ray))
            {
                try
                {
                    var start = curve.StartParam;
                    var span = curve.EndParam - start;
                    var steps = curve is Polyline vertices ? Math.Min(1400, Math.Max(24, vertices.NumberOfVertices * 12)) : 72;
                    var previous = curve.StartPoint;
                    for (var step = 1; step <= steps && output.Count < 2500; step++)
                    {
                        var next = step == steps ? curve.EndPoint : curve.GetPointAtParameter(start + span * step / steps);
                        output.Add(LinePrimitive(previous, next));
                        previous = next;
                    }
                    return;
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { }
            }
            var polyline = entity as Polyline;
            if (polyline != null)
            {
                for (var i = 1; i < polyline.NumberOfVertices && output.Count < 2500; i++) output.Add(LinePrimitive(polyline.GetPoint3dAt(i - 1), polyline.GetPoint3dAt(i)));
                if (polyline.Closed && polyline.NumberOfVertices > 2) output.Add(LinePrimitive(polyline.GetPoint3dAt(polyline.NumberOfVertices - 1), polyline.GetPoint3dAt(0)));
                return;
            }
            var text = entity as DBText;
            if (text != null) { AddTextPreview(text.GeometricExtents, text.TextString, output); return; }
            var mtext = entity as MText;
            if (mtext != null) { AddTextPreview(mtext.GeometricExtents, CleanText(mtext.Contents), output); return; }
            var circle = entity as Circle;
            if (circle != null) { output.Add(new DetailPreviewPrimitive { Kind = DetailPreviewPrimitiveKind.Ellipse, X1 = circle.Center.X - circle.Radius, Y1 = circle.Center.Y - circle.Radius, X2 = circle.Center.X + circle.Radius, Y2 = circle.Center.Y + circle.Radius }); return; }
            if (depth < 2)
            {
                var exploded = new DBObjectCollection();
                try
                {
                    entity.Explode(exploded);
                    if (exploded.Count > 0) { foreach (DBObject value in exploded) CapturePreview(value as Entity, output, depth + 1, traceCurves); return; }
                }
                catch { }
                finally { foreach (DBObject value in exploded) value.Dispose(); }
            }
            try
            {
                var extents = entity.GeometricExtents;
                output.Add(new DetailPreviewPrimitive { Kind = DetailPreviewPrimitiveKind.Box, X1 = extents.MinPoint.X, Y1 = extents.MinPoint.Y, X2 = extents.MaxPoint.X, Y2 = extents.MaxPoint.Y });
            }
            catch { }
        }

        private static DetailPreviewPrimitive LinePrimitive(Point3d first, Point3d second)
        { return new DetailPreviewPrimitive { Kind = DetailPreviewPrimitiveKind.Line, X1 = first.X, Y1 = first.Y, X2 = second.X, Y2 = second.Y }; }
        private static void AddTextPreview(Extents3d extents, string text, IList<DetailPreviewPrimitive> output)
        { output.Add(new DetailPreviewPrimitive { Kind = DetailPreviewPrimitiveKind.Text, X1 = extents.MinPoint.X, Y1 = extents.MinPoint.Y, X2 = extents.MaxPoint.X, Y2 = extents.MaxPoint.Y, Text = text }); }
    }
}
