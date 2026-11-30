using Autodesk.AutoCAD.ApplicationServices;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using static BatchPdfPublisher.Views.DoorWindowWpfUi;

namespace BatchPdfPublisher.Views
{
    internal sealed class DoorWindowLayoutPreviewForm : Window
    {
        private readonly IList<DoorWindowScheduleItem> _source;
        private readonly IList<DoorWindowScheduleItem> _scheduleItems;
        private readonly Document _document;
        private readonly int _scale;
        private readonly FrameDefinition _initialFrame;
        private readonly List<FrameDefinition> _frames;
        private readonly DoorWindowLayoutPreviewControl _preview = new DoorWindowLayoutPreviewControl();
        private readonly ComboBox _frameChoice = new ComboBox();
        private readonly TextBox _pageGap = new TextBox(), _itemGap = new TextBox(), _boundaryGap = new TextBox();
        private readonly CheckBox _includeSchedule = new CheckBox { Content = "同时插入门窗表" };
        private readonly CheckBox _includeNotes = new CheckBox { Content = "门窗设计说明" };
        private readonly CheckBox _autoFrame = new CheckBox { Content = "自动选择最小图框" };
        private readonly CheckBox _useTianzhengTitle = new CheckBox { Content = "天正图名标注", IsChecked = true };
        private readonly TextBlock _summary = Text("", 12, true);
        public DoorWindowElevationInsertionService.DoorWindowLayoutOptions Options { get; private set; }
        public IList<DoorWindowScheduleItem> OrderedItems => _preview.OrderedItems;
        public FrameDefinition SelectedLayoutFrame => SelectedFrame();

        public DoorWindowLayoutPreviewForm(Document document, IList<DoorWindowScheduleItem> items, int drawingScale, FrameDefinition selectedFrame,
            bool includeSchedule, bool includeNotes, bool useTianzhengTitle, IList<DoorWindowScheduleItem> scheduleItems = null)
        {
            _document = document;
            _scheduleItems = scheduleItems;
            _source = DoorWindowElevationInsertionService.ExpandFireRescueElevations(items).Select(item => item.CopyDivisionDraft()).ToList();
            _scale = Math.Max(1, drawingScale);
            _frames = new PublishPlanStore().LoadInsertionFrames().Where(x => !string.IsNullOrWhiteSpace(x.BlockName)).ToList();
            var saved = LoadSavedMargins();
            _initialFrame = selectedFrame
                ?? _frames.FirstOrDefault(x => !string.IsNullOrWhiteSpace(saved.LayoutFrameRegistrationId) && string.Equals(x.RegistrationId, saved.LayoutFrameRegistrationId, StringComparison.OrdinalIgnoreCase))
                ?? _frames.FirstOrDefault(x => !string.IsNullOrWhiteSpace(saved.LayoutFrameBlockName) && string.Equals(x.BlockName, saved.LayoutFrameBlockName, StringComparison.OrdinalIgnoreCase));
            Setup(this, "门窗立面排版", 1120, 680, 750, 480);
            var root = new DockPanel { Margin = new Thickness(14) };
            var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(Button("取消", Close));
            actions.Children.Add(Button("确认排版并插入", Confirm, "Publish", true));
            DockPanel.SetDock(actions, Dock.Right); footer.Children.Add(actions); footer.Children.Add(_summary);
            DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
            var settings = new StackPanel { Margin = new Thickness(10) };
            foreach (var frame in _frames) _frameChoice.Items.Add(new FrameChoice { Frame = frame });
            if (_frames.Count == 0) _frameChoice.Items.Add(new FrameChoice());
            _frameChoice.SelectedIndex = Math.Max(0, _frames.IndexOf(_initialFrame));
            Field(settings, "登记图框", _frameChoice);
            settings.Children.Add(Button("登记排版范围", RegisterLayoutRange, "Select"));
            Field(settings, "页间距 mm", _pageGap);
            Field(settings, "门窗间距 mm", _itemGap);
            Field(settings, "边界间距 mm", _boundaryGap);
            _includeSchedule.IsChecked = includeSchedule;
            _includeNotes.IsChecked = includeNotes;
            _includeNotes.IsEnabled = includeSchedule;
            _useTianzhengTitle.IsChecked = useTianzhengTitle;
            foreach (var toggle in new[] { _autoFrame, _includeSchedule, _includeNotes, _useTianzhengTitle })
            { toggle.Margin = new Thickness(0, 7, 0, 0); settings.Children.Add(toggle); }
            var right = Card(Panel("图框与排版", Scroll(settings)));
            right.Width = 222; right.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(right, Dock.Right); root.Children.Add(right);
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            tools.Children.Add(Button("锁定到本页", _preview.LockSelectedToPage));
            tools.Children.Add(Button("解锁", _preview.UnlockSelected));
            tools.Children.Add(Button("适合视图", _preview.Fit, "Frame"));
            var preview = Card(Panel("排版预览", _preview, tools));
            preview.ToolTip = "拖动门窗调整顺序 · 跨页拖动锁定到目标页 · 滚轮缩放 · 右键平移";
            root.Children.Add(preview); Content = root;

            SetMargins(saved);
            _frameChoice.SelectionChanged += (s, e) => RefreshLayout();
            _includeSchedule.Click += (s, e) => { _includeNotes.IsEnabled = _includeSchedule.IsChecked == true; RefreshLayout(); };
            _includeNotes.Click += (s, e) => RefreshLayout();
            _autoFrame.Click += (s, e) => { if (_autoFrame.IsChecked == true) ApplyAutoFrame(); };
            _useTianzhengTitle.Click += (s, e) => RefreshLayout();
            foreach (var input in new[] { _pageGap, _itemGap, _boundaryGap })
                input.LostKeyboardFocus += (s, e) => RefreshLayout();
            _preview.OrderChanged += RefreshSummary;
            Closing += (s, e) => SaveMargins();
            ContentRendered += (s, e) => { RefreshLayout(); ShowMissingRangeReminder(); };
        }

        /// <summary>排版参数持久化路径：记录上次使用的边距/页间距，下次打开自动恢复。</summary>
        internal static string LayoutSettingsPath { get { return BatchPdfPublisher.Services.UserDataPaths.SettingsFile("door-window-layout.ini"); } }

        internal static DoorWindowElevationInsertionService.DoorWindowLayoutOptions LoadSavedMargins()
        {
            var options = new DoorWindowElevationInsertionService.DoorWindowLayoutOptions();
            try
            {
                if (System.IO.File.Exists(LayoutSettingsPath))
                {
                    var data = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var line in System.IO.File.ReadAllLines(LayoutSettingsPath))
                    {
                        var i = line.IndexOf('=');
                        if (i > 0) data[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                    }
                    options.LeftMargin = ReadDouble(data, "Left", options.LeftMargin);
                    options.RightMargin = ReadDouble(data, "Right", options.RightMargin);
                    options.TopMargin = ReadDouble(data, "Top", options.TopMargin);
                    options.BottomMargin = ReadDouble(data, "Bottom", options.BottomMargin);
                    options.PageGap = ReadDouble(data, "PageGap", options.PageGap);
                    options.ItemGap = ReadDouble(data, "ItemGap", options.ItemGap);
                    options.BoundaryGap = ReadDouble(data, "BoundaryGap", options.BoundaryGap);
                    string frameRegistrationId;
                    if (data.TryGetValue("FrameRegistrationId", out frameRegistrationId)) options.LayoutFrameRegistrationId = frameRegistrationId;
                    string frameBlockName;
                    if (data.TryGetValue("FrameBlockName", out frameBlockName)) options.LayoutFrameBlockName = frameBlockName;
                    string scheduleValue;
                    if (data.TryGetValue("IncludeSchedule", out scheduleValue)) options.IncludeSchedule = string.Equals(scheduleValue, "1", StringComparison.Ordinal) || string.Equals(scheduleValue, "true", StringComparison.OrdinalIgnoreCase);
                    string notesValue;
                    if (data.TryGetValue("IncludeScheduleNotes", out notesValue)) options.IncludeScheduleNotes = string.Equals(notesValue, "1", StringComparison.Ordinal) || string.Equals(notesValue, "true", StringComparison.OrdinalIgnoreCase);
                    string titleValue;
                    if (data.TryGetValue("UseTianzhengTitle", out titleValue)) options.UseTianzhengTitle = !string.Equals(titleValue, "0", StringComparison.Ordinal) && !string.Equals(titleValue, "false", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { }
            return options;
        }

        private static double ReadDouble(System.Collections.Generic.IDictionary<string, string> data, string key, double fallback)
        {
            string value;
            double result;
            return data.TryGetValue(key, out value) && double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out result) && result >= 0d ? result : fallback;
        }

        private void SaveMargins()
        {
            try
            {
                var options = ReadOptions();
                var frame = SelectedFrame();
                var lines = new[]
                {
                    "Left=" + options.LeftMargin.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "Right=" + options.RightMargin.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "Top=" + options.TopMargin.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "Bottom=" + options.BottomMargin.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "PageGap=" + options.PageGap.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "ItemGap=" + options.ItemGap.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "BoundaryGap=" + options.BoundaryGap.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "FrameRegistrationId=" + (frame == null ? string.Empty : frame.RegistrationId ?? string.Empty),
                    "FrameBlockName=" + (frame == null ? string.Empty : frame.BlockName ?? string.Empty),
                    "IncludeSchedule=" + (options.IncludeSchedule ? "1" : "0"),
                    "IncludeScheduleNotes=" + (options.IncludeScheduleNotes ? "1" : "0"),
                    "UseTianzhengTitle=" + (options.UseTianzhengTitle ? "1" : "0")
                };
                System.IO.File.WriteAllLines(LayoutSettingsPath, lines);
            }
            catch { }
        }

        private sealed class FrameChoice { public FrameDefinition Frame; public override string ToString() { return Frame == null ? "未选择图框" : Frame.SelectionName; } }

        private void SetMargins(DoorWindowElevationInsertionService.DoorWindowLayoutOptions options)
        {
            _pageGap.Text = options.PageGap.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            _itemGap.Text = options.ItemGap.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            _boundaryGap.Text = options.BoundaryGap.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        }

        private DoorWindowElevationInsertionService.DoorWindowLayoutOptions ReadOptions()
        {
            var frame = SelectedFrame(); var hasRange = FrameLayoutRangeService.HasValidRange(frame);
            return new DoorWindowElevationInsertionService.DoorWindowLayoutOptions
            {
                LeftMargin = hasRange ? frame.LayoutLeftMargin : 0d, RightMargin = hasRange ? frame.LayoutRightMargin : 0d,
                TopMargin = hasRange ? frame.LayoutTopMargin : 0d, BottomMargin = hasRange ? frame.LayoutBottomMargin : 0d, PageGap = Parse(_pageGap.Text, 30d),
                ItemGap = Parse(_itemGap.Text, 5d),
                BoundaryGap = Parse(_boundaryGap.Text, 10d),
                LayoutFrameRegistrationId = SelectedFrame() == null ? null : SelectedFrame().RegistrationId,
                LayoutFrameBlockName = SelectedFrame() == null ? null : SelectedFrame().BlockName,
                IncludeSchedule = (_includeSchedule.IsChecked == true),
                ScheduleItems = _scheduleItems,
                IncludeScheduleNotes = (_includeSchedule.IsChecked == true) && (_includeNotes.IsChecked == true),
                UseTianzhengTitle = (_useTianzhengTitle.IsChecked == true)
            };
        }

        private async void RegisterLayoutRange()
        {
            var frame = SelectedFrame();
            if (frame == null) { MessageBox.Show(this, "请选择排版图框。", Title, MessageBoxButton.OK, MessageBoxImage.Information); return; }
            if (!FrameLayoutRangeService.ConfirmCompanyRangeUpdate(frame)) return;
            DetailLayoutOptions selected = null; Exception failure = null;
            try
            {
                var current = new DetailLayoutOptions { ItemGap = Parse(_itemGap.Text, 5d), PageGap = Parse(_pageGap.Text, 30d) };
                await CadCommandContext.ExecuteAsync(() =>
                {
                    using (_document.Editor.StartUserInteraction(this))
                    {
                        var anchor = DetailLayoutService.InsertFrameForRange(_document, frame, 1);
                        if (anchor != null) selected = DetailLayoutService.PromptLayoutRange(_document, frame, 1, anchor, current);
                        if (selected != null)
                            FrameLayoutRangeService.SaveRange(frame, selected.LeftMargin, selected.RightMargin, selected.TopMargin, selected.BottomMargin);
                    }
                });
            }
            catch (Exception exception) { failure = exception; }
            if (failure != null) { MessageBox.Show(this, failure.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            if (selected != null) RefreshLayout();
        }
        private static double Parse(string text, double fallback) { double value; return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value) && value >= 0 ? value : fallback; }

        private void RefreshLayout()
        {
            var frame = SelectedFrame();
            Options = ReadOptions();
            try
            {
                // 首次打开时预览控件尚未加载数据（OrderedItems 为空），必须用初始数据源 _source；
                // 之后重建时基于拖拽后的顺序（锁定状态保存在 item 上，随重建保留）。
                var source = _preview.OrderedItems.Count > 0 ? _preview.OrderedItems.ToList() : _source;
                _preview.SetLayout(source, frame, _scale, Options);
                RefreshSummary(frame);
            }
            catch (Exception exception) { _summary.Text = exception.Message; }
        }

        /// <summary>只刷新页数与摘要（不重建布局，保留拖拽顺序与锁定状态）。</summary>
        private void RefreshSummary()
        {
            try { RefreshSummary(SelectedFrame()); }
            catch (Exception exception) { _summary.Text = exception.Message; }
        }

        private void RefreshSummary(FrameDefinition frame)
        {
            _summary.Text = _preview.OrderedItems.Count + " 个门窗";
            var lockedCount = _preview.OrderedItems.Count(x => x.LockedPage > 0);
            if (lockedCount > 0) _summary.Text += " · 锁定 " + lockedCount + " 个";
            if (frame != null)
            {
                var plan = DoorWindowElevationInsertionService.ComputeLayout(_preview.OrderedItems, _scale, frame, Options);
                _summary.Text += " · " + plan.PageCount + " 页 " + frame.PaperDisplay + " · 页间距 " + Options.PageGap.ToString("0.##") + " mm";
            }
        }

        private FrameDefinition SelectedFrame()
        { var choice = _frameChoice.SelectedItem as FrameChoice; return choice == null ? null : choice.Frame; }

        private void ShowMissingRangeReminder()
        {
            var frame = SelectedFrame(); if (frame == null || FrameLayoutRangeService.HasValidRange(frame)) return;
            MessageBox.Show(this, "当前图框尚未登记排版范围。\r\n\r\n请点击“登记排版范围”，程序将插入一个 1:1 图框供您框选，并把范围写入图框登记。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        /// <summary>自动选择最小图框：比较页数与纸张面积，选出最省纸方案并切换到该图框。</summary>
        private void ApplyAutoFrame()
        {
            try
            {
                var options = ReadOptions();
                var best = DoorWindowElevationInsertionService.PickSmallestFrame(_preview.OrderedItems.ToList(), _scale, _frames, options);
                if (best == null)
                {
                    _autoFrame.IsChecked = false;
                    _summary.Text = "没有可放下的登记图框（请检查图框登记与排版参数）。";
                    return;
                }
                var index = _frames.FindIndex(x => string.Equals(x.RegistrationId, best.RegistrationId, StringComparison.OrdinalIgnoreCase));
                if (index >= 0 && _frameChoice.SelectedIndex != index) _frameChoice.SelectedIndex = index;
                else RefreshSummary();
            }
            catch (Exception exception) { _summary.Text = "自动选择图框失败：" + exception.Message; }
        }

        private void Confirm()
        {
            var frame = SelectedFrame();
            if (frame == null) { MessageBox.Show(this, "请选择排版图框。", Title, MessageBoxButton.OK, MessageBoxImage.Information); return; }
            Options = ReadOptions();
            try { DoorWindowElevationInsertionService.ComputeLayout(_preview.OrderedItems, _scale, frame, Options); }
            catch (Exception exception) { MessageBox.Show(this, "排版校验失败：" + exception.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning); return; }
            SaveMargins();
            DialogResult = true;
        }

    }
}
