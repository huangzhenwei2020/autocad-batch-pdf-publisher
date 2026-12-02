using System;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace BatchPdfPublisher.Services
{
    internal static class FramePaperSizeLabel
    {
        private const string LayerName = "WL-图框规格";

        internal static bool IsLabel(Entity entity)
        {
            return entity is DBText && string.Equals(entity.Layer, LayerName, StringComparison.OrdinalIgnoreCase);
        }

        internal static string Format(string paper, string extension)
        {
            var size = (paper ?? string.Empty).Trim().ToUpperInvariant();
            var suffix = PaperSizeCatalog.NormalizeExtension(extension);
            return string.IsNullOrEmpty(size) || string.IsNullOrEmpty(suffix) ? size : size + "+" + suffix;
        }

        internal static ObjectId Append(BlockTableRecord space, Transaction transaction, string label,
            Point3d lowerLeft, double width, double height, bool reuseExisting = false)
        {
            var shortSide = Math.Min(width, height);
            if (string.IsNullOrWhiteSpace(label) || !(shortSide > 0d) || double.IsInfinity(shortSide))
                return ObjectId.Null;

            var offset = shortSide * 0.01d;
            var position = new Point3d(lowerLeft.X + offset, lowerLeft.Y + height + offset, lowerLeft.Z);
            var database = space.Database;
            var layers = (LayerTable)transaction.GetObject(database.LayerTableId, OpenMode.ForRead);
            ObjectId layerId;
            if (layers.Has(LayerName))
            {
                layerId = layers[LayerName];
                var layer = (LayerTableRecord)transaction.GetObject(layerId, OpenMode.ForRead);
                if (layer.IsPlottable)
                {
                    layer.UpgradeOpen();
                    layer.IsPlottable = false;
                }
                if (reuseExisting)
                {
                    // 将刚画的外框线转换为登记图框时沿用原位置的规格标记。
                    foreach (ObjectId id in space)
                    {
                        if (id.IsErased || id.ObjectClass.DxfName != "TEXT") continue;
                        var existing = transaction.GetObject(id, OpenMode.ForRead) as DBText;
                        if (existing != null && existing.LayerId == layerId && existing.TextString == label &&
                            existing.Position.DistanceTo(position) <= shortSide * 1e-6d)
                            return id;
                    }
                }
            }
            else
            {
                layers.UpgradeOpen();
                var layer = new LayerTableRecord { Name = LayerName, IsPlottable = false };
                layerId = layers.Add(layer);
                transaction.AddNewlyCreatedDBObject(layer, true);
            }

            var styles = (TextStyleTable)transaction.GetObject(database.TextStyleTableId, OpenMode.ForRead);
            var text = new DBText
            {
                Position = position,
                Height = shortSide * 0.085d,
                TextString = label,
                LayerId = layerId,
                ColorIndex = 1,
                TextStyleId = styles["Standard"]
            };
            space.AppendEntity(text);
            transaction.AddNewlyCreatedDBObject(text, true);
            return text.ObjectId;
        }
    }
}
