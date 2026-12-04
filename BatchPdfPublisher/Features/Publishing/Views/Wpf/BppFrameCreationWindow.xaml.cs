using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Autodesk.AutoCAD.ApplicationServices;
using BatchPdfPublisher.Models;
using BatchPdfPublisher.Services;
using AcColor = Autodesk.AutoCAD.Colors.Color;

namespace BatchPdfPublisher.Views
{
    public sealed class MissingFrameLayoutRangeVisibility : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is FrameDefinition frame && !FrameLayoutRangeService.HasValidRange(frame)
                ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }

    public partial class BppFrameCreationWindow : BppCadWindow
    {
        private const double Spacing = 6;
        public static GridLength PanelGap => new GridLength(Spacing);
        public static Thickness PanelInset => new Thickness(Spacing);
        public static Thickness ControlGap => new Thickness(Spacing, 0, 0, 0);
        private bool IsRegisteredMode => ReferenceEquals(FrameTabs.SelectedItem, RegisteredFrameTab);
        private readonly Action _refresh;
        private bool _loading = true;
        private AcColor _color = AcColor.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, 7);
        private readonly Dictionary<string, string> _settings;
        private readonly FrameProjectTitlePanel _projectInfo;
        private static string SettingsPath => UserDataPaths.SettingsFile("frame-creation.settings", "BatchPdfPublisher.frame-creation.settings");

        public BppFrameCreationWindow(Document document, Action refresh, bool showRegistered = false)
        {
            _refresh = refresh;
            BindDocument(document);
            InitializeComponent();
            Width = Math.Min(Width, Math.Max(MinWidth, SystemParameters.WorkArea.Width - 24));
            Height = Math.Min(Height, Math.Max(MinHeight, SystemParameters.WorkArea.Height - 24));
            _projectInfo = new FrameProjectTitlePanel(document, showMappings: true, cardSpacing: Spacing);
            _projectInfo.ProjectManagerClosed = () => { ReloadFrames(); QueueRegisteredPreview(); };
            ProjectInfoHost.Content = _projectInfo;
            InitializeFramePreview();
            _settings = BppSettings.Read(SettingsPath);
            Paper.ItemsSource = new[]
            {
                "A0",
                "A1",
                "A2",
                "A3",
                "A4"
            };
            Orientation.ItemsSource = new[]
            {
                "横向",
                "纵向"
            };
            Property.ItemsSource = new[]
            {
                "工程名称",
                "子项目名称",
                "图纸名称",
                "设计编号",
                "设计阶段",
                "图号",
                "序号",
                "纸张",
                "比例",
                "日期",
                "版本"
            };
            FontName.ItemsSource = FrameCreationService.GetTextStyleNames(document);
            InsertScale.ItemsSource = new[]
            {
                "1:1",
                "1:50",
                "1:75",
                "1:100",
                "1:150",
                "1:200"
            };
            Paper.SelectedItem = Value("Paper", "A1");
            RefreshExtensions();
            Extension.Text = Value("Extension", "无加长");
            Orientation.SelectedItem = Value("Orientation", PaperSizeCatalog.DefaultOrientation(Paper.Text));
            Property.Text = Value("Property", "图纸名称");
            FontName.Text = Value("Font", FontName.Items.Cast<string>().FirstOrDefault() ?? "Standard");
            TextHeight.Text = Value("Height", "3.5");
            WidthFactor.Text = Value("WidthFactor", "1");
            Remark.Text = Value("Remark", "自建图框");
            RegisterAfterCreation.IsChecked = Value("Register", "1") == "1";
            InsertScale.Text = Value("InsertScale", "1:100");
            if (Value("ColorMethod", "ByAci") == "ByColor" && byte.TryParse(Value("ColorR", "255"), out var red) && byte.TryParse(Value("ColorG", "255"), out var green) && byte.TryParse(Value("ColorB", "255"), out var blue))
                _color = AcColor.FromRgb(red, green, blue);
            else if (short.TryParse(Value("ColorIndex", "7"), out var index))
                _color = AcColor.FromColorIndex(Autodesk.AutoCAD.Colors.ColorMethod.ByAci, index);
            ReloadFrames();
            FrameTabs.SelectedIndex = showRegistered ? 0 : 1;
            ColorName.Text = _color.ToString();
            _loading = false;
            RefreshPreview();
            Closed += (sender, args) =>
            {
                try
                {
                    SaveSettings();
                }
                catch (System.IO.IOException error)
                {
                    MessageBox.Show(error.Message, "图框参数保存");
                }
                catch (UnauthorizedAccessException error)
                {
                    MessageBox.Show(error.Message, "图框参数保存");
                }
            };
        }

        private string Value(string key, string fallback) => BppSettings.Value(_settings, key, fallback);
        private void RefreshExtensions() => Extension.ItemsSource = new[]
        {
            "无加长"
        }.Concat(PaperSizeCatalog.GetSupportedExtensions(Paper.Text).Where(value => !string.IsNullOrWhiteSpace(value))).ToList();
        private string ExtensionValue => Extension.Text == "无加长" ? string.Empty : Extension.Text;
        private double[] PaperSize => PaperSizeCatalog.GetSize(Paper.Text, ExtensionValue, Orientation.Text);

        private void Paper_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_loading)
                return;
            RefreshExtensions();
            Extension.Text = "无加长";
            Orientation.SelectedItem = PaperSizeCatalog.DefaultOrientation(Paper.Text);
            RefreshPreview();
        }

        private void Size_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (!_loading)
                Dispatcher.BeginInvoke(new Action(RefreshPreview));
        }

        private void Size_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => RefreshPreview();
        private void RefreshPreview()
        {
            if (IsRegisteredMode)
                return;
            ShowNewFrameGeometry();
            try
            {
                var size = PaperSize;
                PaperPreview.Width = PaperOutline.Width = size[0];
                PaperPreview.Height = PaperOutline.Height = size[1];
                PaperInner.Width = Math.Max(1, size[0] - 35);
                PaperInner.Height = Math.Max(1, size[1] - 20);
                SizeInfo.Text = Paper.Text + (string.IsNullOrWhiteSpace(ExtensionValue) ? string.Empty : "+" + ExtensionValue) + "  " + size[0] + " × " + size[1] + " mm";
            }
            catch (ArgumentException error)
            {
                SizeInfo.Text = error.Message;
            }
        }

        private List<FrameDefinition> _insertionFrames = new List<FrameDefinition>();
        private string _frameListProjectId;

        private void ReloadFrames()
        {
            var selected = Frames.SelectedItem as FrameDefinition;
            var store = new PublishPlanStore();
            var project = store.GetActiveProject();
            _frameListProjectId = ProjectSyncProjectionStore.ProjectId(project);
            _insertionFrames = store.ResolveInsertionFrames(project);
            var source = (FrameSource.SelectedItem as ComboBoxItem)?.Tag as string;
            var choices = new List<ComboBoxItem>
            {
                new ComboBoxItem { Content = "图框来源 · 全部" },
                new ComboBoxItem { Content = "图框来源 · 本项目", Tag = string.Empty }
            };
            choices.AddRange(_insertionFrames.Where(frame => frame.IsCompanyFrame).Select(frame => frame.CompanyName)
                .Distinct().OrderBy(name => name).Select(name => new ComboBoxItem { Content = name, Tag = name }));
            FrameSource.ItemsSource = choices;
            FrameSource.SelectedItem = choices.FirstOrDefault(item => (item.Tag as string) == source) ?? choices[0];
            ShowFrames(selected);
        }

        private void FrameSource_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (Frames != null && FrameSource.SelectedItem != null)
                ShowFrames(Frames.SelectedItem as FrameDefinition);
        }

        private void FrameSearch_Changed(object sender, TextChangedEventArgs e)
        {
            if (!_loading) ShowFrames(Frames.SelectedItem as FrameDefinition);
        }

        private void ShowFrames(FrameDefinition selected)
        {
            var company = (FrameSource.SelectedItem as ComboBoxItem)?.Tag as string;
            var query = FrameSearch.Text.Trim();
            var frames = _insertionFrames.Where(frame => (company == null || (frame.CompanyName ?? string.Empty) == company)
                && (query.Length == 0 || (frame.SelectionName + " " + frame.Note).IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0)).ToList();
            Frames.ItemsSource = frames;
            FrameCount.Text = frames.Count + " 个图框";
            EmptyFrames.Text = _insertionFrames.Count == 0 ? "可从 CAD 拾取图框并登记。" : "没有符合筛选条件的图框。";
            EmptyFrames.Visibility = frames.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var id = selected?.RegistrationId ?? Value("InsertFrameId", string.Empty);
            var block = selected?.BlockName ?? Value("InsertFrameBlock", string.Empty);
            Frames.SelectedItem = frames.FirstOrDefault(frame => !string.IsNullOrWhiteSpace(id) && frame.RegistrationId == id)
                ?? frames.FirstOrDefault(frame => frame.BlockName == block) ?? frames.FirstOrDefault();
        }

        private void Frame_Changed(object sender, SelectionChangedEventArgs e)
        {
            var frame = Frames.SelectedItem as FrameDefinition;
            EditRegistrationButton.IsEnabled = frame != null;
            RangeButton.IsEnabled = frame != null;
            InsertFrameButton.IsEnabled = frame != null;
            if (IsRegisteredMode)
                QueueRegisteredPreview();
        }

        private void FrameTools_Click(object sender, RoutedEventArgs e)
        {
            var button = (Button)sender;
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        }

        private void PickRegistration_Click(object sender, RoutedEventArgs e) =>
            Execute(() => new FrameRegistrationService().PickAndRegister(SourceDocument));

        private void Company_Click(object sender, RoutedEventArgs e)
        {
            if (!(Frames.SelectedItem is FrameDefinition frame) || frame.IsCompanyFrame)
            {
                MessageBox.Show(this, "请选择需要转存的本项目图框。", Title);
                return;
            }
            Execute(() =>
            {
                var dialog = new BppCompanyFrameWindow(frame, new PublishPlanStore().LoadFrames());
                Autodesk.AutoCAD.ApplicationServices.Application.ShowModalWindow(dialog);
            });
        }

        private void SaveLibrary_Click(object sender, RoutedEventArgs e) => Execute(() =>
        {
            var store = new PublishPlanStore();
            store.SaveFrames(store.LoadFrames());
        });

        private void DeleteRegistration_Click(object sender, RoutedEventArgs e)
        {
            if (!(Frames.SelectedItem is FrameDefinition frame))
                return;
            var scope = frame.IsCompanyFrame ? "公司「" + frame.CompanyName + "」的共用登记" : "本项目登记";
            if (MessageBox.Show(this, "删除「" + frame.SelectionName + "」的" + scope + "？",
                "删除图框登记", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            Execute(() =>
            {
                var store = new PublishPlanStore();
                if (frame.IsCompanyFrame)
                {
                    store.DeleteCompanyFrameRegistration(frame);
                    return;
                }
                var frames = store.LoadFrames();
                var saved = frames.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(frame.RegistrationId)
                    ? string.Equals(candidate.RegistrationId, frame.RegistrationId, StringComparison.OrdinalIgnoreCase)
                    : PublishPlanStore.SameFrameVariant(candidate, frame) && candidate.Note == frame.Note);
                if (saved == null) throw new InvalidOperationException("该登记已在其他窗口调整，请刷新后重试。");
                frames.Remove(saved);
                store.SaveFrames(frames);
                if (!FrameTemplateStore.DeleteIfUnused(saved, frames, out var error))
                    throw new InvalidOperationException("登记已删除，模板文件保留：" + error);
            });
        }

        private void OpenTemplateFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var frame = Frames.SelectedItem as FrameDefinition;
                var path = FrameTemplatePaths.ExistingSnapshot(frame);
                var folder = path != null ? System.IO.Path.GetDirectoryName(path)
                    : frame?.IsCompanyFrame == true ? UserDataPaths.CompanyFrameDirectory : UserDataPaths.FrameTemplatesDirectory;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder) { UseShellExecute = true });
            }
            catch (Exception error) { MessageBox.Show(this, error.Message, Title); }
        }

        private void EditRegistration_Click(object sender, RoutedEventArgs e)
        {
            if (!(Frames.SelectedItem is FrameDefinition frame))
                return;
            if (frame.IsCompanyFrame && MessageBox.Show(this,
                "此修改会更新「" + frame.CompanyName + "」的共用图框登记，使用此图框的项目都会读到新设置。继续吗？",
                "修改公司图框登记", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
                return;
            Execute(() => new FrameRegistrationService().EditRegistration(SourceDocument, frame, updateCompany: frame.IsCompanyFrame));
        }

        private double Positive(string text, string name)
        {
            if (!double.TryParse(text, out var value) || double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
                throw new InvalidOperationException("请输入有效的" + name + "。");
            return value;
        }

        private void Execute(Action action)
        {
            try
            {
                SaveSettings();
                RunCad(action, () =>
                {
                    ReloadFrames();
                    RefreshPreview();
                    _refresh?.Invoke();
                });
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, Title);
            }
        }

        private void Border_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var size = PaperSize;
                Execute(() => FrameCreationService.InsertBorder(SourceDocument, size[0], size[1]));
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, Title);
            }
        }

        private void Property_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var height = Positive(TextHeight.Text, "文字高度");
                var width = Positive(WidthFactor.Text, "宽度系数");
                var property = Property.Text;
                var font = FontName.Text;
                var color = _color;
                Execute(() => FrameCreationService.InsertCenteredProperty(SourceDocument, property, font, height, width, color));
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, Title);
            }
        }

        private void Create_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var size = PaperSize;
                var height = Positive(TextHeight.Text, "文字高度");
                var font = FontName.Text;
                var remark = Remark.Text;
                var register = RegisterAfterCreation.IsChecked == true;
                Execute(() =>
                {
                    var name = FrameCreationService.CreateFrameBlockFromSelection(SourceDocument, string.Empty, size[0], size[1], font, height, remark, out var error, out var paper, out var extension, out var orientation, out var id);
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        if (!string.IsNullOrWhiteSpace(error))
                            throw new InvalidOperationException(error);
                        return;
                    }

                    if (register && !new FrameRegistrationService().RegisterCreated(SourceDocument, id, remark, out var registrationError))
                        throw new InvalidOperationException(registrationError);
                    CaptureNewFrame(new[] { id });
                });
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, Title);
            }
        }

        private void Insert_Click(object sender, RoutedEventArgs e)
        {
            if (!(Frames.SelectedItem is FrameDefinition frame))
                return;
            try
            {
                var titleProjectId = ProjectSyncProjectionStore.ProjectId(new PublishPlanStore().GetActiveProject());
                if (titleProjectId != _frameListProjectId)
                {
                    ReloadFrames();
                    throw new InvalidOperationException("当前工程已切换，请重新选择登记图框。");
                }
                var text = InsertScale.Text.Trim().Replace('：', ':').Split(':').Last();
                if (!int.TryParse(text, out var scale) || scale <= 0)
                    throw new InvalidOperationException("请输入有效插入比例。");
                IReadOnlyList<FrameTitleAttribute> ReadAttributes()
                {
                    using (SourceDocument.LockDocument())
                        return FrameTemplateStore.ReadTitleAttributes(SourceDocument, frame);
                }
                IReadOnlyList<FrameTitleAttribute> attributes;
                try { attributes = ReadAttributes(); }
                catch (Exception error) when (FrameTemplatePaths.ExistingSnapshot(frame) == null)
                {
                    if (frame.IsCompanyFrame)
                    {
                        var dialog = new BppMissingCompanyFrameWindow(frame, error.Message);
                        if (BppDialog.Show(dialog, this) != true)
                        {
                            if (dialog.Deleted)
                            {
                                ReloadFrames();
                                _refresh?.Invoke();
                            }
                            return;
                        }
                    }
                    else
                    {
                        if (MessageBox.Show(this, error.Message + "\n\n选择含原图框的 DWG 补齐模板？", "补齐图框模板", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                            return;
                        var chooser = new Microsoft.Win32.OpenFileDialog
                        {
                            Title = "选择包含“" + frame.BlockName + "”的图纸",
                            Filter = "CAD 图纸|*.dwg"
                        };
                        if (chooser.ShowDialog(this) != true)
                            return;
                        if (!FrameTemplateStore.TryRecover(frame, new[] { chooser.FileName }, out var templateError))
                            throw new InvalidOperationException(templateError);
                    }
                    attributes = ReadAttributes();
                }

                if (ProjectSyncProjectionStore.ProjectId(new PublishPlanStore().GetActiveProject()) != _frameListProjectId)
                {
                    ReloadFrames();
                    throw new InvalidOperationException("当前工程已切换，请重新选择登记图框。");
                }
                _projectInfo.SetFrame(frame, Value("InsertScope." + _frameListProjectId, ""),
                    reload: true, recoveredAttributes: attributes);
                var title = _projectInfo.Capture();
                Execute(() =>
                {
                    if (!FrameCreationService.InsertRegisteredFrame(SourceDocument, frame, scale, title)) return;
                    try { _projectInfo.RememberScope(); }
                    catch (Exception error) { SourceDocument.Editor.WriteMessage("\n图框已插入，插框设置未保存：" + error.Message); }
                });
            }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, Title);
            }
        }

        private void Range_Click(object sender, RoutedEventArgs e)
        {
            if (Frames.SelectedItem is FrameDefinition frame && FrameLayoutRangeService.ConfirmCompanyRangeUpdate(frame, this))
                Execute(() => FrameLayoutRangeService.PromptAndSaveRange(SourceDocument, frame, confirmCompanyUpdate: false));
        }

        private void Color_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Autodesk.AutoCAD.Windows.ColorDialog
            {
                Color = _color
            };
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                _color = dialog.Color;
                ColorName.Text = _color.ToString();
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
        private void SaveSettings()
        {
            var frame = Frames.SelectedItem as FrameDefinition;
            _settings["Paper"] = Paper.Text;
            _settings["Extension"] = Extension.Text;
            _settings["Orientation"] = Orientation.Text;
            _settings["Property"] = Property.Text;
            _settings["Font"] = FontName.Text;
            _settings["Height"] = TextHeight.Text;
            _settings["WidthFactor"] = WidthFactor.Text;
            _settings["Remark"] = Remark.Text;
            _settings["Register"] = RegisterAfterCreation.IsChecked == true ? "1" : "0";
            _settings["InsertScale"] = InsertScale.Text;
            _settings["InsertFrameId"] = frame?.RegistrationId ?? string.Empty;
            _settings["InsertFrameBlock"] = frame?.BlockName ?? string.Empty;
            _settings["ColorMethod"] = _color.ColorMethod.ToString();
            _settings["ColorIndex"] = _color.ColorIndex.ToString();
            _settings["ColorR"] = _color.Red.ToString();
            _settings["ColorG"] = _color.Green.ToString();
            _settings["ColorB"] = _color.Blue.ToString();
            BppSettings.Save(SettingsPath, _settings);
        }
    }
}
