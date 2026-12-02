using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using BatchPdfPublisher.Views;

namespace Wanluo.StandaloneWorkbench
{
    public partial class MainWindow
    {
        private ProjectWorkspaceWindow _projectWorkspace;

        private void ProjectWorkspace_Click(object sender, RoutedEventArgs args)
        {
            if (_projectWorkspace != null) { _projectWorkspace.Activate(); return; }
            try
            {
                var window = new ProjectWorkspaceWindow(PickProjectTextAsync, async project =>
                {
                    if (!await CloseStudioAsync() || !ConfirmDraft() || !await CadEditor.ConfirmCloseAllAsync(true)) return false;
                    ReloadProjects(project);
                    return true;
                }, initialName: Session.Project?.Name) { Owner = this };
                _projectWorkspace = window;
                window.Closed += (_, _) => _projectWorkspace = null;
                window.Show();
            }
            catch (Exception error) { MessageBox.Show(this, error.Message, "项目管理"); }
        }

        private async Task<string> PickProjectTextAsync(Window projectWindow)
        {
            var state = CadEditor.Client.State;
            if (state.ActiveId == 0 || CadEditor.Client.IsBusy)
                throw new InvalidOperationException("请先打开需要取值的图纸。");
            if (state.Prompt != "命令") throw new InvalidOperationException("请先完成当前绘图命令，再拾取项目资料。");
            var drawing = state.ActiveId;
            if (state.SelectionCount != 0) CadEditor.Client.Command("@cancel");
            var selection = CadEditor.Client.State.SelectionVersion;
            var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var message = new TextBlock { Text = "在当前图纸中点选单行或多行文字。", Margin = new Thickness(0, 0, 0, 9) };
            var cancel = new Button { Content = "取消取值", HorizontalAlignment = HorizontalAlignment.Right };
            var body = new StackPanel { Margin = new Thickness(12) };
            body.Children.Add(message);
            body.Children.Add(cancel);
            var prompt = new Window
            {
                Title = "从 CAD 获取", Owner = this, Width = 310, SizeToContent = SizeToContent.Height, Content = body,
                ShowActivated = false, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
                Left = Left + Math.Max(10, ActualWidth - 340), Top = Top + 106
            };
            cancel.Click += (_, _) => completion.TrySetResult(null);
            prompt.Closed += (_, _) => completion.TrySetResult(null);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (_, _) =>
            {
                try
                {
                    if ((IsActive || prompt.IsActive) && (GetAsyncKeyState(27) & 0x8000) != 0)
                    {
                        completion.TrySetResult(null);
                        return;
                    }
                    if (CadEditor.Client.IsBusy) return;
                    var current = CadEditor.Client.State;
                    if (current.ActiveId != drawing)
                    {
                        completion.TrySetException(new InvalidOperationException("当前图纸已切换，请重新取值。"));
                        return;
                    }
                    if (current.SelectionVersion == selection) return;
                    selection = current.SelectionVersion;
                    var text = CadWorkspace.ProjectSelectionText(current);
                    if (text != null) completion.TrySetResult(text);
                    else message.Text = "请直接点选一个单行或多行文字对象。";
                }
                catch (Exception error) { completion.TrySetException(error); }
            };
            projectWindow.Hide();
            try
            {
                Workspace.SelectedIndex = 0;
                prompt.Show();
                CadEditor.FocusForProjectText();
                timer.Start();
                return await completion.Task;
            }
            finally
            {
                timer.Stop();
                if (prompt.IsVisible) prompt.Close();
                if (IsLoaded) { projectWindow.Show(); projectWindow.Activate(); }
            }
        }

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int virtualKey);
    }

    public partial class CadWorkspace
    {
        internal void FocusForProjectText() => Viewport.FocusDrawing();

        internal static string ProjectSelectionText(CadState state)
        {
            if (state.SelectionCount != 1) return null;
            return System.Linq.Enumerable.FirstOrDefault(state.Properties, property => property.Name == "内容")?.Value;
        }
    }
}
