using System;
using System.IO;
using System.Linq;
using System.Windows;

namespace Wanluo.StandaloneWorkbench
{
    public partial class CadWorkspace
    {
        internal event Action<StandaloneStairWindow> StairEditorOpened;

        private bool EditStair()
        {
            if (!CommitFocusedProperty() || (Client.State.ActiveId == 0 && !NewDrawing())) return false;
            var target = Client.State;
            var layout = target.Layouts.Single(item => item.Current).Id;
            if (!Run(() => Client.Command("@cancel"))) return false;
            var owner = Window.GetWindow(this);
            var session = (owner as MainWindow)?.Session;
            var dialog = new StandaloneStairWindow(session?.Project?.Name, (drawing, combined) =>
            {
                var batch = new CadStairPrimitives(drawing.Arrange(combined));
                var patterns = Path.Combine(WorkbenchRuntime.PackageRoot, "用户配置文件", "填充素材");
                CadNative.Check(CadNative.wl_stair_place(Client.Handle, target.ActiveId, layout, target.EditingViewport,
                    batch.Items.ToArray(), batch.Items.Count, batch.Points.ToArray(), batch.Points.Count,
                    batch.Strings.ToArray(), batch.Strings.Count, patterns));
            }, session?.ProjectFolder) { Owner = owner };
            _parameterOpen = true;
            try
            {
                StairEditorOpened?.Invoke(dialog);
                if (dialog.ShowDialog() == true)
                    Status.Text = "指定楼梯大样插入点。可输入坐标或按 Esc 取消。";
            }
            finally { _parameterOpen = false; RefreshState(); Viewport.FocusDrawing(); }
            return true;
        }
    }
}
