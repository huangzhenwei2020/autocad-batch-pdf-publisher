using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BatchPdfPublisher.Services;

namespace BatchPdfPublisher.Views
{
    internal sealed partial class ExternalCadLibraryWindow
    {
        private readonly ExternalCadLibraryPreferences _preferences;
        private readonly Dictionary<string, string> _titleEdits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private string _displayedTitle;
        private bool _restoreGallery;
        private Border _cardDrop;
        private bool _cardDropAfter;

        private void HookGalleryPreferences(ExternalCadLibraryForm form)
        {
            var saved = _preferences.Gallery;
            if (saved != null)
            {
                RestoreSize(_window, saved);
                if (saved.FolderWidth >= form.LeftColumn.MinWidth && saved.FolderWidth <= 570)
                    form.LeftColumn.Width = new GridLength(saved.FolderWidth);
                if (saved.Zoom > 0) ChangeCardZoom(saved.Zoom);
                if (TryScale(saved.Scale, out _)) _scale.Text = saved.Scale;
                _title.IsChecked = saved.Title;
                _number.IsChecked = saved.Number;
                _search.Text = saved.Search ?? "";
                _restoreGallery = true;
            }
            if (!string.IsNullOrWhiteSpace(_preferences.SingleNumber)) _numberValue.Text = _preferences.SingleNumber;
            _window.Closing += (sender, args) =>
            {
                RememberCurrentTitle();
                var state = new ExternalCadLibraryPreferences.GalleryState
                {
                    Folder = (SelectedFolder?.Tag as Folder)?.FullPath,
                    Selected = _selected?.Path,
                    Page = _page,
                    Scroll = _cardScroll.VerticalOffset,
                    Zoom = _cardZoom,
                    FolderWidth = form.LeftColumn.ActualWidth,
                    Search = _search.Text,
                    Title = _title.IsChecked == true,
                    Number = _number.IsChecked == true,
                    Scale = TryScale(_scale.Text, out _) ? _scale.Text.Trim() : saved?.Scale ?? "1:25"
                };
                _insertion.Snapshot(state);
                SaveSize(_window, state);
                SavePreferences(preferences =>
                {
                    preferences.Gallery = state;
                    var number = _numberValue.Text.Trim();
                    if (number.Length > 0 && number.Length <= 12) preferences.SingleNumber = number;
                    foreach (var pair in _titleEdits)
                    {
                        if (pair.Value == null) preferences.Titles.Remove(pair.Key);
                        else preferences.Titles[pair.Key] = pair.Value;
                    }
                });
            };
        }

        private void RestoreGalleryPage(Folder folder)
        {
            var saved = _preferences.Gallery;
            var restore = _restoreGallery && Same(saved?.Folder, folder.FullPath);
            _restoreGallery = false;
            if (restore) _page = saved.Page;
            DisplayPage();
            if (!restore) return;
            Select(_assets.FirstOrDefault(asset => Same(asset.Path, saved.Selected)));
            var version = _folderVersion;
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!_closed && version == _folderVersion) _cardScroll.ScrollToVerticalOffset(saved.Scroll);
            }));
        }

        private string AssetTitle(ExternalCadAsset asset)
        {
            if (asset == null) return "";
            if (_titleEdits.TryGetValue(asset.Path, out var edit)) return edit ?? asset.Name;
            return _preferences.Titles.TryGetValue(asset.Path, out var saved) && !string.IsNullOrWhiteSpace(saved) ? saved : asset.Name;
        }

        private void RememberCurrentTitle()
        {
            if (_selected == null || _titleValue.Text == _displayedTitle) return;
            var title = _titleValue.Text.Trim();
            if (title.Length > 80) return;
            _titleEdits[_selected.Path] = title.Length == 0 || title == _selected.Name ? null : title;
            _displayedTitle = _titleValue.Text;
        }

        private void RemapTitleEdit(string source, string target)
        {
            if (!_titleEdits.TryGetValue(source, out var edit)) return;
            _titleEdits.Remove(source);
            if (target != null) _titleEdits[target] = edit;
        }

        private void SavePreferences(Action<ExternalCadLibraryPreferences> apply)
        {
            try { _preferences.Update(apply); }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                _status.Text = "未能保存图库设置：" + error.Message;
            }
        }

        internal static void RestoreSize(Window window, ExternalCadLibraryPreferences.InsertState saved)
        {
            if (saved.Width > 0 && saved.Width < 20000) window.Width = Math.Max(window.MinWidth, saved.Width);
            if (saved.Height > 0 && saved.Height < 20000) window.Height = Math.Max(window.MinHeight, saved.Height);
            if (saved.Maximized) window.WindowState = WindowState.Maximized;
        }

        internal static void SaveSize(Window window, ExternalCadLibraryPreferences.InsertState state)
        {
            var bounds = window.RestoreBounds;
            state.Width = bounds.IsEmpty ? window.Width : bounds.Width;
            state.Height = bounds.IsEmpty ? window.Height : bounds.Height;
            state.Maximized = window.WindowState == WindowState.Maximized;
        }

        private void HookCardOrder()
        {
            _cards.AllowDrop = true;
            _cards.DragOver += (sender, args) =>
            {
                var source = args.Data.GetData(typeof(ExternalCadAsset)) as ExternalCadAsset;
                var target = HitCard(args.OriginalSource);
                var allowed = source != null && target?.Tag is ExternalCadAsset asset && source != asset
                    && !_movingAsset && _assets.Contains(source) && _assets.Contains(asset);
                MarkCardDrop(allowed ? target : null, allowed && args.GetPosition(target).X >= target.ActualWidth / 2);
                args.Effects = allowed ? DragDropEffects.Move : DragDropEffects.None;
                args.Handled = true;
                if (source == null) return;
                var y = args.GetPosition(_cardScroll).Y;
                if (y < 24) _cardScroll.LineUp();
                else if (y > _cardScroll.ActualHeight - 24) _cardScroll.LineDown();
            };
            _cards.DragLeave += (sender, args) => MarkCardDrop(null, false);
            _cards.Drop += (sender, args) =>
            {
                MarkCardDrop(null, false);
                args.Handled = true;
                if (_movingAsset || !(SelectedFolder?.Tag is Folder folder)
                    || !(args.Data.GetData(typeof(ExternalCadAsset)) is ExternalCadAsset source)
                    || !(HitCard(args.OriginalSource) is Border target) || !(target.Tag is ExternalCadAsset anchor)) return;
                var offset = _cardScroll.VerticalOffset;
                if (ExternalCadLibraryPreferences.MoveRelative(_assets, source, anchor, args.GetPosition(target).X >= target.ActualWidth / 2) < 0)
                    return;
                SavePreferences(state => state.FolderOrders[folder.FullPath] = _assets.Select(asset => asset.Path).ToList());
                DisplayPage();
                _cardScroll.ScrollToVerticalOffset(offset);
            };
            foreach (var entry in new[] { (Button: _previous, Step: -1), (Button: _next, Step: 1) })
                FollowDragPage(entry.Button, data => data.GetData(typeof(ExternalCadAsset)) is ExternalCadAsset source && _assets.Contains(source),
                    () => { _page += entry.Step; DisplayPage(); });
        }

        private static Border HitCard(object origin)
        {
            for (var node = origin as Visual; node != null; node = VisualTreeHelper.GetParent(node) as Visual)
                if (node is Border border && border.Tag is ExternalCadAsset) return border;
            return null;
        }

        private void MarkCardDrop(Border card, bool after)
        {
            if (card == _cardDrop && after == _cardDropAfter) return;
            if (_cardDrop != null)
            {
                _cardDrop.BorderThickness = new Thickness(1);
                _cardDrop.BorderBrush = Brush(_cardDrop.Tag == _selected ? "#1397FF" : "#2D4558");
            }
            _cardDrop = card;
            _cardDropAfter = after;
            if (card == null) return;
            card.BorderBrush = Brush("#51C6FF");
            card.BorderThickness = after ? new Thickness(1, 1, 4, 1) : new Thickness(4, 1, 1, 1);
        }

        internal static void FollowDragPage(Button button, Func<IDataObject, bool> accepts, Action nextPage)
        {
            button.AllowDrop = true;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(550) };
            timer.Tick += (sender, args) =>
            {
                if (button.IsEnabled) nextPage();
                if (!button.IsEnabled) timer.Stop();
            };
            button.DragOver += (sender, args) =>
            {
                var accepted = button.IsEnabled && accepts(args.Data);
                if (accepted && !timer.IsEnabled) timer.Start();
                if (!accepted) timer.Stop();
                args.Effects = DragDropEffects.None;
                args.Handled = true;
            };
            button.DragLeave += (sender, args) => timer.Stop();
            button.Drop += (sender, args) => timer.Stop();
            button.Unloaded += (sender, args) => timer.Stop();
        }
    }
}
