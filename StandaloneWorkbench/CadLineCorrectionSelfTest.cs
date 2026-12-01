using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BatchPdfPublisher.Services;

namespace Wanluo.StandaloneWorkbench
{
    internal static class CadLineCorrectionSelfTest
    {
        internal static async Task RunAsync(CadWorkspace workspace, string root, Action<Window, string> capture)
        {
            var client = workspace.Client;
            var original = client.State.ActiveId;
            var input = Path.Combine(root, "线条校正源图.dxf");
            File.WriteAllText(input, Fixture);
            var originalBytes = File.ReadAllBytes(input);
            await client.OpenAsync(input);
            var document = client.State.ActiveId;
            var before = Snapshot();
            Check(before.Items.Length == 4 && client.State.EntityCount == 5, "Locked object was selectable or fixture was incomplete");
            Check(before.Items.Count(item => item.Skip != null) == 1, "Unsupported object was accepted");
            Check(Item(before, 0).Points[1].Y == 5 && Item(before, 1400).Closed, "Fixture geometry");

            Show(() => Check(workspace.ExecuteCommand("XTJZ"), "Correction command failed"), form =>
            {
                var preview = (CadCorrectionPreview)((ContentControl)form.Inputs["preview"]).Content;
                form.UpdateLayout();
                Check(preview.ActualWidth > 250 && form.ApplyButton.IsEnabled, "Correction preview or apply button missing");
                ((ComboBox)form.Inputs["plane"]).SelectedIndex = 1;
                capture(form, Path.Combine(root, "line-correction-preview.png"));
                form.Close();
            });
            Check(!client.State.Documents.Single(drawing => drawing.Id == document).Dirty && !client.State.CanUndo,
                "Cancel changed the document");
            var changed = before.Items.Select(item => CadCorrectionRow.Analyze(item, new LineCorrectionOptions())).ToArray();
            client.Command("@cancel");
            var stale = false;
            try { CadNative.ApplyCorrection(client.Handle, before, changed); }
            catch (IOException) { stale = true; }
            Check(stale && !client.State.CanUndo, "Stale selection was applied");

            Snapshot();
            var ribbon = (TabControl)workspace.FindName("EditTools");
            var precedingTab = ribbon.SelectedIndex;
            ribbon.SelectedItem = ribbon.Items.Cast<TabItem>().Single(tab => Equals(tab.Header, "修改"));
            workspace.UpdateLayout();
            var button = FindTool(ribbon);
            Check(button != null && Equals(button.Tag, "XTJZ"), "Correction missing from Modify ribbon");
            Show(() => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)), form =>
            {
                Check(form.ApplyButton.IsEnabled, "Correction had no changes to apply");
                form.ApplyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(!form.IsVisible, "Correction form did not complete");
            });
            ribbon.SelectedIndex = precedingTab;
            VerifyCorrected(Snapshot());
            client.Command("@undo");
            var undone = Snapshot();
            Check(Item(undone, 0).Points[1].Y == 5 && Item(undone, 1400).Points[1].Y == 4 &&
                Item(undone, 3500).Points.All(point => point.Z == 30) && !client.State.CanUndo, "Single undo did not restore the entire batch");
            client.Command("@redo");
            VerifyCorrected(Snapshot());

            var dxf = Path.Combine(root, "线条校正结果.dxf");
            var dwg = Path.Combine(root, "线条校正结果.dwg");
            await client.SaveAsync(dxf);
            await client.SaveAsync(dwg);
            var pairs = File.ReadAllLines(dxf);
            bool HasGroup(string group, double expected) => pairs.Where((_, i) => i % 2 == 0)
                .Select((code, i) => (code: code.Trim(), value: pairs[i * 2 + 1].Trim()))
                .Any(pair => pair.code == group && double.TryParse(pair.value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var value) && Near(value, expected));
            Check(HasGroup("40", 3.125) && HasGroup("41", 4.25) && HasGroup("42", .5), "DXF lost tapered widths or bulge");
            client.Close(document);
            foreach (var path in new[] { dxf, dwg })
            {
                await client.OpenAsync(path);
                VerifyCorrected(Snapshot());
                var locked = client.State.Layers.Single(layer => layer.Name == "LOCKED");
                Check(locked.Locked, "Saving correction unlocked another layer");
                CadNative.Check(CadNative.wl_layer(client.Handle, locked.Id, 1, 0, 0));
                var untouched = Item(Snapshot(), 5000);
                Check(untouched.Points[1].Y == 5 && untouched.Points.All(point => point.Z == 15), "Correction modified a locked line");
                client.Close(client.State.ActiveId);
            }
            Check(originalBytes.SequenceEqual(File.ReadAllBytes(input)), "Original DXF was overwritten");
            client.Activate(original);
            workspace.RefreshState();
            File.WriteAllText(Path.Combine(root, "cad-line-correction-result.txt"), "CAD_LINE_CORRECTION_OK ribbon command preview cancel stale locked closed bulge widths atomicUndo redo DWG DXF");

            CadCorrectionSelection Snapshot()
            {
                client.Command("@all");
                return CadNative.CorrectionSelection(client.Handle);
            }

            void Show(Action trigger, Action<CadParameterWindow> test)
            {
                Exception failure = null;
                var opened = false;
                void OnOpen(CadParameterWindow form)
                {
                    opened = true;
                    try { test(form); }
                    catch (Exception error) { failure = error; if (form.IsVisible) form.Close(); }
                }
                workspace.ParameterWindowOpened += OnOpen;
                try { trigger(); }
                finally { workspace.ParameterWindowOpened -= OnOpen; }
                if (failure != null) throw failure;
                Check(opened, "Correction window did not open");
            }
        }

        private static CadIconButton FindTool(DependencyObject element)
        {
            if (element is CadIconButton button && button.Label == "线条校正") return button;
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
                if (FindTool(VisualTreeHelper.GetChild(element, index)) is CadIconButton match) return match;
            return null;
        }

        private static CadCorrectionItem Item(CadCorrectionSelection selection, double x) => selection.Items.Single(item =>
            item.Points != null && Math.Abs(item.Points[0].X - x) < 5);

        private static void VerifyCorrected(CadCorrectionSelection selection)
        {
            var line = Item(selection, 0);
            var polyline = Item(selection, 1400);
            var arc = Item(selection, 3500);
            Check(selection.Items.Length == 4 && selection.Items.Count(item => item.Skip != null) == 1, "Correction changed the selection contents");
            Check(line.Points.All(point => Near(point.Y, 2.5) && Near(point.Z, 0)), "Line midpoint, horizontal or Z was incorrect");
            Check(polyline.Closed && polyline.Points.Length == 4 && Near(polyline.Points[0].Y, polyline.Points[1].Y) &&
                Near(polyline.Points[1].X, polyline.Points[2].X) && polyline.Points.All(point => Near(point.Z, 0)), "Polyline lost closure or axes");
            Check(arc.ArcPreview?.Length > 2 && arc.Points.All(point => Near(point.Z, 0)) && Near(arc.Points[1].Y, 2), "Arc polyline lost shape or elevation correction");
        }

        private static bool Near(double actual, double expected) => Math.Abs(actual - expected) < 1e-6;
        private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

        private const string Fixture = "0\nSECTION\n2\nHEADER\n9\n$ACADVER\n1\nAC1027\n0\nENDSEC\n"
            + "0\nSECTION\n2\nTABLES\n0\nTABLE\n2\nLAYER\n70\n2\n0\nLAYER\n2\n0\n70\n0\n62\n7\n6\nCONTINUOUS\n"
            + "0\nLAYER\n2\nLOCKED\n70\n4\n62\n1\n6\nCONTINUOUS\n0\nENDTAB\n0\nENDSEC\n0\nSECTION\n2\nENTITIES\n"
            + "0\nLINE\n8\n0\n10\n0\n20\n0\n30\n20\n11\n1000\n21\n5\n31\n20\n"
            + "0\nLWPOLYLINE\n8\n0\n90\n4\n70\n1\n38\n50\n10\n1400\n20\n0\n40\n3.125\n41\n4.25\n10\n2400\n20\n4\n10\n2403\n20\n1000\n10\n1400\n20\n1002\n"
            + "0\nLWPOLYLINE\n8\n0\n90\n2\n38\n30\n10\n3500\n20\n0\n42\n0.5\n10\n4500\n20\n2\n"
            + "0\nLINE\n8\nLOCKED\n10\n5000\n20\n0\n30\n15\n11\n6000\n21\n5\n31\n15\n"
            + "0\nCIRCLE\n8\n0\n10\n7100\n20\n500\n40\n500\n0\nENDSEC\n0\nEOF\n";
    }
}
