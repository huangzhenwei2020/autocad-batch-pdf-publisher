using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace BatchPdfPublisher.Services
{
    [DataContract]
    internal sealed class ExternalCadLibraryPreferences
    {
        private string _path;

        [DataMember] internal GalleryState Gallery;
        [DataMember] internal BatchState Batch;
        [DataMember] internal Dictionary<string, List<string>> FolderOrders;
        [DataMember] internal Dictionary<string, string> Titles;

        [DataContract]
        internal class InsertState
        {
            [DataMember] internal string Layer;
            [DataMember] internal bool Group;
            [DataMember] internal bool Title;
            [DataMember] internal bool Number;
            [DataMember] internal string Scale;
            [DataMember] internal double Width, Height;
            [DataMember] internal bool Maximized;
        }

        [DataContract]
        internal sealed class GalleryState : InsertState
        {
            [DataMember] internal double Zoom, FolderWidth, Scroll;
            [DataMember] internal int Page;
            [DataMember] internal string Search, Folder, Selected;
        }

        [DataContract]
        internal sealed class BatchState : InsertState
        {
            [DataMember] internal bool Include, Paginate;
            [DataMember] internal int Source;
            [DataMember] internal string Frame, Gap, Inset, Start;
            [DataMember] internal List<string> Order;
        }

        [DataMember] internal string SingleNumber;

        internal static ExternalCadLibraryPreferences Open(string path = null) =>
            Read(path ?? Path.Combine(UserDataPaths.RootDirectory, "external-cad-library-preferences.json"));

        private static ExternalCadLibraryPreferences Read(string path)
        {
            ExternalCadLibraryPreferences settings = null;
            try
            {
                using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                    settings = (ExternalCadLibraryPreferences)new DataContractJsonSerializer(typeof(ExternalCadLibraryPreferences)).ReadObject(stream);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                error is SerializationException || error is System.Xml.XmlException) { }
            settings = settings ?? new ExternalCadLibraryPreferences();
            settings._path = path;
            settings.FolderOrders = Copy(settings.FolderOrders);
            settings.Titles = Copy(settings.Titles);
            return settings;
        }

        private static Dictionary<string, T> Copy<T>(Dictionary<string, T> values)
        {
            var result = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
            if (values != null)
                foreach (var pair in values) result[pair.Key] = pair.Value;
            return result;
        }

        internal void Update(Action<ExternalCadLibraryPreferences> change)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            using (File.Open(_path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                var latest = Read(_path);
                change(latest);
                var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = File.Create(temporary))
                        new DataContractJsonSerializer(typeof(ExternalCadLibraryPreferences)).WriteObject(stream, latest);
                    if (File.Exists(_path)) File.Replace(temporary, _path, null);
                    else File.Move(temporary, _path);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
                Gallery = latest.Gallery;
                Batch = latest.Batch;
                FolderOrders = latest.FolderOrders;
                Titles = latest.Titles;
                SingleNumber = latest.SingleNumber;
            }
        }

        internal static List<T> ApplyOrder<T>(IEnumerable<T> items, IReadOnlyList<string> order, Func<T, string> path)
        {
            if (order == null || order.Count == 0) return items.ToList();
            var ranks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < order.Count; i++)
                if (!string.IsNullOrEmpty(order[i]) && !ranks.ContainsKey(order[i])) ranks.Add(order[i], i);
            return items.OrderBy(item => ranks.TryGetValue(path(item), out var rank) ? rank : int.MaxValue).ToList();
        }

        internal static int MoveRelative<T>(IList<T> items, T moving, T target, bool after)
        {
            var from = items.IndexOf(moving);
            var anchor = items.IndexOf(target);
            if (from < 0 || anchor < 0 || from == anchor) return -1;
            var to = anchor + (after ? 1 : 0) - (from < anchor ? 1 : 0);
            if (from == to) return -1;
            items.RemoveAt(from);
            items.Insert(to, moving);
            return to;
        }

        internal void ForgetDrawing(string source) => RenameDrawing(source, null);

        internal void RenameDrawing(string source, string destination)
        {
            var folder = Path.GetDirectoryName(source);
            var staysInFolder = destination != null && Equal(folder, Path.GetDirectoryName(destination));
            if (FolderOrders.TryGetValue(folder, out var order) && order != null)
                FolderOrders[folder] = Remap(order, value => Equal(value, source) ? (staysInFolder ? destination : null) : value);
            if (Batch?.Order != null) Batch.Order = Remap(Batch.Order, value => Equal(value, source) ? destination : value);
            if (Gallery != null && Equal(Gallery.Selected, source)) Gallery.Selected = destination;
            if (Titles.TryGetValue(source, out var title))
            {
                Titles.Remove(source);
                if (destination != null) Titles[destination] = title;
            }
        }

        internal void RenameFolder(string source, string destination)
        {
            string Rebase(string path) => path == null || !ExternalCadFolders.Contains(source, path) ? path
                : Path.Combine(destination, ExternalCadFolders.Relative(source, path));
            foreach (var pair in FolderOrders.Where(pair => ExternalCadFolders.Contains(source, pair.Key)).ToList())
            {
                FolderOrders.Remove(pair.Key);
                FolderOrders[Rebase(pair.Key)] = Remap(pair.Value, Rebase);
            }
            foreach (var pair in Titles.Where(pair => ExternalCadFolders.Contains(source, pair.Key)).ToList())
            {
                Titles.Remove(pair.Key);
                Titles[Rebase(pair.Key)] = pair.Value;
            }
            if (Batch?.Order != null) Batch.Order = Remap(Batch.Order, Rebase);
            if (Gallery != null)
            {
                Gallery.Folder = Rebase(Gallery.Folder);
                Gallery.Selected = Rebase(Gallery.Selected);
            }
        }

        private static List<string> Remap(IEnumerable<string> paths, Func<string, string> map) =>
            (paths ?? Enumerable.Empty<string>()).Select(map).Where(path => !string.IsNullOrEmpty(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        private static bool Equal(string left, string right) => StringComparer.OrdinalIgnoreCase.Equals(left, right);
    }
}
