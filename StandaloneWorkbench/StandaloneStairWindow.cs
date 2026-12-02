using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using BatchPdfPublisher.Services;
using BatchPdfPublisher.BuildingModel;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using WL.Stair.Cad2022;
using WL.Stair.CadShared;
using WL.Stair.Core.Calculation;
using WL.Stair.Core.Domain;
using WL.Stair.Core.Validation;

namespace Wanluo.StandaloneWorkbench
{
    internal sealed class StandaloneStairWindow : Window
    {
        private readonly WebView2 _view = new WebView2();
        private readonly TextBlock _message = new TextBlock { Text = "正在打开楼梯参数…", Margin = new Thickness(20), TextWrapping = TextWrapping.Wrap };
        private readonly JsonDataSerializer _serializer = new JsonDataSerializer();
        private readonly StairProjectStorage _storage;
        private readonly string _projectFolder;
        private readonly StairProjectConstraintService _constraints = new StairProjectConstraintService();
        private readonly StairProjectCalculator _calculator = new StairProjectCalculator();
        private readonly StairClearanceValidator _clearance = new StairClearanceValidator();
        private readonly Action<CadStairDrawing, bool> _place;
        private State _state;
        private string _lastSvg = "", _lastScreen = "剖面预览";
        private string _editorUri;
        private bool _closing, _ready;

        internal event Action<CoreWebView2> PreviewReady;

        internal StandaloneStairWindow(string projectName, Action<CadStairDrawing, bool> place, string projectFolder = null)
        {
            _place = place;
            _projectFolder = projectFolder;
            _storage = new StairProjectStorage(projectName ?? "默认项目", UserDataPaths.RootDirectory);
            _state = CreateState(_storage.LoadOrDefault());
            Title = "万落独立工作台 · 楼梯大样";
            var area = SystemParameters.WorkArea;
            Width = Math.Min(1360, area.Width);
            Height = Math.Min(840, area.Height);
            MinWidth = Math.Min(890, area.Width);
            MinHeight = Math.Min(560, area.Height);
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            Content = _message;
            Loaded += async (_, __) => await LoadEditorAsync();
            Closed += (_, __) =>
            {
                _closing = true;
                if (_view.CoreWebView2 != null) _view.CoreWebView2.WebMessageReceived -= Receive;
                _view.Dispose();
            };
        }

        private State CreateState(StairProjectDefinition project)
        {
            project.ProjectName = _storage.ActiveProjectName;
            _constraints.Normalize(project);
            _constraints.Apply(project);
            return new State { Project = project, SavedSchemes = _storage.LoadSchemeNames() };
        }

        private async Task LoadEditorAsync()
        {
            if (Content == _view) return;
            try
            {
                var folder = Path.Combine(UserDataPaths.RootDirectory, "运行缓存", "楼梯编辑器");
                var environment = await CoreWebView2Environment.CreateAsync(null, folder);
                if (_closing) return;
                Content = _view;
                await _view.EnsureCoreWebView2Async(environment);
                if (_closing) return;
                var core = _view.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.NewWindowRequested += (_, args) => args.Handled = true;
                core.NavigationStarting += (_, args) =>
                {
                    if (_editorUri == null && (args.Uri == "about:blank" || args.Uri.StartsWith("data:text/html;", StringComparison.Ordinal)))
                        _editorUri = args.Uri;
                    else args.Cancel = true;
                };
                core.NavigationCompleted += (_, args) => TestTrace("Navigation completed " + args.IsSuccess + " " + args.WebErrorStatus);
                core.WebMessageReceived += Receive;
                _view.NavigateToString(StairEditorPage.Build(_serializer.Serialize(_state), standalone: true));
            }
            catch (Exception error)
            {
                if (_closing) return;
                TestTrace("Initialization failed " + error);
                _message.Text = "无法打开楼梯参数。" + error.Message;
                Content = _message;
            }
        }

        private void Receive(object sender, CoreWebView2WebMessageReceivedEventArgs args)
        {
            if (_closing || (args.Source != "about:blank" && args.Source != _editorUri)) return;
            try { Handle(_serializer.Deserialize<Message>(args.WebMessageAsJson)); }
            catch (Exception error) { TestTrace(error.ToString()); SendPreview(_lastSvg, error.Message, false, _lastScreen); }
        }

        private void Handle(Message message)
        {
            if (message == null) return;
            if (message.Action == "cancel") { Close(); return; }
            if (message.State?.Project != null) _state = message.State;
            _state.Project.ProjectName = _storage.ActiveProjectName;
            switch (message.Action)
            {
                case "model-floors":
                    var dialog = new StairModelFloorWindow(_state.Project, _storage, ReadModelFloorSources(null)) { Owner = this };
                    if (dialog.ShowDialog() != true) return;
                    if (dialog.Opened != null) _state = CreateState(dialog.Opened);
                    else
                    {
                        _state.Project.ModelBinding = dialog.Binding;
                        _state.Project.StairNumber = dialog.StairNumber;
                        if (dialog.UnmatchedPlanFloorIds?.Count > 0)
                            _state.Project.PlanSources = _state.Project.PlanSources.Where(source =>
                                source == null || !dialog.UnmatchedPlanFloorIds.Contains(source.FloorId)).ToList();
                        _state = CreateState(_state.Project);
                    }
                    SendState();
                    return;
                case "reset":
                    _state = CreateState(StairProjectDefinition.CreateDefault());
                    SendState();
                    return;
                case "load-scheme":
                    var saved = _storage.LoadScheme(message.Target) ?? throw new InvalidOperationException("找不到楼梯方案。");
                    saved.SubprojectName = _state.Project.SubprojectName;
                    saved.BuildingNumber = _state.Project.BuildingNumber;
                    _state = CreateState(saved);
                    _storage.Save(_state.Project);
                    SendState();
                    return;
                case "delete-scheme":
                    _storage.DeleteScheme(message.Target);
                    SendState();
                    return;
            }

            _constraints.Normalize(_state.Project);
            _constraints.Apply(_state.Project);
            var binding = _state.Project.ModelBinding;
            if (binding != null && (message.Action == "save" || message.Action == "confirm" || message.Action == "confirm-layout"))
                binding.EnsureCurrent(ReadModelFloorSources(binding.SubprojectId).SingleOrDefault());
            TestTrace("Handling " + message.Action);
            var outcome = _calculator.Calculate(_state.Project);
            if (!outcome.IsSuccess)
            {
                var issues = string.Join("；", outcome.Issues.Select(issue => issue.Message));
                TestTrace(issues);
                SendPreview(_lastSvg, issues, false, _lastScreen);
                return;
            }
            if (message.Action == "save-scheme")
            {
                _storage.SaveScheme(message.Target, _state.Project);
                SendState();
                return;
            }
            if (message.Action == "save") _storage.Save(_state.Project);

            var drawing = new CadStairDrawing(_state.Project, outcome.Result);
            if (message.Action is "confirm" or "confirm-layout")
            {
                _storage.Save(_state.Project);
                _place(drawing, message.Action == "confirm-layout");
                DialogResult = true;
                return;
            }
            var warningIssues = outcome.Issues.Concat(_clearance.Validate(_state.Project, drawing.Section))
                .Where(issue => issue.Severity == ValidationSeverity.Warning).ToArray();
            var summary = string.Join("；", outcome.Result.Storeys.Select(storey =>
                $"{storey.Id} · {storey.Flights.Count} 跑 · {storey.TotalRiserCount} 级 · 踢面 {storey.RiserHeight:0.#} mm"));
            if (message.Action == "save") summary = "参数已保存。" + summary;
            if (warningIssues.Length > 0) summary += "；" + string.Join("；", warningIssues.Select(issue => issue.Message).Distinct());
            var plan = message.Action switch
            {
                "plan-preview" when int.TryParse(message.Target, out var index) && index >= 0 && index < drawing.Plans.Count => drawing.Plans[index],
                "plan-floor-preview" => drawing.Plans.FirstOrDefault(item => string.Equals(item.FloorId, message.Target, StringComparison.OrdinalIgnoreCase)),
                _ => null
            };
            var combined = message.Action is "layout-preview" or "layout-move";
            var view = plan?.View ?? drawing.Section;
            _lastSvg = combined ? CombinedSvg(drawing) : StairEditorPreview.Build(view, _state.Project, _state.SelectedComponentId, plan?.Label);
            _lastScreen = combined ? "整套预览" : plan != null ? plan.Label + "楼梯平面示意" : "剖面预览";
            SendPreview(_lastSvg, summary, true, _lastScreen, combined || plan != null, warningIssues);
            if (!_ready)
            {
                _ready = true;
                PreviewReady?.Invoke(_view.CoreWebView2);
            }
        }

        private List<StairBuildingFloorSource> ReadModelFloorSources(string subprojectId) =>
            _serializer.Deserialize<List<StairBuildingFloorSource>>(BuildingModelCatalog.StairFloorSources(_projectFolder, subprojectId));

        private void SendState()
        {
            _state.SavedSchemes = _storage.LoadSchemeNames();
            Send(new { type = "state", state = _state });
        }

        private void SendPreview(string svg, string summary, bool success, string toolbarTitle, bool resetView = false,
            ValidationIssue[] warnings = null) => Send(new
        {
            type = "preview", svg, summary, success, toolbarTitle, resetView,
            errorComponents = Array.Empty<string>(), warningComponents = warnings?.Select(issue => issue.ParameterName.Split('.')[0]).Where(id => !string.IsNullOrWhiteSpace(id)).ToArray() ?? Array.Empty<string>(),
            errorAll = !success, warningAll = false
        });

        private void Send(object message) => _view.CoreWebView2?.PostWebMessageAsJson(_serializer.Serialize(message));

        private static void TestTrace(string text)
        {
            if (App.IsSelfTest) File.AppendAllText(Path.Combine(UserDataPaths.RootDirectory, "stair-editor-test.log"), text + Environment.NewLine);
        }

        private static string CombinedSvg(CadStairDrawing drawing)
        {
            var positions = drawing.Arrange(true);
            var right = positions.Max(item => CadStairDrawing.Bounds(item.View).Right + item.X);
            var top = positions.Max(item => CadStairDrawing.Bounds(item.View).Top + item.Y);
            var margin = 350.0 + drawing.Project.DrawingScale * 10;
            var output = new StringBuilder(FormattableString.Invariant($"<svg id='sectionSvg' viewBox='{-margin} {-top - margin} {right + 2 * margin} {top + 2 * margin}'>"));
            foreach (var item in positions)
            {
                var svg = StairEditorPreview.Build(item.View, null, null, null);
                output.AppendFormat(CultureInfo.InvariantCulture, "<g transform='translate({0},{1})'>", item.X, -item.Y);
                var start = svg.IndexOf('>') + 1;
                output.Append(svg, start, svg.LastIndexOf("</svg>", StringComparison.Ordinal) - start);
                if (item.View.Title is { } title)
                    output.AppendFormat(CultureInfo.InvariantCulture, "<text x='{0}' y='{1}' style='font-size:{2}px'>{3}</text>",
                        title.Position.X, -title.Position.Y, title.Scale * 3.5, StairEditorPreview.Escape(title.Text));
                output.Append("</g>");
            }
            return output.Append("</svg>").ToString();
        }

        private sealed class State
        {
            public StairProjectDefinition Project { get; set; }
            public string SelectedComponentId { get; set; }
            public bool BaseElevationLocked { get; set; } = true;
            public bool DirectionLinked { get; set; } = true;
            public bool ConstructionLinked { get; set; } = true;
            public bool SectionRepresentationLinked { get; set; } = true;
            public object[] LayoutFrames { get; set; } = Array.Empty<object>();
            public string SelectedLayoutFrameId { get; set; } = "__NO_FRAME__";
            public IList<string> SavedSchemes { get; set; }
        }

        private sealed class Message
        {
            public string Action { get; set; }
            public string Target { get; set; }
            public State State { get; set; }
        }
    }
}
