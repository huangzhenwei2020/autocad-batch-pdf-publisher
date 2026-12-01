using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using WL.Stair.Core.Geometry;

namespace Wanluo.StandaloneWorkbench
{
    internal static class CadStairSelfTest
    {
        internal static async Task RunAsync(CadWorkspace workspace, string root)
        {
            var client = workspace.Client;
            var original = client.State.ActiveId;
            Check(workspace.NewDrawing(), "Could not create a stair test drawing");
            var ribbon = (TabControl)workspace.FindName("EditTools");
            var previousTab = ribbon.SelectedIndex;
            ribbon.SelectedItem = ribbon.Items.Cast<TabItem>().Single(tab => Equals(tab.Header, "插入"));
            workspace.UpdateLayout();
            var tool = FindTool(ribbon) ?? throw new InvalidOperationException("Stair ribbon button is missing");

            Open(() => tool.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), async browser =>
            {
                await WaitFor(browser, "document.querySelectorAll('#sectionSvg line').length > 10");
                await browser.ExecuteScriptAsync("state.Project.StairNumber='LT-STANDALONE-QA';state.Project.InsertComponentSchedule=true;post('save')");
                await WaitFor(browser, "document.getElementById('summary').textContent.includes('参数已保存')");
                await browser.ExecuteScriptAsync("post('plan-preview','0')");
                await WaitFor(browser, "document.getElementById('previewTitle').textContent.includes('平面') && document.querySelectorAll('#sectionSvg line').length > 10");
                await browser.ExecuteScriptAsync("post('layout-preview')");
                await WaitFor(browser, "document.getElementById('previewTitle').textContent.includes('整套') && document.querySelectorAll('#sectionSvg g[transform]').length >= 3");
                await WaitFor(browser, "document.getElementById('sectionSvg').getAttribute('viewBox') === document.getElementById('sectionSvg').dataset.initial");
                using (var png = File.Create(Path.Combine(root, "stair-combined-preview.png")))
                    await browser.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png);
                await browser.ExecuteScriptAsync("post('confirm-layout')");
            });
            var pending = client.State;
            Check(pending.EntityCount == 0 && !pending.CanUndo, $"Stair wrote before placement ({pending.EntityCount} entities, undo {pending.CanUndo})");
            for (var attempt = 0; attempt < 30 && !pending.Prompt.Contains("插入点"); attempt++)
            {
                await Task.Delay(50);
                pending = client.State;
            }
            Check(pending.Prompt.Contains("插入点"), $"Stair placement did not prompt for a point ({pending.Prompt})");
            client.Command("@cancel");
            Check(client.State.EntityCount == 0 && !client.State.CanUndo, "Cancelled stair placement left entities");

            Open(() => Check(workspace.ExecuteCommand("LTDY"), "Could not run LTDY"), async browser =>
            {
                var number = await browser.ExecuteScriptAsync("state.Project.StairNumber");
                Check(JsonSerializer.Deserialize<string>(number) == "LT-STANDALONE-QA", "Stair parameters did not reopen");
                await browser.ExecuteScriptAsync("post('confirm-layout')");
            });
            client.Command("12000,8000");
            var count = client.State.EntityCount;
            Check(count > 50 && client.State.CanUndo, "Stair placement did not commit editable entities");
            Check(client.State.Layers.Any(layer => layer.Name == "WL_楼梯_剖面"), "Stair layers were lost");
            client.Command("@undo");
            Check(client.State.EntityCount == 0 && !client.State.CanUndo && !client.State.Layers.Any(layer => layer.Name == "WL_楼梯_剖面"),
                "One undo did not remove the stair and its new layers");
            client.Command("@redo");
            Check(client.State.EntityCount == count, "Redo did not restore stair");
            var dxf = Path.Combine(root, "独立楼梯大样.dxf");
            var dwg = Path.Combine(root, "独立楼梯大样.dwg");
            await client.SaveAsync(dxf);
            await client.SaveAsync(dwg);
            var roundTrip = ReadEntities(dxf);
            Check(roundTrip.Any(entity => entity.Type == "DIMENSION") && roundTrip.Any(entity => entity.Type == "HATCH") &&
                roundTrip.Any(entity => entity.Type == "LWPOLYLINE" && entity.Get(90) > 3 && entity.Get(43) > 0),
                "Stair DXF lacked native dimensions, hatches or connected wide polylines");
            foreach (var path in new[] { dxf, dwg })
            {
                client.Close(client.State.ActiveId);
                await client.OpenAsync(path);
                Check(client.State.EntityCount == count, "Reopening stair changed entity count");
            }
            client.Close(client.State.ActiveId);

            // A shaped section with an intentionally open edge must keep the gap
            // while the closed hatch boundary and the remaining bold path persist.
            workspace.NewDrawing();
            var corners = new[] { new Point2D(0, 0), new Point2D(1200, 0), new Point2D(1200, 300),
                new Point2D(850, 300), new Point2D(850, 600), new Point2D(0, 600) };
            var gap = new WL.Stair.Core.Geometry.DrawingLine(corners[3], corners[4], StairLineRole.HatchBoundary);
            var region = new DrawingHatchRegion(corners, "flight", false, "ANSI31", 10, openEdges: new[] { gap });
            var view = new DrawingView("Open stair", Array.Empty<WL.Stair.Core.Geometry.DrawingLine>(), Array.Empty<WL.Stair.Core.Geometry.DrawingText>(),
                Array.Empty<DrawingDimension>(), Array.Empty<DrawingTable>(), 50, new[] { region });
            var placement = new CadStairPrimitives(new[] { new StairViewPlacement(view, 0, 0) });
            CadNative.Check(CadNative.wl_stair_place(client.Handle, client.State.ActiveId, 0, 0,
                placement.Items.ToArray(), placement.Items.Count, placement.Points.ToArray(), placement.Points.Count,
                placement.Strings.ToArray(), placement.Strings.Count, null));
            client.Command("0,0");
            var outlineDxf = Path.Combine(root, "独立楼梯断口.dxf");
            await client.SaveAsync(outlineDxf);
            var outlines = ReadEntities(outlineDxf);
            var outline = outlines.Single(entity => entity.Type == "LWPOLYLINE");
            Check(outline.Get(90) == 6 && outline.Get(70) % 2 == 0 && outline.Get(43) == 20 && outlines.Any(entity => entity.Type == "HATCH"),
                "Bold outline did not preserve the opening as one continuous open path");
            client.Close(client.State.ActiveId);
            client.Activate(original);
            ribbon.SelectedIndex = previousTab;
            workspace.RefreshState();
            File.WriteAllText(Path.Combine(root, "cad-stair-result.txt"), "CAD_STAIR_OK ribbon command parameterReopen plan section preview cancel insertion undo redo layers nativeDimensions hatch connectedBold gap DWG DXF");

            void Open(Action trigger, Func<CoreWebView2, Task> interact)
            {
                Exception failure = null;
                var ready = false;
                void Observe(StandaloneStairWindow dialog)
                {
                    var deadline = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
                    deadline.Tick += (_, __) => { failure = new InvalidOperationException("Stair parameter dialog did not respond"); dialog.Close(); };
                    dialog.Closed += (_, __) => deadline.Stop();
                    deadline.Start();
                    dialog.PreviewReady += async browser =>
                    {
                        ready = true;
                        try { await interact(browser); }
                        catch (Exception error) { failure = error; if (dialog.IsVisible) dialog.Close(); }
                    };
                }
                workspace.StairEditorOpened += Observe;
                try { trigger(); }
                finally { workspace.StairEditorOpened -= Observe; }
                if (failure != null) throw failure;
                Check(ready, "Stair parameter editor never opened");
            }
        }

        private static async Task WaitFor(CoreWebView2 browser, string expression)
        {
            for (var attempt = 0; attempt < 40; attempt++)
            {
                if (await browser.ExecuteScriptAsync(expression) == "true") return;
                await Task.Delay(100);
            }
            throw new InvalidOperationException("Stair preview did not reach the expected state. " + expression);
        }

        private static CadIconButton FindTool(DependencyObject root)
        {
            if (root is CadIconButton button && button.Label == "楼梯大样") return button;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
                if (FindTool(VisualTreeHelper.GetChild(root, index)) is CadIconButton child) return child;
            return null;
        }

        private static List<DxfEntity> ReadEntities(string path)
        {
            var lines = File.ReadAllLines(path);
            var result = new List<DxfEntity>();
            for (var index = 0; index + 1 < lines.Length; index += 2)
            {
                if (lines[index].Trim() != "0") continue;
                var type = lines[index + 1].Trim();
                var groups = new Dictionary<int, double>();
                while (index + 3 < lines.Length && lines[index + 2].Trim() != "0")
                {
                    index += 2;
                    if (int.TryParse(lines[index].Trim(), out var key) && double.TryParse(lines[index + 1].Trim(), NumberStyles.Float,
                        CultureInfo.InvariantCulture, out var value)) groups.TryAdd(key, value);
                }
                result.Add(new DxfEntity(type, groups));
            }
            return result;
        }

        private sealed record DxfEntity(string Type, Dictionary<int, double> Groups)
        {
            internal double Get(int group) => Groups.TryGetValue(group, out var value) ? value : 0;
        }

        private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
