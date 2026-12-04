using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.DatabaseServices;
using BatchPdfPublisher.Services;
using BatchPdfPublisher.Features.BuildingModel.Services;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Views;

namespace BatchPdfPublisher
{
    public sealed class Commands : IExtensionApplication
    {
        private static PublisherWindow _publisherWindow;
        private static TianzhengRoomRenameForm _roomRenameForm;
        private static DoorWindowElevationForm _doorWindowElevationForm;
        private static LineVisionForm _lineVisionForm;
        private static IList<SheetItem> _catalogSheets;
        private static CatalogSettings _catalogSettings;
        private static Action _catalogDone;
        private static readonly string DiagnosticLog = Path.Combine(UserDataPaths.LogsDirectory, "BatchPdfPublisher.trace.log");
        private static bool IsCoreConsole => string.Equals(
            System.Diagnostics.Process.GetCurrentProcess().ProcessName, "accoreconsole",
            StringComparison.OrdinalIgnoreCase);
        public void Initialize()
        {
            WriteStartupReceipt("Initialize");
            // accoreconsole has no Ribbon or menu host; initialize only CAD commands there.
            if (IsCoreConsole) return;
            try { Application.SetSystemVariable("RIBBONSTATE", 1); } catch { }
            RibbonService.InstallWhenReady();
            MenuService.InstallWhenReady();
            ShortcutAliasService.InstallWhenReady();
            ProjectAutoSaveService.Install();
            CloudSyncCoordinator.Install();
            CadSaveCloudSyncService.Install();
            ComponentViewCadService.Install();
        }
        public void Terminate()
        {
            if (IsCoreConsole) return;
            DimensionEditService.Close();

            ComponentViewCadService.Remove();
            CadSaveCloudSyncService.Remove(); CloudSyncCoordinator.Remove(); ProjectAutoSaveService.Remove();
            ShortcutAliasService.Remove(); RibbonService.Remove(); MenuService.Remove();
        }

        [CommandMethod("BPP")]
        public void BppCommand() => OpenPublisher();

        [CommandMethod("WLDIMEDIT", CommandFlags.UsePickSet | CommandFlags.NoUndoMarker)]
        public void EditDimensionChain() { DimensionEditService.Show(Application.DocumentManager.MdiActiveDocument); }
        [CommandMethod("WLDIMACT", CommandFlags.NoUndoMarker)]
        public void EditDimensionAction() { DimensionEditService.RunQueued(); }
        [CommandMethod("WLDIMCOMMIT")]
        public void EditDimensionCommit() { DimensionEditService.RunPendingWrite(); }

        [CommandMethod("WLCOMPONENTVIEWS")]
        public void InsertComponentViews()=>ComponentViewCadService.Execute(Application.DocumentManager.MdiActiveDocument);

        [CommandMethod("WLHOTKEYS")]
        public void ConfigureShortcuts()
        {
            Application.ShowModalDialog(new ShortcutSettingsForm());
        }

        [CommandMethod("WLLINECORRECT", CommandFlags.UsePickSet)]
        public void CorrectLines()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            try
            {
                using (var form = new LineCorrectionForm(document))
                {
                    if (Application.ShowModalDialog(form) != System.Windows.Forms.DialogResult.OK) return;
                    int skipped;
                    var count = LineCorrectionService.Apply(document, form.SelectedIds, form.Options, out skipped);
                    document.Editor.WriteMessage("\n线条校正完成：修改 " + count + " 个对象，跳过或保留方向 " + skipped + " 个。\n");
                }
            }
            catch (System.Exception ex) { document.Editor.WriteMessage("\n线条校正未完成：" + ex.Message + "\n"); }
        }

        /// <summary>
        /// 显示/隐藏 AutoCAD 经典菜单栏。AutoCAD 2022～2025 都还支持菜单栏，
        /// 只是 MENUBAR 初值为 0 默认隐藏，所以插件菜单加载了也看不见。
        /// </summary>
        [CommandMethod("WLMENUBAR")]
        public void ToggleMenuBar()
        {
            var visible = MenuService.ToggleMenuBar();
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            document.Editor.WriteMessage(visible
                ? "\n万落建筑工具：已显示菜单栏，本插件菜单位于菜单栏右侧（分隔线之后）。\n"
                : "\n万落建筑工具：已隐藏菜单栏（再次输入 WLMENUBAR 可显示）。\n");
        }

        [CommandMethod("WLCLOUDSYNC", CommandFlags.Session)]
        public void ConfigureCloudSync()
        {
            Application.ShowModalDialog(new CloudSyncSettingsForm());
        }

        [CommandMethod("WLCLOUDCENTER", CommandFlags.Session)]
        public void OpenCloudSyncCenter()
        {
            Application.ShowModalDialog(new CloudSyncCenterForm());
        }

        [CommandMethod("WLJZSM", CommandFlags.Session)]
        public void OpenArchitectureAssistant()
        {
            var loaded = System.AppDomain.CurrentDomain.GetAssemblies().Any(x =>
                x.GetName().Name.StartsWith("CadArchSpec.Host.AutoCAD", System.StringComparison.OrdinalIgnoreCase));
            if (!loaded)
            {
                Application.ShowAlertDialog("建筑设计说明助手尚未加载。\r\n\r\n请使用最新版“万落建筑工具启动器”重新安装完整组件。当前支持 AutoCAD 2021–2026。");
                return;
            }
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document != null) document.SendStringToExecute("JZSM ", true, false, false);
        }

        [CommandMethod("WLCAD2XLSX", CommandFlags.Session)]
        public void ExportCadTableToXlsx()
        {
            var loaded = System.AppDomain.CurrentDomain.GetAssemblies().Any(x =>
                x.GetName().Name.StartsWith("CadArchSpec.Host.AutoCAD", System.StringComparison.OrdinalIgnoreCase));
            if (!loaded)
            {
                Application.ShowAlertDialog("CAD 表格转 Excel 组件尚未加载。\r\n\r\n请使用最新版“万落建筑工具启动器”重新安装完整组件。当前支持 AutoCAD 2021–2026。");
                return;
            }
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document != null) document.SendStringToExecute("CAD2XLSX ", true, false, false);
        }

        [CommandMethod("WLLTDY", CommandFlags.Session)]
        public void OpenStairDetailAssistant()
        {
            var loaded = System.AppDomain.CurrentDomain.GetAssemblies().Any(x =>
                x.GetName().Name.StartsWith("WL.Stair.Cad", System.StringComparison.OrdinalIgnoreCase));
            if (!loaded)
            {
                Application.ShowAlertDialog("一键楼梯大样组件尚未加载。\r\n\r\n请使用最新版“万落建筑工具启动器”重新安装完整组件。当前支持 AutoCAD 2021–2026。");
                return;
            }
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document != null) document.SendStringToExecute("LTDY ", true, false, false);
        }

        [CommandMethod("TKK")]
        public void CreateFrameCommand()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            Application.ShowModelessWindow(new BppFrameCreationWindow(document, null, showRegistered: true));
        }

        [CommandMethod("WLPROJECT", CommandFlags.Session)]
        public void OpenProjectWorkspace() => ProjectWorkspaceCad.Show();

        [CommandMethod("WLDYLayout")]
        [CommandMethod("DYPB")]
        public void OpenDetailLayout()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            Application.ShowModelessDialog(new DetailLayoutForm(document));
        }

        /// <summary>
        /// 建筑模型的两个搬运工（见 docs\建筑模型与立面剖面生成-开发计划.md §5.0）：
        /// 模型与投影都在独立程序里，插件只负责"进出"——提取图纸、落图。
        /// </summary>
        [CommandMethod("TQTZ")]
        public void ExportDrawingForBuildingModel()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            BuildingModelCadBridge.ExportDrawing(document);
        }

        [CommandMethod("LTTZ")]
        public void PlaceBuildingModelView()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            BuildingModelCadBridge.PlaceView(document);
        }

        /// <summary>把当前项目的门窗参数与立面做法模板导出成建模程序可读的类型库。</summary>
        [CommandMethod("TQLX")]
        public void ExportOpeningTypeLibrary()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            BuildingModelCadBridge.ExportOpeningLibrary(document);
        }

        /// <summary>打开建模程序（万落建筑模型）并直接载入当前项目的模型。</summary>
        [CommandMethod("JZMX")]
        public void OpenBuildingModelStudio()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            BuildingModelStudioLauncher.Open(document);
        }

        [CommandMethod("JZGL")]
        public void ManageBuildingModels()
        {
            try { TianzhengBuildingProbeService.Execute(Application.DocumentManager.MdiActiveDocument,true); }
            catch(System.Exception ex){Application.ShowAlertDialog("模型管理：\n"+ex.Message);}
        }

        [CommandMethod("WLMODELSQA")]
        public void CheckBuildingModelManagement()
        {
            var document=Application.DocumentManager.MdiActiveDocument;if(document==null)return;
            try{CadModelManagementService.CheckNative(document);}
            catch(System.Exception ex){document.Editor.WriteMessage("\nMODEL_MANAGEMENT_NATIVE_FAILED "+ex);}
        }

        [CommandMethod("WLTZPROBE")]
        public void InspectNativeBuildingObjects()
        {
            TianzhengBuildingProbeService.Execute(Application.DocumentManager.MdiActiveDocument);
        }

        [CommandMethod("WLMCREGISTER")]
        public void RegisterNativeOpeningParameters()
        {
            TianzhengBuildingProbeService.Execute(Application.DocumentManager.MdiActiveDocument, true);
        }

        [CommandMethod("WLCOMPONENTPLAN")]
        public void ExportComponentPlanSymbol()
        {
            CadComponentSymbolExporter.Execute(Application.DocumentManager.MdiActiveDocument);
        }

        [CommandMethod("WLLIBRARY")]
        public void OpenSharedComponentLibrary()
        {
            CadComponentLibraryService.Execute(Application.DocumentManager.MdiActiveDocument);
        }

        [CommandMethod("AAA")]
        [CommandMethod("WLEXTERNALLIB")]
        public void OpenExternalCadLibrary()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            try { ExternalCadLibraryWindow.Open(document); }
            catch (System.Exception ex) { document.Editor.WriteMessage("\n外部 CAD 图库：" + ex.Message); }
        }

        [CommandMethod("WLEXTERNALLIBQA")]
        public void CheckExternalCadLibrary()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            try { ExternalCadLibraryCheck.Run(document); }
            catch (System.Exception ex) { document.Editor.WriteMessage("\nEXTERNAL_CAD_LIBRARY_FAILED " + ex); }
        }

        [CommandMethod("WLLIBRARYQA")]
        public void CheckSharedComponentLibrary()
        {
            var document=Application.DocumentManager.MdiActiveDocument;if(document==null)return;
            try{CadComponentLibraryService.RunNativeCheck(document);}catch(System.Exception ex){document.Editor.WriteMessage("\nCAD_COMPONENT_LIBRARY_FAILED "+ex);}
        }
        [CommandMethod("WLEDITLIBDOOR")]
        public void EditLibraryDoor(){try{CadComponentLibraryService.EditPlacedDoor(Application.DocumentManager.MdiActiveDocument);}catch(System.Exception ex){Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\n"+ex.Message);}}
        [CommandMethod("WLCADPLANEDIT")]
        public void EditCadPlanRegion(){try{CadPlanRegionService.Execute(Application.DocumentManager.MdiActiveDocument);}catch(System.Exception ex){Application.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\n"+ex.Message);}}
        [CommandMethod("WLCADPLANQA")]
        public void CheckCadPlanRegion(){var document=Application.DocumentManager.MdiActiveDocument;if(document==null)return;try{CadPlanRegionService.RunNativeCheck(document);}catch(System.Exception ex){document.Editor.WriteMessage("\nCAD_REGION_NATIVE_FAILED "+ex);}}
        [CommandMethod("WLCADUNDERLAYQA")]
        public void CheckCadPlanUnderlay(){var document=Application.DocumentManager.MdiActiveDocument;if(document==null)return;try{CadPlanUnderlayCapture.RunNativeCheck(document);}catch(System.Exception ex){document.Editor.WriteMessage("\nCAD_UNDERLAY_NATIVE_FAILED "+ex);}}
        [CommandMethod("WLCURVEQA")]
        public void CheckBuildingCurves(){var document=Application.DocumentManager.MdiActiveDocument;if(document==null)return;try{BuildingModelCadBridge.RunCurveNativeCheck(document);}catch(System.Exception ex){document.Editor.WriteMessage("\nCAD_CURVE_NATIVE_FAILED "+ex);}}
        [CommandMethod("WLREGISTEREDARCQA")]
        public void CheckRegisteredArcWalls(){var document=Application.DocumentManager.MdiActiveDocument;if(document==null)return;try{BatchPdfPublisher.Features.BuildingModel.Services.TianzhengBuildingProbeService.RunCurvedWallNativeCheck(document);}catch(System.Exception ex){document.Editor.WriteMessage("\nCAD_REGISTERED_ARC_NATIVE_FAILED "+ex);}}
        [CommandMethod("WLACTIVEVIEWQA")]
        public void CheckCurrentModelViews(){var document=Application.DocumentManager.MdiActiveDocument;if(document==null)return;try{BuildingModelCadBridge.RunActiveViewsNativeCheck(document);}catch(System.Exception ex){document.Editor.WriteMessage("\nCAD_ACTIVE_VIEWS_NATIVE_FAILED "+ex);}}
        [CommandMethod("WLELEVATIONSTYLEQA")]
        public void CheckElevationPresentation(){var document=Application.DocumentManager.MdiActiveDocument;if(document==null)return;try{BuildingModelCadBridge.RunElevationStyleNativeCheck(document);}catch(System.Exception ex){document.Editor.WriteMessage("\nELEVATION_STYLE_NATIVE_FAILED "+ex);}}
        [CommandMethod("WLFRAMEQA")]
        public void CheckFrameTemplateRecovery(){var document=Application.DocumentManager.MdiActiveDocument;if(document==null)return;try{FrameTemplateStore.RunNativeCheck(document);}catch(System.Exception ex){document.Editor.WriteMessage("\nFRAME_TEMPLATE_NATIVE_FAILED "+ex);}}
        [CommandMethod("WLLIBDOORQA")]
        public void CheckLibraryDoorWalls(){var document=Application.DocumentManager.MdiActiveDocument;if(document==null)return;try{CadLibraryDoorPlacement.RunNativeCheck(document);}catch(System.Exception ex){document.Editor.WriteMessage("\nCAD_LIBRARY_WALL_FAILED "+ex);}}
        [CommandMethod("WLLIBWALLSYNC")]
        public void SynchronizeLibraryWallCuts(){var document=Application.DocumentManager.MdiActiveDocument;if(document==null)return;try{using(var tx=document.Database.TransactionManager.StartTransaction()){CadLibraryDoorPlacement.Synchronize(document.Database,tx);tx.Commit();}document.Editor.Regen();}catch(System.Exception ex){document.Editor.WriteMessage("\n"+ex.Message);}}

        [CommandMethod("WLCOMPONENTPLANQA")]
        public void CheckComponentPlanExtraction()
        {
            var document=Application.DocumentManager.MdiActiveDocument;if(document==null)return;
            try{CadComponentSymbolExporter.RunNativeCheck(document);}catch(System.Exception ex){document.Editor.WriteMessage("\nCAD_COMPONENT_SOURCE_NATIVE_FAILED "+ex);}
        }

        [CommandMethod("LINEVISION", CommandFlags.Session)]
        [CommandMethod("TXZCAD", CommandFlags.Session)]
        [CommandMethod("TXC", CommandFlags.Session)]
        public void OpenLineVision()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            if (_lineVisionForm != null && !_lineVisionForm.IsDisposed)
            {
                _lineVisionForm.Show();
                _lineVisionForm.Activate();
                return;
            }
            _lineVisionForm = new LineVisionForm(document);
            _lineVisionForm.FormClosed += (sender, args) => _lineVisionForm = null;
            Application.ShowModelessDialog(_lineVisionForm);
        }

        [CommandMethod("FJTJ")]
        [CommandMethod("WLROOMSTAT")]
        public void RoomStatisticsCommand()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document != null) Application.ShowModelessDialog(new TianzhengRoomStatisticsForm(document));
        }

        [CommandMethod("FJHZ")]
        public void RoomStatisticsSummaryCommand()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document != null) Application.ShowModelessDialog(new TianzhengRoomStatisticsForm(document, true));
        }

        [CommandMethod("FJGM")]
        [CommandMethod("WLROOMNAME")]
        public void BatchRenameTianzhengRooms()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            var editor = document.Editor;
            try
            {
                var pickOptions = new PromptEntityOptions("\n请选择一个天正房间作为匹配样板：");
                var picked = editor.GetEntity(pickOptions);
                if (picked.Status != PromptStatus.OK) return;

                TianzhengRoomInfo sample;
                using (var transaction = document.Database.TransactionManager.StartTransaction())
                {
                    var selectedObject = transaction.GetObject(picked.ObjectId, OpenMode.ForRead, false);
                    if (!TianzhengRoomService.IsRoom(selectedObject))
                    {
                        Application.ShowAlertDialog("所选对象不是原生天正房间。\r\n\r\n请点选由天正“房间面积”功能创建的房间对象；已炸开或导出为普通文字的对象暂不支持。");
                        return;
                    }
                    sample = TianzhengRoomService.Read(selectedObject);
                }

                if (_roomRenameForm != null && !_roomRenameForm.IsDisposed) _roomRenameForm.Close();
                _roomRenameForm = new TianzhengRoomRenameForm(document, sample);
                _roomRenameForm.FormClosed += (sender, args) => _roomRenameForm = null;
                Application.ShowModelessDialog(_roomRenameForm);
            }
            catch (System.Exception exception)
            {
                try { File.AppendAllText(Path.Combine(UserDataPaths.LogsDirectory, "tianzheng-room.log"), DateTime.Now.ToString("O") + " " + exception + Environment.NewLine); } catch { }
                Application.ShowAlertDialog("批量修改房间名称失败：\r\n" + exception.Message + "\r\n\r\n请确认当前使用天正打开的是包含原生房间对象的图纸。");
            }
        }

        [CommandMethod("ML1")]
        public void InsertCatalogShortcut() => ShowPublisher(form => form.OpenCatalogInsertForCommand(), false);

        [CommandMethod("BZS")]
        [CommandMethod("WLSTANDARDS")]
        public void InitializeDraftingStandards()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            try
            {
                Application.ShowModalDialog(new DraftingStandardForm(document));
            }
            catch (System.Exception exception)
            {
                Application.ShowAlertDialog("初始化制图标准失败：\r\n" + exception.Message);
            }
        }

        [CommandMethod("BZSAPPLY")]
        public void ApplyDraftingStandards()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            try
            {
                using (var transaction = document.Database.TransactionManager.StartTransaction())
                {
                    var profile = DraftingStandardService.LoadProfile();
                    DraftingStandardService.ApplyConfiguredResources(document.Database, transaction, profile, profile.UpdateExisting);
                    transaction.Commit();
                    document.Editor.WriteMessage("\n已按制图标注设置创建勾选的图层、文字样式、标注样式和引线样式。\n");
                }
            }
            catch (System.Exception exception) { Application.ShowAlertDialog("应用制图标准失败：\r\n" + exception.Message); }
        }

        [CommandMethod("GL")]
        [CommandMethod("WLLAYER")]
        public void AssignSelectedToLayer()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            try
            {
                // 优先用图层直达快捷键带来的预选集：用户已经选好了对象，不该再问一次。
                // 没有预选（手动输入 GL）时才走"有预选用预选、没有就提示选择"的常规路径。
                var ids = TakePendingSelection();
                if (ids != null)
                {
                    // 这份预选集 AutoCAD 没有消费过，手动清掉，免得后面别的命令又拿它干活。
                    try { document.Editor.SetImpliedSelection(new ObjectId[0]); } catch { }
                }
                else
                {
                    ids = LayerAssignmentService.ResolveSelection(document, "\n选择要归层的对象：");
                }
                if (ids == null || ids.Length == 0) { document.Editor.WriteMessage("\n未选择任何对象。\n"); return; }

                string targetLayerName;
                bool setByLayer, includeBlockAttributes, mergeSourceLayers;

                // 图层的直达快捷键不经对话框：AutoLISP 别名先用 LispFunction 把目标图层
                // 交给本命令，再调用本命令（见 LayerCommandLisp）。这里读到就直接用，
                // 读完立即清掉，避免影响下一次手动调用。
                var presetLayer = ReadAndClearPresetLayer();
                if (!string.IsNullOrWhiteSpace(presetLayer))
                {
                    targetLayerName = presetLayer;
                    setByLayer = true;
                    includeBlockAttributes = true;
                    mergeSourceLayers = false;
                    // 直达快捷键的路径不弹对话框，界面上必须留一句回执，
                    // 否则用户只能靠"图层有没有变"猜命令到底走的是哪条路。
                    document.Editor.WriteMessage("\n万落建筑工具：直达归层 → " + targetLayerName + "（不弹对话框）\n");
                }
                else
                {
                    using (var form = new LayerAssignmentForm(document.Database, ids))
                    {
                        if (Application.ShowModalDialog(form) != System.Windows.Forms.DialogResult.OK) return;
                        targetLayerName = form.TargetLayerName;
                        setByLayer = form.SetByLayer;
                        includeBlockAttributes = form.IncludeBlockAttributes;
                        mergeSourceLayers = form.MergeSourceLayers;
                    }
                    if (string.IsNullOrWhiteSpace(targetLayerName)) return;
                }

                // 合并模式需要知道所选对象现在都在哪些图层上，先只读收集一次。
                var sourceLayers = mergeSourceLayers
                    ? LayerAssignmentService.GetLayersOfObjects(document, ids)
                    : new List<string>();

                using (document.LockDocument())
                using (var transaction = document.Database.TransactionManager.StartTransaction())
                {
                    var targetLayer = EnsureLayerForAssignment(document.Database, transaction, targetLayerName);
                    string reason;
                    if (!LayerAssignmentService.CanTargetLayer(transaction, document.Database, targetLayer, out reason))
                    {
                        transaction.Abort();
                        Application.ShowAlertDialog(reason);
                        return;
                    }

                    if (mergeSourceLayers && sourceLayers.Count > 0)
                    {
                        // 破坏性操作，先确认。清空的旧图层会被删除。
                        var question = "将把以下 " + sourceLayers.Count + " 个图层上的所有对象合并到“" + targetLayerName + "”：\r\n\r\n"
                            + string.Join("、", sourceLayers.ToArray())
                            + "\r\n\r\n清空的旧图层会被删除，此操作可用 AutoCAD 撤销。是否继续？";
                        if (System.Windows.Forms.MessageBox.Show(question, "归层",
                                System.Windows.Forms.MessageBoxButtons.YesNo,
                                System.Windows.Forms.MessageBoxIcon.Warning) != System.Windows.Forms.DialogResult.Yes)
                        {
                            transaction.Abort();
                            return;
                        }
                        var merge = LayerAssignmentService.MergeLayers(document, transaction, sourceLayers, targetLayer, true);
                        transaction.Commit();
                        document.Editor.WriteMessage("\n" + merge.Describe() + "\n");
                    }
                    else
                    {
                        var outcome = LayerAssignmentService.MoveToLayer(document, transaction, ids, targetLayer, setByLayer, includeBlockAttributes);
                        transaction.Commit();
                        document.Editor.WriteMessage("\n" + outcome.Describe() + "\n");
                        if (outcome.Locked > 0)
                            document.Editor.WriteMessage("提示：部分对象所在图层已锁定，未处理。解锁后可重试。\n");
                    }
                }
                document.Editor.Regen();
            }
            catch (System.Exception exception)
            {
                try { System.IO.File.AppendAllText(System.IO.Path.Combine(UserDataPaths.LogsDirectory, "layer-assignment.log"), DateTime.Now.ToString("O") + " " + exception + Environment.NewLine); } catch { }
                Application.ShowAlertDialog("归层失败：\r\n" + exception.Message);
            }
        }

        /// <summary>
        /// 取目标图层；不存在则按制图标准创建（含颜色、线型、线宽），
        /// 标准里也没有就用中性默认值，避免用户必须先手工建层。
        /// </summary>
        private static ObjectId EnsureLayerForAssignment(Database database, Transaction transaction, string layerName)
        {
            var table = (LayerTable)transaction.GetObject(database.LayerTableId, OpenMode.ForRead);
            if (table.Has(layerName)) return table[layerName];

            var color = Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 7);
            var lineWeight = LineWeight.ByLineWeightDefault;
            var lineTypeId = ObjectId.Null;
            try
            {
                var profile = DraftingStandardService.LoadProfile();
                var setting = profile.Layers.FirstOrDefault(x => string.Equals(x.Name, layerName, StringComparison.OrdinalIgnoreCase));
                if (setting != null)
                {
                    color = setting.TrueColorRgb >= 0
                        ? Autodesk.AutoCAD.Colors.Color.FromRgb((byte)((setting.TrueColorRgb >> 16) & 255), (byte)((setting.TrueColorRgb >> 8) & 255), (byte)(setting.TrueColorRgb & 255))
                        : Autodesk.AutoCAD.Colors.Color.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, setting.ColorIndex);
                    lineWeight = (LineWeight)setting.LineWeight;
                    if (!string.Equals(setting.LineType, "Continuous", StringComparison.OrdinalIgnoreCase))
                    {
                        var lineTypes = (LinetypeTable)transaction.GetObject(database.LinetypeTableId, OpenMode.ForRead);
                        if (!lineTypes.Has(setting.LineType))
                        {
                            try { database.LoadLineTypeFile(setting.LineType, "acadiso.lin"); } catch { }
                            lineTypes = (LinetypeTable)transaction.GetObject(database.LinetypeTableId, OpenMode.ForRead);
                        }
                        if (lineTypes.Has(setting.LineType)) lineTypeId = lineTypes[setting.LineType];
                    }
                }
            }
            catch { }

            table.UpgradeOpen();
            var record = new LayerTableRecord { Name = layerName, Color = color, LineWeight = lineWeight };
            if (!lineTypeId.IsNull) record.LinetypeObjectId = lineTypeId;
            var id = table.Add(record);
            transaction.AddNewlyCreatedDBObject(record, true);
            return id;
        }

        /// <summary>
        /// 图层直达命令的"目标图层"暂存区，由 <see cref="SetPendingLayer"/> 写入。
        /// </summary>
        private static string _pendingLayerName;

        /// <summary>
        /// 图层直达命令的"预选对象"暂存区，由 <see cref="SetPendingSelection"/> 写入。
        /// null = 没有预选（GL 照常提示用户选择）。
        /// </summary>
        private static ObjectId[] _pendingSelection;

        /// <summary>
        /// 供 AutoLISP 调用的图层暂存函数：<c>(wlsetlayer "WL-门窗-门")</c>。
        ///
        /// **为什么不用 setenv/getenv 传值**：AutoLISP 的 setenv 写的是 AutoCAD 自己的
        /// 环境表，并不保证同步进 Windows 进程环境块，而 .NET 的
        /// Environment.GetEnvironmentVariable 读的正是进程环境块。实测表现就是
        /// "图层快捷键按下去弹的是 GL 对话框"—— 别名其实执行了，只是目标图层丢了。
        /// 改成 AutoLISP 直接调用 .NET 的 LispFunction：同一个进程、直接传参，
        /// 不存在任何环境变量同步问题。setenv 作为兼容通道保留（见
        /// FeatureRegistry.LayerLispInvocation）。
        /// </summary>
        [LispFunction("WLSETLAYER")]
        public object SetPendingLayer(ResultBuffer args)
        {
            try
            {
                var values = args == null ? null : args.AsArray();
                _pendingLayerName = values != null && values.Length > 0
                    ? Convert.ToString(values[0].Value)
                    : null;
            }
            catch { _pendingLayerName = null; }
            return null;
        }

        /// <summary>
        /// 供 AutoLISP 调用的预选集暂存函数：<c>(wlsetselection (ssget "_I"))</c>。
        ///
        /// 用户按图层直达快捷键之前往往已经选好了对象，这时应该直接生效、不要再问一次
        /// "选择对象"。预选集（pickfirst）本来也能在命令里用 Editor.SelectImplied 读到，
        /// 但本命令是由 LISP 的 (command "GL") 发起的，不能假定预选集在两种调用路径下
        /// 行为一致；所以让 LISP 在调 GL 之前先把 (ssget "_I") 的结果交过来。
        /// 参数为 nil（没有预选）时清空暂存，GL 会照常提示选择。
        /// </summary>
        [LispFunction("WLSETSELECTION")]
        public object SetPendingSelection(ResultBuffer args)
        {
            try
            {
                var values = args == null ? null : args.AsArray();
                var set = values != null && values.Length > 0
                    ? values[0].Value as Autodesk.AutoCAD.EditorInput.SelectionSet
                    : null;
                var ids = set == null ? null : set.GetObjectIds();
                _pendingSelection = ids != null && ids.Length > 0 ? ids : null;
            }
            catch { _pendingSelection = null; }
            return null;
        }

        /// <summary>取走并清空预选集合暂存区；没有预选时返回 null。</summary>
        private static ObjectId[] TakePendingSelection()
        {
            var ids = _pendingSelection;
            _pendingSelection = null;
            return ids != null && ids.Length > 0 ? ids : null;
        }

        /// <summary>
        /// 读取并清除"图层直达快捷键"预置的目标图层。
        /// 读完立即清空，这样同一次会话里后面的手动 GL 仍会正常弹对话框。
        /// </summary>
        private static string ReadAndClearPresetLayer()
        {
            var preset = _pendingLayerName;
            _pendingLayerName = null;
            if (!string.IsNullOrWhiteSpace(preset)) return preset.Trim();
            try
            {
                var value = Environment.GetEnvironmentVariable(FeatureRegistry.LayerEnvironmentVariable);
                if (string.IsNullOrWhiteSpace(value)) return null;
                Environment.SetEnvironmentVariable(FeatureRegistry.LayerEnvironmentVariable, null);
                return value.Trim();
            }
            catch { return null; }
        }

        [CommandMethod("BZSINITARROWLIB")]
        public void InitializeArrowLibrary()
        {
            try
            {
                var path = DraftingStandardService.ArrowLibraryPath;
                if (File.Exists(path)) { Application.ShowAlertDialog("箭头图块库已经存在：\r\n" + path); return; }
                DraftingStandardService.CreateDefaultArrowLibrary(path);
                Application.ShowAlertDialog("已创建默认箭头图块库：\r\n" + path);
            }
            catch (System.Exception exception) { Application.ShowAlertDialog("创建箭头图块库失败：\r\n" + exception.Message); }
        }

        [CommandMethod("BL1")]
        [CommandMethod("WLSCALE")]
        public void ManageDrawingScale()
        {
            try
            {
                var document = Application.DocumentManager.MdiActiveDocument;
                if (document == null) return;
                using (var form = new DrawingScaleForm(document))
                {
                    if (Application.ShowModalDialog(form) != System.Windows.Forms.DialogResult.OK) return;
                    if (form.SelectedAction == DrawingScaleAction.Selection) ApplyScaleToSelection(document, form.SourceScale, form.TargetScale, form.SyncTianzhengScale);
                }
            }
            catch (System.Exception exception) { try { File.AppendAllText(Path.Combine(UserDataPaths.LogsDirectory, "scale-manager.log"), DateTime.Now.ToString("O") + " " + exception + Environment.NewLine); } catch { } Application.ShowAlertDialog("比例管理失败：\r\n" + exception.Message); }
        }

        private static void ApplyScaleToSelection(Document document, int sourceScale, int targetScale, bool syncTianzhengScale)
        {
            var editor = document.Editor;
            var selection = editor.GetSelection(new PromptSelectionOptions { MessageForAdding = "\n选择要修改为 1:" + targetScale + " 的对象：" });
            if (selection.Status != PromptStatus.OK) return;
            var changed = 0; var failed = 0; var tianzhengChanged = 0;
            // Freeze one de-duplicated selection scope. Every following stage
            // must work only on these ids; never enumerate model/layout space.
            var selectedIds = selection.Value.GetObjectIds()
                .Where(id => !id.IsNull && id.IsValid)
                .Distinct()
                .ToArray();
            if (selectedIds.Length == 0) return;
            var tianzhengIds = new System.Collections.Generic.List<Autodesk.AutoCAD.DatabaseServices.ObjectId>();
            var tianzhengDimensionIds = new System.Collections.Generic.List<Autodesk.AutoCAD.DatabaseServices.ObjectId>();
            var tianzhengTextIds = new System.Collections.Generic.List<Autodesk.AutoCAD.DatabaseServices.ObjectId>();
            var cadDimensionIds = new System.Collections.Generic.List<Autodesk.AutoCAD.DatabaseServices.ObjectId>();
            var registeredFrames = new System.Collections.Generic.Dictionary<Autodesk.AutoCAD.DatabaseServices.ObjectId, BatchPdfPublisher.Models.FrameDefinition>();
            var frameBlocksToSynchronize = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var frameDefinitions = new PublishPlanStore().LoadEffectiveFrames();
            var tianzhengSettings = TianzhengDimensionSettings.Load();
            var geometryChanged = 0;
            var cadLayered = 0;
            var hasStandardScalableObjects = false;
            var scaleTiming = System.Diagnostics.Stopwatch.StartNew();
            long recognitionMilliseconds = 0, objectUpdateMilliseconds = 0, geometryMilliseconds = 0;
            using (var progress = new ScaleProgressForm())
            {
                Application.ShowModelessDialog(progress);
                progress.ReportStage("正在同步天正当前比例……", 3);
                string tianzhengScaleError;
                if (syncTianzhengScale && TianzhengScaleService.IsLoaded() && !TianzhengScaleService.TrySetCurrentScale(targetScale, out tianzhengScaleError) && !string.IsNullOrWhiteSpace(tianzhengScaleError))
                {
                    try { File.AppendAllText(Path.Combine(UserDataPaths.LogsDirectory, "tianzheng-scale.log"), DateTime.Now.ToString("O") + " set current scale failed: " + tianzhengScaleError + Environment.NewLine); } catch { }
                }
                System.Collections.Generic.Dictionary<Autodesk.AutoCAD.DatabaseServices.ObjectId, TianzhengScaleService.DimensionGeometryTarget> dimensionGeometryPlan;
                using (var read = document.Database.TransactionManager.StartOpenCloseTransaction())
                {
                    progress.ReportStage("正在识别天正尺寸和轴号……", 8);
                    var originalAxisFreeEndpoints = TianzhengScaleService.CollectAxisFreeEndpoints(read, selectedIds);
                    var scanned = 0;
                    foreach (var id in selectedIds)
                    {
                        var value = read.GetObject(id, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForRead, false);
                        var blockReference = value as Autodesk.AutoCAD.DatabaseServices.BlockReference;
                        var registeredFrame = blockReference == null ? null : RegisteredFrameScaleService.Match(blockReference, read, frameDefinitions);
                        if (registeredFrame != null)
                        {
                            registeredFrames[id] = registeredFrame;
                        }
                        else if (TianzhengScaleService.IsTianzhengObject(value))
                        {
                            if (TianzhengScaleService.IsTianzhengDimension(value)) { tianzhengIds.Add(id); tianzhengDimensionIds.Add(id); }
                            else if (TianzhengScaleService.IsAxisLabel(value)) tianzhengIds.Add(id);
                            if (TianzhengScaleService.IsTianzhengText(value)) tianzhengTextIds.Add(id);
                        }
                        else if (value is Autodesk.AutoCAD.DatabaseServices.Dimension)
                        {
                            // 普通 CAD 标注（非天正）：记录用于分层界线调整。
                            hasStandardScalableObjects = true;
                            cadDimensionIds.Add(id);
                        }
                        else if (value is Autodesk.AutoCAD.DatabaseServices.DBText ||
                                 value is Autodesk.AutoCAD.DatabaseServices.MText ||
                                 value is Autodesk.AutoCAD.DatabaseServices.AttributeReference ||
                                 value is Autodesk.AutoCAD.DatabaseServices.AttributeDefinition ||
                                 value is Autodesk.AutoCAD.DatabaseServices.BlockReference)
                            hasStandardScalableObjects = true;
                        progress.ReportRange("正在识别天正尺寸和轴号……", ++scanned, selectedIds.Length, 5, 25);
                    }
                    dimensionGeometryPlan = TianzhengScaleService.BuildDimensionGeometryPlan(read, tianzhengDimensionIds.ToArray(), targetScale, tianzhengSettings, originalAxisFreeEndpoints);
                }
                recognitionMilliseconds = scaleTiming.ElapsedMilliseconds;
                using (document.LockDocument())
                using (var transaction = document.Database.TransactionManager.StartTransaction())
                {
                    progress.ReportStage("正在准备文字、标注和图层标准……", 25);
                    var autoLayers = AutoLayerSettings.Load();
                    DraftingStandardResources resources = null;
                    var dimensionStyle = Autodesk.AutoCAD.DatabaseServices.ObjectId.Null;
                    if (hasStandardScalableObjects)
                    {
                        var profile = DraftingStandardService.LoadProfile();
                        if (tianzhengSettings.ApplyCadDimensionGeometry)
                        {
                            // 普通 CAD 标注的界线长由分层几何控制（最内层 +
                            // 每层间距），不再用样式固定界线锁死；基线间距仍
                            // 写入样式，作为连续标注的相邻尺寸线间距。
                            profile.UseFixedExtensionLength = false;
                            profile.BaselineSpacing = Math.Max(0.001d, tianzhengSettings.DimensionSpacing);
                        }
                        // Do not rewrite existing global styles here. A complex
                        // drawing can have thousands of references to one style;
                        // modifying that shared record causes a drawing-wide rebuild.
                        resources = DraftingStandardService.EnsureAll(document.Database, transaction, profile, false);
                        // Only the target dimension style is refreshed so the
                        // saved text position, arrow and ordinary-CAD geometry
                        // settings take effect without rebuilding unrelated resources.
                        dimensionStyle = DraftingStandardService.EnsureDimensionStyleForScale(document.Database, transaction, targetScale, profile, resources, true);
                    }
                    var updated = 0;
                    foreach (var id in selectedIds)
                    {
                        try
                        {
                            var entity = transaction.GetObject(id, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForRead, false) as Autodesk.AutoCAD.DatabaseServices.Entity;
                            if (entity == null) continue;
                            BatchPdfPublisher.Models.FrameDefinition registeredFrame;
                            if (registeredFrames.TryGetValue(id, out registeredFrame))
                            {
                                var frameReference = entity as Autodesk.AutoCAD.DatabaseServices.BlockReference;
                                if (RegisteredFrameScaleService.UpdateScaleAttribute(frameReference, transaction, registeredFrame, targetScale)) changed++;
                                if (!string.IsNullOrWhiteSpace(registeredFrame.BlockName)) frameBlocksToSynchronize.Add(registeredFrame.BlockName.Trim());
                                continue;
                            }
                            if (TianzhengScaleService.IsTianzhengObject(entity))
                            {
                                entity.UpgradeOpen();
                                if (TianzhengScaleService.Apply(entity, targetScale, tianzhengSettings)) { changed++; entity.RecordGraphicsModified(true); }
                                else failed++;
                                tianzhengChanged++;
                                continue;
                            }
                            entity.UpgradeOpen();
                            if (entity is Autodesk.AutoCAD.DatabaseServices.Dimension && !tianzhengSettings.ApplyCadDimensionGeometry) continue;
                            if (DrawingScaleService.ApplyStandardizedScale(document.Database, transaction, entity, sourceScale, targetScale, resources, dimensionStyle, autoLayers)) { changed++; entity.RecordGraphicsModified(true); }
                        }
                        catch { failed++; }
                        finally { progress.ReportRange("正在更新对象比例……", ++updated, selectedIds.Length, 30, 70); }
                    }
                    var cadLayeredInTransaction = 0;
                    if (tianzhengSettings.ApplyCadDimensionGeometry && cadDimensionIds.Count > 0)
                    {
                        progress.ReportStage("正在分层调整普通标注界线……", 70);
                        cadLayeredInTransaction = DrawingScaleService.ApplyCadDimensionLayering(transaction, cadDimensionIds,
                            tianzhengSettings.InnerExtensionLength, tianzhengSettings.DimensionSpacing, targetScale);
                    }
                    cadLayered = cadLayeredInTransaction;
                    transaction.Commit();
                }
                objectUpdateMilliseconds = scaleTiming.ElapsedMilliseconds - recognitionMilliseconds;
                // Tianzheng rebuilds its grips when Scale is committed. Geometry must
                // therefore be adjusted in a second transaction; doing both in the
                // first transaction lets Tianzheng overwrite the new dimension rows.
                if (tianzhengSettings.ApplyDimensionGeometry && tianzhengDimensionIds.Count > 0)
                {
                    using (document.LockDocument())
                    using (var geometryTransaction = document.Database.TransactionManager.StartTransaction())
                    {
                        progress.ReportStage("正在调整天正尺寸界线……", 72);
                        var axisFreeEndpoints = TianzhengScaleService.CollectAxisFreeEndpoints(geometryTransaction, selectedIds);
                        var geometryIndex = 0;
                        foreach (var id in tianzhengDimensionIds)
                        {
                            try
                            {
                                var entity = geometryTransaction.GetObject(id, Autodesk.AutoCAD.DatabaseServices.OpenMode.ForWrite, false) as Autodesk.AutoCAD.DatabaseServices.Entity;
                                if (entity == null || !TianzhengScaleService.IsTianzhengDimension(entity)) continue;
                                TianzhengScaleService.DimensionGeometryTarget geometryTarget; if (!dimensionGeometryPlan.TryGetValue(id, out geometryTarget)) { failed++; continue; }
                                string geometryError;
                                if (TianzhengScaleService.ApplyCommittedDimensionGeometry(entity, geometryTarget, axisFreeEndpoints, out geometryError)) { geometryChanged++; entity.RecordGraphicsModified(true); }
                                else if (!string.IsNullOrEmpty(geometryError)) { failed++; try { File.AppendAllText(Path.Combine(UserDataPaths.LogsDirectory, "tianzheng-scale.log"), DateTime.Now.ToString("O") + " " + entity.Handle + " geometry failed: " + geometryError + Environment.NewLine); } catch { } }
                            }
                            catch (System.Exception geometryException) { failed++; try { File.AppendAllText(Path.Combine(UserDataPaths.LogsDirectory, "tianzheng-scale.log"), DateTime.Now.ToString("O") + " geometry exception: " + geometryException + Environment.NewLine); } catch { } }
                            finally { progress.ReportRange("正在调整天正尺寸界线……", ++geometryIndex, tianzhengDimensionIds.Count, 72, 94); }
                        }
                        geometryTransaction.Commit();
                    }
                    // Regen() regenerates every visible entity and makes runtime
                    // proportional to the entire drawing. Modified entities were
                    // invalidated above, so a screen update is sufficient here.
                    Autodesk.AutoCAD.ApplicationServices.Application.UpdateScreen();
                }
                geometryMilliseconds = scaleTiming.ElapsedMilliseconds - recognitionMilliseconds - objectUpdateMilliseconds;
                progress.ReportStage(tianzhengDimensionIds.Count > 0 ? "正在调用天正“尺寸自调”整理文字……" : "比例更新完成。", 100);
            }
            // Commands are queued in reverse execution order: the last queued
            // command starts first after WLSCALE returns to AutoCAD.
            QueueFrameAttributeSync(document, frameBlocksToSynchronize);
            if (tianzhengTextIds.Count > 0) TianzhengScaleService.QueueTextAutoAdjust(document, tianzhengTextIds);
            if (tianzhengDimensionIds.Count > 0) TianzhengScaleService.QueueDimensionAutoAdjust(document, tianzhengDimensionIds);
            try { File.AppendAllText(Path.Combine(UserDataPaths.LogsDirectory, "scale-manager.log"), DateTime.Now.ToString("O") + " selection=" + selectedIds.Length + " registeredFrames=" + registeredFrames.Count + " tianzheng=" + tianzhengIds.Count + " dimensions=" + tianzhengDimensionIds.Count + " cadLayered=" + cadLayered + " recognitionMs=" + recognitionMilliseconds + " updateMs=" + objectUpdateMilliseconds + " geometryMs=" + geometryMilliseconds + " totalMs=" + scaleTiming.ElapsedMilliseconds + Environment.NewLine); } catch { }
            editor.WriteMessage("\n比例修改完成：" + changed + " 个对象已转换为 1:" + targetScale + (tianzhengChanged > 0 ? "，其中天正对象 " + tianzhengChanged + " 个、尺寸线已调整 " + geometryChanged + " 个" : string.Empty) + (cadLayered > 0 ? "，普通标注界线按层调整 " + cadLayered + " 个" : string.Empty) + (failed > 0 ? "，" + failed + " 项更新失败（详见 tianzheng-scale.log）。" : "。"));
        }

        [CommandMethod("MCLM")]
        [CommandMethod("WLMCLM")]
        public void BatchDoorWindowElevations()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            if (!CadCompatibilityService.IsTianzhengHostLoaded())
            {
                Application.ShowAlertDialog("批量门窗立面需要在已加载天正建筑的 AutoCAD 中使用。\r\n\r\n请通过“万落建筑工具启动器”选择天正建筑 + 对应 CAD 版本后重新打开图纸。");
                return;
            }
            // MCLM 先打开主窗口，是否使用默认表或分层统计由窗口内设置；不再强制命令行先拾取。
            DoorWindowScheduleReadResult source = new DoorWindowScheduleReadResult { SourceDxfName = "尚未拾取门窗表", Adapter = "等待用户选择" };
            try
            {
                _doorWindowElevationForm?.Close();
                var window = new DoorWindowElevationForm(document, source);
                window.BindToDocument();
                _doorWindowElevationForm = window;
                window.Closed += (sender, args) => { if (ReferenceEquals(_doorWindowElevationForm, window)) _doorWindowElevationForm = null; };
                Application.ShowModelessWindow(window);
            }
            catch (System.Exception exception)
            {
                try { File.AppendAllText(Path.Combine(UserDataPaths.LogsDirectory, "door-window-elevation.log"), DateTime.Now.ToString("O") + " window: " + exception + Environment.NewLine); } catch { }
                Application.ShowAlertDialog("门窗表已经读取，但打开门窗立面窗口失败：\r\n" + exception.Message + "\r\n\r\n详细信息已写入 door-window-elevation.log。");
            }
        }

        [CommandMethod("WLMCXJ")]
        [CommandMethod("MCXJ")]
        public void CreateDoorWindowFromOpening()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            try { DoorWindowElevationForm.CreatePickedElevation(document); }
            catch (System.Exception error) { document.Editor.WriteMessage("\n框选新建门窗失败：" + error.Message); }
        }

        /// <summary>天正图名（TMBZ）只读探针：选择图纸中的图名标注对象，输出其 DXF 名称、
        /// COM 属性、XData、扩展词典和爆炸文字到 tianzheng-title-probe.log，用于适配当前天正版本。
        /// 回车跳过选择时自动扫描全图所有天正对象。</summary>
        [CommandMethod("MCLMTM")]
        [CommandMethod("WLTBZPROBE")]
        public void ProbeTianzhengTitle()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            var editor = document.Editor;
            var options = new PromptEntityOptions("\n请选择天正图名标注对象（回车自动扫描全图天正对象）：");
            options.AllowNone = true;
            var picked = editor.GetEntity(options);
            try
            {
                if (picked.Status == PromptStatus.OK)
                {
                    string text;
                    using (var transaction = document.Database.TransactionManager.StartTransaction())
                    {
                        var source = transaction.GetObject(picked.ObjectId, OpenMode.ForRead, false);
                        text = TianzhengTitleProbeService.Probe(source);
                    }
                    editor.WriteMessage("\n天正图名探针完成，共 " + text.Split('\n').Length + " 行。\n");
                }
                else if (picked.Status == PromptStatus.None)
                {
                    int count;
                    using (document.LockDocument()) count = TianzhengTitleProbeService.ProbeAllTianzheng(document.Database);
                    editor.WriteMessage("\n全图扫描完成，共找到 " + count + " 个天正对象。\n");
                }
                else return;
                editor.WriteMessage("\n结果已写入：\n" + TianzhengTitleProbeService.LogPath + "\n");
            }
            catch (System.Exception exception)
            {
                try { File.AppendAllText(Path.Combine(UserDataPaths.LogsDirectory, "tianzheng-title-probe.log"), DateTime.Now.ToString("O") + " probe: " + exception + Environment.NewLine); } catch { }
                editor.WriteMessage("\n探针失败：" + exception.Message + "\n");
            }
        }

        /// <summary>打开天正图名探针日志所在文件夹并选中日志文件，方便用户查看/发送结果。</summary>
        [CommandMethod("WLTBZLOG")]
        public void OpenTianzhengTitleProbeLog()
        {
            var path = TianzhengTitleProbeService.LogPath;
            var document = Application.DocumentManager.MdiActiveDocument;
            if (!System.IO.File.Exists(path))
            {
                if (document != null) document.Editor.WriteMessage("\n探针日志尚未生成。请先运行 MCLMTM（可回车自动扫描全图）。\n");
                return;
            }
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true }); }
            catch { }
        }

        private static void QueueFrameAttributeSync(Document document, System.Collections.Generic.IEnumerable<string> blockNames)
        {
            if (document == null || blockNames == null) return;
            var commands = new System.Text.StringBuilder();
            foreach (var blockName in blockNames.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                // Attribute synchronization is intentionally queued after the
                // transaction. ATTSYNC preserves instance values while restoring
                // positions, visibility and newly changed attribute definitions.
                commands.Append("_.-ATTSYNC _Name \"").Append(blockName.Replace("\"", string.Empty)).Append("\" ");
            }
            if (commands.Length == 0) return;
            document.SendStringToExecute(commands.ToString(), false, false, false);
        }


        [CommandMethod("BPPUI")]
        public void RefreshPluginUi()
        {
            var ribbonReady = RibbonService.RefreshNow();
            MenuService.InstallWhenReady();
            WriteStartupReceipt("BPPUI");
            Application.ShowAlertDialog(ribbonReady
                ? "“万落建筑工具”Ribbon 已加载。"
                : "当前工作空间尚未创建 Ribbon。请先执行 RIBBON 命令，再执行 BPPUI。");
        }

        [CommandMethod("BPPSTARTUP", CommandFlags.Session)]
        public void CompleteStartup()
        {
            // The launcher temporarily disables file dialogs while NETLOAD paths
            // are supplied non-interactively. Recover the normal AutoCAD UI even
            // if an earlier launcher run was interrupted before restoring FILEDIA.
            try { Application.SetSystemVariable("FILEDIA", 1); } catch { }
            if (!IsCoreConsole)
            {
                RibbonService.RefreshNow();
                MenuService.InstallWhenReady();
                ShortcutAliasService.Install(null, true);
            }
            WriteStartupReceipt("BPPSTARTUP");
        }

        private static void WriteStartupReceipt(string stage)
        {
            try
            {
                var assembly = typeof(Commands).Assembly.Location;
                File.AppendAllText(Path.Combine(UserDataPaths.TemporaryDirectory, "WanluoArchitectureTools.loaded.log"),
                    DateTime.Now.ToString("O") + " | " + stage + " | PID=" + System.Diagnostics.Process.GetCurrentProcess().Id + " | " + assembly + Environment.NewLine);
            }
            catch { }
        }

        [CommandMethod("BPPUBLISH")]
        public void OpenPublisher()
        {
            Trace("BPPUBLISH entered");
            ShowPublisher(null);
        }

        // Versioned diagnostic entry point lets an updated assembly be tested
        // in a CAD process that still has an older BPPUBLISH command loaded.
        [CommandMethod("BPPUBLISH063")]
        public void OpenPublisher063() => ShowPublisher(null);

        [CommandMethod("BPPUBLISH064")]
        public void OpenPublisher064() => ShowPublisher(null);

        [CommandMethod("BPPUBLISH065")]
        public void OpenPublisher065() => ShowPublisher(null);

        [CommandMethod("BPPSCAN")]
        public void ScanFromRibbon() => ShowPublisher(form => form.ScanDrawing());

        [CommandMethod("BPPMAKEPDF")]
        public void PublishFromRibbon() => ShowPublisher(form => form.PublishPdf());

        [CommandMethod("BPPATTR")]
        [CommandMethod("SBB")]
        public void BatchAttributes()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) { Application.ShowAlertDialog("请先打开一个 CAD 文件。"); return; }
            Application.ShowModalDialog(new AttributeBatchForm(document));
        }

        [CommandMethod("BPPATTDEF")]
        [CommandMethod("BPA")]
        public void EditAttributeDefinitions()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) { Application.ShowAlertDialog("请先打开一个 CAD 文件。"); return; }
            Application.ShowModalDialog(new AttributeDefinitionEditorForm(document));
        }

        [CommandMethod("BPPSELFTEST")]
        public void RunSelfTest()
        {
            var failures = AttributeBatchService.RunRegressionChecks();
            var message = failures.Count == 0
                ? "批量属性算法自检通过。"
                : "批量属性算法自检失败：\n" + string.Join("\n", failures);
            var document = Application.DocumentManager.MdiActiveDocument;
            document?.Editor.WriteMessage("\n" + message + "\n");
            Application.ShowAlertDialog(message);
        }

        public static void StartCatalogInsert(IList<SheetItem> sheets, CatalogSettings settings, Action done)
        {
            _catalogSheets = sheets; _catalogSettings = settings; _catalogDone = done;
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) throw new InvalidOperationException("没有可用的 CAD 图纸。请先打开图纸后再插入目录。");
            document.SendStringToExecute("BPPINSERTCATALOG ", true, false, false);
        }

        [CommandMethod("BPPINSERTCATALOG")]
        public void InsertCatalogCommand()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            var done = _catalogDone;
            var inserted = false;
            try
            {
                if (document == null || _catalogSheets == null || _catalogSettings == null) return;
                document.Editor.WriteMessage("\n批量打印插件：请指定目录左上角插入点。\n");
                inserted = CatalogInsertionService.Insert(document, _catalogSheets, _catalogSettings);
            }
            catch (System.Exception ex)
            {
                Trace("BPPINSERTCATALOG failed: " + ex);
                Application.ShowAlertDialog("插入目录失败：\n" + ex.Message);
                return;
            }
            finally
            {
                _catalogSheets = null; _catalogSettings = null; _catalogDone = null;
            }

            if (!inserted)
            {
                Application.ShowAlertDialog("未插入目录，可能取消了插入点选择。");
                return;
            }

            // The drawing operation has already completed at this point. A modeless
            // publisher window may have been closed while the insertion point was
            // being selected, so its completion callback must not turn a successful
            // insertion into a misleading "插入目录失败" message.
            try { done?.Invoke(); }
            catch (System.Exception ex) { Trace("Catalog inserted; nonessential publisher refresh was skipped: " + ex); }
        }

        private static void ShowPublisher(Action<PublisherWindow> afterShow, bool display = true)
        {
            // Build the modeless UI only after AutoCAD has returned to its
            // idle message loop.
            EventHandler handler = null;
            handler = (sender, args) =>
            {
                Trace("Idle callback entered");
                Application.Idle -= handler;
                try
                {
                    if (_publisherWindow == null)
                    {
                        Trace("Creating modeless WPF window");
                        _publisherWindow = new PublisherWindow();
                        _publisherWindow.Closed += (closedSender, closedArgs) => _publisherWindow = null;
                        Trace("Modeless WPF window created");
                    }
                    Trace("Showing modeless WPF window");
                    if (display && !_publisherWindow.IsVisible)
                    {
                        Application.ShowModelessWindow(_publisherWindow);
                    }
                    else if (display)
                        _publisherWindow.Activate();
                    afterShow?.Invoke(_publisherWindow);
                    Trace("Modeless WPF window visible");
                }
                catch (System.Exception exception)
                {
                    try { File.WriteAllText(Path.Combine(UserDataPaths.LogsDirectory, "BatchPdfPublisher.error.log"), exception.ToString()); } catch { }
                    Application.ShowAlertDialog("批量打印面板加载失败：" + exception.Message);
                }
            };
            Application.Idle += handler;
            Trace("Idle callback registered");
        }

        private static void Trace(string message)
        {
            try { File.AppendAllText(DiagnosticLog, DateTime.Now.ToString("O") + " " + message + Environment.NewLine); } catch { }
        }

        [CommandMethod("BPPICKFRAME")]
        public void PickFrameForRegistration()
        {
            var document = Application.DocumentManager.MdiActiveDocument;
            if (document == null) return;
            new FrameRegistrationService().PickAndRegister(document);
        }
    }
}
