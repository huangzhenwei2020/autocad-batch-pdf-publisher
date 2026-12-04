using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using BatchPdfPublisher.BuildingModel;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Views;

internal static class CadOpeningScheduleRulesTests
{
    private static void Check(bool ok,string message) { if(!ok)throw new Exception(message); }
    public static void Run()
    {
        var items=new[] {
            new CadFloorOpeningItem { Code="C01",Width=1200,Height=1500 },
            new CadFloorOpeningItem { Code="c01",Width=900,Height=1500 },
            new CadFloorOpeningItem { Code="C01",Width=900,Height=1500,Sill=0 },
            new CadFloorOpeningItem { Code="C01A",Width=700,Height=1500 },
            new CadFloorOpeningItem { Kind="门",Width=1500,Height=2200 },
            new CadFloorOpeningItem { Kind="门",Width=1499,Height=2200 } };
        var codes=CadFloorPlanRegistry.ResolveCodes(items,i=>i.ModelCode,i=>i.Width.Value,i=>i.Height.Value);
        Check(codes[items[0]]=="C01C" && codes[items[1]]=="C01B" && codes[items[2]]=="C01B","Different sizes need suffixes, identical sizes share codes; explicit suffixes cannot collide.");
        Check(codes[items[4]]=="M1522B" && codes[items[5]]=="M1522A","Automatically sized labels must retain exact size variants.");
        var reversed=CadFloorPlanRegistry.ResolveCodes(items.Reverse(),i=>i.ModelCode,i=>i.Width.Value,i=>i.Height.Value);
        Check(items.All(i=>codes[i]==reversed[i]),"Naming must be stable across floor ordering.");
        Check(CadOpeningDefaults.Code(new CadFloorOpeningItem { Kind="门",Width=1500,Height=2200 })=="M1522","Requested compact door code.");
        Check(CadOpeningDefaults.AlphabeticSuffix(26)=="AA","More than 26 variants need alphabetic continuation.");
        Check(CadOpeningDefaults.ReadDisplayCode(" ＦＭ－乙１ ") == "FM-乙1"
            && CadOpeningDefaults.ReadDisplayCode("M0822丙") == "M0822丙"
            && CadOpeningDefaults.ReadDisplayCode("—") == null
            && CadOpeningDefaults.ReadDisplayCode("乙级防火门") == null,
            "Accept graded drawing labels without treating missing codes or descriptions as identifiers.");
        Check(BatchPdfPublisher.Services.DoorWindowElevationSuggestionService.InferTypeFromCode("FM乙1", "普通门") == "乙级防火门"
            && BatchPdfPublisher.Services.DoorWindowElevationSuggestionService.InferTypeFromCode("FHM甲1", null) == "甲级防火门"
            && BatchPdfPublisher.Services.DoorWindowElevationSuggestionService.InferTypeFromCode("M0822丙", "乙级防火门") == "丙级防火门"
            && BatchPdfPublisher.Services.DoorWindowElevationSuggestionService.InferTypeFromCode("FM0922", "乙级防火门") == "普通门"
            && BatchPdfPublisher.Services.DoorWindowElevationSuggestionService.InferTypeFromCode("FMZ0822", "乙级防火门") == "普通门",
            "Only a Chinese fire grade in a door code may classify a fire door.");
        foreach (var (code, expected) in new[] { ("MLC01B", "门联窗"), ("MLC02", "门联窗"), ("洞口", "洞口"), ("DK3722", "洞口"),
            ("TLM12", "推拉门"), ("M1522", "普通门"), ("FM乙0822", "乙级防火门") })
        {
            Check(BatchPdfPublisher.Services.DoorWindowElevationSuggestionService.InferTypeFromCode(code, "乙级防火门") == expected,
                "A repeated fire-door category overrode classification for " + code);
            Check(BatchPdfPublisher.Services.DoorWindowElevationSuggestionService.ResolveSavedType(
                new DoorWindowScheduleItem { Code = code, ElevationType = "乙级防火门" }, "乙级防火门") == expected,
                "A saved fire-door type overrode classification for " + code);
        }
        Check(BatchPdfPublisher.Services.DoorWindowElevationSuggestionService.InferTypeFromCode(" Ｃ２１２１ ", "乙级防火门") == "普通窗"
            && BatchPdfPublisher.Services.DoorWindowElevationSuggestionService.ResolveSavedType(
                new BatchPdfPublisher.Models.DoorWindowScheduleItem { Code = "C2121", ElevationType = "普通窗" }, "乙级防火门") == "普通窗"
            && BatchPdfPublisher.Services.DoorWindowElevationSuggestionService.InferTypeFromCode("FC乙1", "普通窗") == "乙级防火窗",
            "C-series windows must not inherit fire-door categories or preferences.");
        var size = new OpeningLayoutEditing(1000, 1200, new[] {
            new BatchPdfPublisher.Models.DoorWindowLayoutCell { Right = 500, Top = 1200 },
            new BatchPdfPublisher.Models.DoorWindowLayoutCell { Left = 500, Right = 1000, Top = 1200 } });
        Check(!size.SetCellSize(0, 980, 1200, out _) && size.Cells[0].Right == 500
            && size.SetCellSize(0, 550, 1200, out _) && size.Cells[0].Right == 550 && size.Cells[1].Left == 550,
            "Numeric dimension entry must apply the exact value or leave the layout intact.");
        VerifyCellDimensionPriority();
        CheckSashWidthPriority();

        var folder=Path.GetFullPath(".artifacts/cad-floor-workflow-20261001/table-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var path=Path.Combine(folder,"model.json");
        var model=new BuildingModelDocument { Storeys=new List<StoreyModel> { new StoreyModel { Id="1F",Name="一层",Height=3000 } } };
        BuildingModelJson.SaveModel(path,model);
        var floor=CadFloorRegistrationContext.Create(path,model,"1F",new PointModel(),1);floor.SetSourceDatum(new PointModel(),new PointModel(10,0));
        floor.RegionMin=new PointModel();floor.RegionMax=new PointModel(4000,4000);floor.RegionPolygon=new List<PointModel> { new PointModel(),new PointModel(4000,0),new PointModel(4000,4000),new PointModel(0,4000) };
        var capture=new CadFloorPlanCapture { Floor=floor,Probe=new CadBuildingProbeDocument(),Openings=new List<CadFloorOpeningItem> {
            new CadFloorOpeningItem { SourceHandle="A1",Code="C01",Width=900,Height=1500 },
            new CadFloorOpeningItem { SourceHandle="A2",Code="C01",Width=1200,Height=1500 } } };
        var registry=new CadFloorPlanRegistry { ModelPath=path };registry.SaveFloor(capture);
        var before=File.ReadAllText(CadFloorPlanRegistry.FilePath(path));
        var scheduleRegistry = registry.Clone();
        for (var index = 0; index < 3; index++)
            scheduleRegistry.Floors[0].Openings.Add(new CadFloorOpeningItem { SourceHandle = "B" + index, Kind = "窗", Width = 1000, Height = 2200 });
        scheduleRegistry.Floors[0].Openings.Add(new CadFloorOpeningItem { SourceHandle = "C0", Kind = "窗", Width = 1100, Height = 2100 });
        BatchPdfPublisher.Models.DoorWindowScheduleItem Reference(string code, int width, int height, int count, string type)
        {
            var item = new BatchPdfPublisher.Models.DoorWindowScheduleItem { Code = code, Width = width, Height = height, ElevationType = type };
            item.FloorQuantities.Add(new BatchPdfPublisher.Models.DoorWindowFloorQuantity { FloorName = "一层", FloorCount = 1, PerFloorQuantity = count });
            return item;
        }
        var reference = new[] { Reference("C01", 900, 1500, 1, "普通窗"), Reference("C01", 1200, 1500, 1, "普通窗"),
            Reference("FHM甲1", 1000, 2200, 2, "甲级防火门"), Reference("FM乙1", 1000, 2200, 1, "乙级防火门") };
        var groups = scheduleRegistry.ScheduleFloorGroups(model);
        var reconciled = scheduleRegistry.ReconcileScheduleWithTable(groups, null, reference);
        Check(reconciled != null && reconciled.Sum(item => item.Quantity) == 6
            && reconciled.Any(item => item.Code == "FHM甲1" && item.Quantity == 2 && item.CadRegistrationCode == null)
            && reconciled.Any(item => item.Code == "FM乙1" && item.Quantity == 1)
            && reconciled.Any(item => item.Code == "C1121" && item.Quantity == 1),
            "A verified table restores aggregate labels without losing other unnamed openings or assigning handles.");
        reference[2].FloorQuantities[0].PerFloorQuantity = 1;
        Check(scheduleRegistry.ReconcileScheduleWithTable(groups, null, reference) == null,
            "Reject a reference when its deficit cannot account for all unnamed openings of that size.");
        Check(File.ReadAllText(CadFloorPlanRegistry.FilePath(path)) == before, "Schedule reconciliation must never write the registration.");
        var rows=registry.OpeningRows(model);
        Check(rows.Select(r=>r.Code).OrderBy(c=>c).SequenceEqual(new[] { "C01A","C01B" }),"Table and schedule must share size suffixes.");
        rows[0].Code="M01";rows[0].Width=1500;rows[0].Height=2200;
        var stamp=File.GetLastWriteTimeUtc(CadFloorPlanRegistry.FilePath(path)).Ticks;
        var draft=registry.Clone();draft.SaveOpeningRows(rows,stamp,false);
        Check(File.ReadAllText(CadFloorPlanRegistry.FilePath(path))==before && registry.Floors[0].Openings[0].Width==900,"Staged table edits and failed reads must not modify saved data.");
        registry.ReplaceFrom(draft,stamp);
        Check(CadFloorPlanRegistry.Load(path).Floors[0].Openings[0].Width==1500,"Saving edits writes native-instance dimensions atomically.");
        rows=registry.OpeningRows(model);rows[0].Height=double.NaN;
        before=File.ReadAllText(CadFloorPlanRegistry.FilePath(path));stamp=File.GetLastWriteTimeUtc(CadFloorPlanRegistry.FilePath(path)).Ticks;
        try { registry.SaveOpeningRows(rows,stamp);throw new Exception("Invalid size accepted."); } catch(InvalidDataException) { }
        Check(File.ReadAllText(CadFloorPlanRegistry.FilePath(path))==before,"Invalid edits must preserve saved tables.");
        var window=new CadRegisteredOpeningTableWindow(registry,model);
        var root=(FrameworkElement)window.Content;root.Measure(new Size(980,580));root.Arrange(new Rect(new Size(980,580)));root.UpdateLayout();
        var grid=((Grid)root).Children.OfType<DataGrid>().Single();
        Check(grid.Columns.All(c=>!new[] { "SourceHandle","Handle","CodeSource" }.Contains((c as DataGridBoundColumn)?.Binding is System.Windows.Data.Binding b ? b.Path.Path : "")),"Internal object identifiers must be hidden.");
        window.Close();
        Console.WriteLine("PASS: shared compact codes, stable size suffixes, collision protection, transactional door/window table edits.");
    }

    private static void VerifyCellDimensionPriority()
    {
        OpeningLayoutEditing Grid() => new OpeningLayoutEditing(1200, 900,
            from row in Enumerable.Range(0, 3)
            from column in Enumerable.Range(0, 3)
            select new BatchPdfPublisher.Models.DoorWindowLayoutCell
            { Left = column * 400, Right = (column + 1) * 400, Bottom = (2 - row) * 300, Top = (3 - row) * 300 });
        var widths = Grid();
        Check(widths.SetCellSize(0, 350, 300, out _) && widths.SetCellSize(1, 420, 300, out _)
            && widths.Cells[0].Right == 350 && widths.Cells[1].Right == 770 && widths.Cells[2].Left == 770
            && widths.Cells[3].Right == 400 && widths.Cells[4].Right == 800,
            "Widths must follow left to right and stop at row crossings.");
        var crossing = Grid();
        Check(crossing.SetCellSize(4, 450, 300, out _) && crossing.Cells[4].Right == 850
            && crossing.Cells[1].Right == 800 && crossing.Cells[7].Right == 800
            && crossing.Undo() && crossing.Cells[4].Right == 800 && crossing.Undo(redo: true) && crossing.Cells[4].Right == 850,
            "Adjusting a lower row must preserve the upper row and be undoable.");
        var heights = Grid();
        Check(heights.SetCellSize(0, 400, 250, out _) && heights.SetCellSize(3, 400, 375, out _)
            && heights.Cells[0].Bottom == 650 && heights.Cells[3].Bottom == 275 && heights.Cells[6].Top == 275
            && heights.Cells[1].Bottom == 600 && heights.Cells[4].Bottom == 300,
            "Heights must follow top to bottom and stop at column crossings.");
        Check(!heights.SetCellSize(6, 400, 250, out _) && heights.Cells[3].Bottom == 275,
            "The last row must take the remaining height without moving its upper edge.");
        var spanning = new OpeningLayoutEditing(800, 900, new[] {
            new BatchPdfPublisher.Models.DoorWindowLayoutCell { Right = 400, Bottom = 400, Top = 900 },
            new BatchPdfPublisher.Models.DoorWindowLayoutCell { Right = 400, Top = 400 },
            new BatchPdfPublisher.Models.DoorWindowLayoutCell { Left = 400, Right = 800, Top = 900 } });
        Check(!spanning.SetCellSize(1, 430, 400, out _) && spanning.Cells[0].Right == 400
            && spanning.SetCellSize(0, 430, 500, out _) && spanning.Cells[1].Right == 430 && spanning.Cells[2].Left == 430,
            "A spanning panel may adjust from the first row only.");
    }
    private static void CheckSashWidthPriority()
    {
        foreach (var example in new (string Code, string Type)[] { ("MLC01", "门联窗"), ("C01", "普通窗"), ("TLM01", "推拉门"), ("TC01", "凸窗") })
        {
            var layout = new List<DoorWindowLayoutCell>();
            var x = 0d;
            foreach (var width in new[] { 1215d, 1215, 750, 750, 750, 750, 1215, 1215 })
            {
                var mode = width != 750 ? "固定" : layout.Count % 2 == 0 ? "左平开" : "右推拉";
                layout.Add(new DoorWindowLayoutCell { Left = x, Right = x + width, Top = 2200,
                    Opening = mode, IsDoor = width == 750 && example.Type.Contains("门"), Material = "玻璃" });
                x += width;
            }
            foreach (var width in new[] { 1215d, 1215, 1500, 1500, 1215, 1215 })
            {
                var left = layout.Where(cell => cell.Bottom > 0).Select(cell => cell.Right).DefaultIfEmpty().Max();
                layout.Add(new DoorWindowLayoutCell { Left = left, Right = left + width, Bottom = 2200, Top = 2960,
                    Opening = "上悬", Material = "玻璃" });
            }
            var source = new DoorWindowScheduleItem { Code = example.Code + "B", SourceOpeningCode = example.Code, ElevationType = example.Type,
                Width = 7900, Height = 3000, CustomCellLayout = DoorWindowElevationGeometryBuilder.SerializeCellLayout(layout),
                DivisionPreset = "自定义", OpeningMode = "自定义" };
            var narrower = new DoorWindowScheduleItem { Code = example.Code + "A", ElevationType = example.Type, Width = 7500, Height = 2900,
                SourceNote = "原编号 " + example.Code + " 存在不同洞口尺寸，已自动增加后缀", BayLeftDepth = 750, Quantity = 8 };
            var wider = new DoorWindowScheduleItem { Code = example.Code + "C", CadRegistrationCode = example.Code, ElevationType = example.Type,
                Width = 8500, Height = 3100, HasInstallationGap = false };
            var impossible = new DoorWindowScheduleItem { Code = example.Code + "D", SourceOpeningCode = example.Code, ElevationType = example.Type,
                Width = 2600, Height = 3000 };
            var separate = new DoorWindowScheduleItem { Code = example.Code + "E", ElevationType = example.Type, Width = 9000, Height = 3000 };
            var rows = new[] { narrower, wider, source, impossible, separate };
            BatchPdfPublisher.Services.DoorWindowElevationSuggestionService.ApplySashDivision(source, source);
            BatchPdfPublisher.Services.DoorWindowElevationSuggestionService.ApplySashWidthVariants(rows, source, item => false);
            Check(narrower.Quantity == 8 && narrower.BayLeftDepth == 750 && separate.CustomCellLayout == null, "同编号适配不得修改尺寸来源、数量或不同编号的类型。");
            Check(impossible.DivisionFitNote != null && impossible.CustomCellLayout != null, "净宽不足时需给出明确提示和可检查的分格。");
            foreach (var item in new[] { narrower, source, wider })
            {
                var fitted = DoorWindowElevationGeometryBuilder.ParseCellLayout(item.CustomCellLayout);
                var clearWidth = item.Width - (item.HasInstallationGap ? 40 : 0);
                var clearHeight = item.Height - (item.HasInstallationGap ? 40 : 0);
                DoorWindowElevationGeometryBuilder.ValidateCellLayout(fitted, clearWidth, clearHeight);
                var lower = fitted.Where(cell => cell.Bottom == 0).OrderBy(cell => cell.Left).ToArray();
                var fixedWidth = (clearWidth - 3000) / 4;
                Check(lower.Length == 8 && lower.All(cell => Math.Abs(cell.Right - cell.Left - (cell.Opening == "固定" ? fixedWidth : 750)) < .002),
                    example.Type + " 的固定格应吸收宽差并保留 750 开启扇。");
                Check(lower.Where(cell => cell.Opening != "固定").All(sash => fitted.Any(light =>
                    Math.Abs(light.Bottom - sash.Top) < .002 && light.Left == sash.Left && light.Right == sash.Right && light.Opening == "上悬")),
                    example.Type + " 的亮子应与下方逐扇对齐并保留开启方式。");
                Check(item.DivisionFitNote == null && fitted.Max(cell => cell.Right) == clearWidth && fitted.Max(cell => cell.Top) == clearHeight,
                    example.Type + " 应按实际净框宽高出图。");
            }
            var saved = source.CustomCellLayout;
            BatchPdfPublisher.Services.DoorWindowElevationSuggestionService.ApplySashWidthVariants(rows.Reverse(), null, item => false);
            Check(source.IsSashDivisionReference && source.CustomCellLayout == saved && impossible.DivisionFitNote != null,
                "同编号主分格需保留，避免重开后因行序变化选用已经缩窄的扇。");
        }
        Console.WriteLine("PASS MLC C TLM TC same-code fixed-panel resize and aligned transoms");
    }

}
