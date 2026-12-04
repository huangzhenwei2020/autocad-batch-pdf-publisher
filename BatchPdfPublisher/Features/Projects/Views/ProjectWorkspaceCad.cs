using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using System;
using System.Threading.Tasks;
using System.Windows;
using BatchPdfPublisher.Services;
using BatchPdfPublisher.ViewModels;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace BatchPdfPublisher.Views
{
    internal static class ProjectWorkspaceCad
    {
        private static ProjectWorkspaceWindow _window;

        internal static void Show(PublisherViewModel publisher = null, Window owner = null, Action refresh = null)
        {
            if (_window != null) { _window.Activate(); return; }
            try
            {
                publisher?.SaveProjectParameters();
                var window = new ProjectWorkspaceWindow(PickTextAsync,
                    hostSettings: publisher == null ? (Action<Window>)null
                    : current =>
                    {
                        publisher.ReloadProjectWorkspace();
                        BppDialog.Show(new BppProjectWindow(publisher) { Title = "发布项目设置" }, current);
                    },
                    initialName: publisher?.SelectedProject?.Name);
                _window = window;
                window.Closed += (sender, args) =>
                {
                    _window = null;
                    if (owner != null)
                    {
                        owner.Show();
                        try { publisher?.ReloadProjectWorkspace(); refresh?.Invoke(); }
                        catch (Exception error) { MessageBox.Show(owner, error.Message, "项目管理"); }
                    }
                };
                owner?.Hide();
                AcApp.ShowModelessWindow(window);
            }
            catch (Exception error)
            {
                _window = null;
                owner?.Show();
                MessageBox.Show(error.Message, "项目管理", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        internal static void ShowForFrame(Window owner, string scopeIdentity)
        {
            var window = new ProjectWorkspaceWindow(PickTextAsync);
            window.SelectDrawingScope(scopeIdentity);
            BppDialog.Show(window, owner);
        }

        private static async Task<string> PickTextAsync(Window window)
        {
            var document = AcApp.DocumentManager.MdiActiveDocument;
            if (document == null) throw new InvalidOperationException("请先打开需要取值的 CAD 图纸。");
            string value = null;
            await CadCommandContext.ExecuteAsync(() =>
            {
                if (AcApp.DocumentManager.MdiActiveDocument != document)
                    throw new InvalidOperationException("当前图纸已切换，请重新取值。");
                PromptNestedEntityResult picked;
                using (document.Editor.StartUserInteraction(window))
                    picked = document.Editor.GetNestedEntity(new PromptNestedEntityOptions("\n点选单行文字、多行文字或图块属性，Esc 取消："));
                if (picked.Status != PromptStatus.OK) return;
                if (AcApp.DocumentManager.MdiActiveDocument != document || picked.ObjectId.Database != document.Database)
                    throw new InvalidOperationException("当前图纸已切换，请重新取值。");
                using (var tr = document.Database.TransactionManager.StartOpenCloseTransaction())
                    value = ReadText(tr.GetObject(picked.ObjectId, OpenMode.ForRead) as Entity);
                if (value == null)
                    throw new InvalidOperationException("所选对象没有可读取的文字，请直接点选文字或图块属性。");
            });
            return value;
        }

        internal static string ReadText(Entity entity)
        {
            if (entity is AttributeReference attribute && attribute.IsMTextAttribute)
                using (var multiline = attribute.MTextAttribute) return multiline?.Text;
            if (entity is MText mtext) return mtext.Text;
            if (entity is DBText text) return ExternalCadLibrary.DecodeCadTextSymbols(text.TextString);
            return null;
        }
    }
}
