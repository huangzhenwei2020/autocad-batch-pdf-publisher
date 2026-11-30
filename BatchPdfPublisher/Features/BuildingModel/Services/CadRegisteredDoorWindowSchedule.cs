using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using BatchPdfPublisher.BuildingModel;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;

namespace BatchPdfPublisher.Features.BuildingModel.Services
{
    internal static class CadRegisteredDoorWindowSchedule
    {
        public static long SaveSills(string modelPath, long version, IEnumerable<DoorWindowScheduleItem> items,
            IReadOnlyDictionary<string, string> labels)
        {
            if (string.IsNullOrWhiteSpace(modelPath)) return version;
            if (File.GetLastWriteTimeUtc(CadFloorPlanRegistry.FilePath(modelPath)).Ticks != version)
                throw new InvalidOperationException("楼层登记已更新，请先加载最新楼层登记门窗表，再保存立面参数。");
            var registry = CadFloorPlanRegistry.Load(modelPath);
            var model = BuildingModelJson.LoadModel(modelPath);
            registry.UpdateScheduleSills(model, items, labels);
            return File.GetLastWriteTimeUtc(CadFloorPlanRegistry.FilePath(modelPath)).Ticks;
        }
        public static DoorWindowScheduleReadResult Load()
        {
            var project = new PublishPlanStore().GetActiveProject();
            var document=Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            var path = StudioLaunch.ActiveModelPath(project?.ProjectFolder, project?.Name,document?.Database.FingerprintGuid.ToString());
            if (path == null) return null;
            var registry = CadFloorPlanRegistry.Load(path);
            if (registry.Floors.Count == 0) return null;
            var model = BuildingModelJson.LoadModel(path);
            foreach (var capture in registry.Floors) capture.ValidateSchedule();
            var result = new DoorWindowScheduleReadResult { SourceDxfName = "CAD 楼层登记门窗表", Adapter = model.Name,
                Diagnostic = path, CadRegistrationVersion = File.GetLastWriteTimeUtc(CadFloorPlanRegistry.FilePath(path)).Ticks };
            var floors = registry.ScheduleFloorGroups(model);
            result.CadRegistrationLabels = ReadMissingCodes(document, registry);
            var reference = ReadReferenceSchedule(document, registry, floors, result.CadRegistrationLabels);
            result.Items.AddRange(reference ?? registry.BuildScheduleForFloors(floors, result.CadRegistrationLabels));
            result.UsedCadRegistrationReference = reference != null;
            foreach (var floor in floors)
                result.FloorColumns.Add(new DoorWindowFloorColumn
                {
                    FloorName = floor.Name,
                    FloorCount = floor.Storeys.Count,
                    CadRegistrationStoreyId = floor.SourceId,
                    CadRegistrationFloorNames = floor.Storeys.Select(storey => storey.Name).ToArray()
                });
            return result;
        }

        private static List<DoorWindowScheduleItem> ReadReferenceSchedule(Document document, CadFloorPlanRegistry registry,
            IReadOnlyList<CadScheduleFloorGroup> floors, IReadOnlyDictionary<string, string> labels)
        {
            if (document == null) return null;
            using (document.LockDocument())
                return ReadReferenceSchedule(document.Database, registry, floors, labels);
        }

        internal static List<DoorWindowScheduleItem> ReadReferenceSchedule(Database database, CadFloorPlanRegistry registry,
            IReadOnlyList<CadScheduleFloorGroup> floors, IReadOnlyDictionary<string, string> labels)
        {
            if (floors.Count == 0 || !Guid.TryParse(database.FingerprintGuid.ToString(), out var fingerprint) || fingerprint == Guid.Empty
                || floors.Any(floor => !Guid.TryParse(registry.Find(floor.SourceId)?.Probe?.DrawingFingerprint, out var recorded)
                    || recorded != fingerprint)) return null;
            if (!floors.Any(floor => registry.Find(floor.SourceId).Openings.Any(opening => opening.Include
                && !CadOpeningDefaults.HasCode(opening.Code)
                && (labels == null || !labels.ContainsKey(CadFloorPlanRegistry.ScheduleOpeningKey(floor.SourceId, opening.SourceHandle)))))) return null;

            List<DoorWindowScheduleItem> matched = null;
            using (var transaction = database.TransactionManager.StartOpenCloseTransaction())
            {
                var space = (BlockTableRecord)transaction.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(database), OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    if (id.IsErased || id.ObjectClass.DxfName != "ACAD_TABLE") continue;
                    try
                    {
                        if (!(transaction.GetObject(id, OpenMode.ForRead) is Table table)) continue;
                        var rows = TianzhengDoorWindowService.ReadNativeFloorReference(table);
                        if (rows == null) continue;
                        var candidate = registry.ReconcileScheduleWithTable(floors, labels, rows);
                        if (candidate == null) continue;
                        if (matched != null) return null;
                        matched = candidate;
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception) { /* A damaged table is not a usable registration reference. */ }
                }
            }
            return matched;
        }

        private static Dictionary<string, string> ReadMissingCodes(Document document, CadFloorPlanRegistry registry)
        {
            var labels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (document == null) return labels;
            var database = document.Database;
            if (!Guid.TryParse(database.FingerprintGuid.ToString(), out var drawingFingerprint) || drawingFingerprint == Guid.Empty) return labels;
            var captures = registry.Floors.Where(floor => Guid.TryParse(floor.Probe.DrawingFingerprint, out var fingerprint)
                && fingerprint == drawingFingerprint).ToList();
            if (captures.Count == 0) return labels;

            using (document.LockDocument())
            using (var transaction = database.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (var capture in captures)
                foreach (var opening in capture.Openings.Where(item => item.Include && !CadOpeningDefaults.HasCode(item.Code)))
                {
                    if (!long.TryParse(opening.SourceHandle, System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out var handle)) continue;
                    try
                    {
                        var id = database.GetObjectId(false, new Handle(handle), 0);
                        if (id.IsNull || id.IsErased || id.ObjectClass.DxfName != "TCH_OPENING") continue;
                        if (!(transaction.GetObject(id, OpenMode.ForRead) is Entity entity)) continue;
                        var label = TianzhengBuildingProbeService.ReadRegisteredOpeningCode(entity);
                        if (!string.IsNullOrEmpty(label)) labels[CadFloorPlanRegistry.ScheduleOpeningKey(capture.Floor.Storey.Id, opening.SourceHandle)] = label;
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception) { /* Keep the registered opening and its automatic number if native reading is unavailable. */ }
                }
            }
            return labels;
        }
    }
}
