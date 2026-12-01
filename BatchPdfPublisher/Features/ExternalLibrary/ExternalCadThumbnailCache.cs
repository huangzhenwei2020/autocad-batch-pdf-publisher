using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;

namespace BatchPdfPublisher.Services
{
    internal sealed class ExternalCadThumbnailCache
    {
        private const int MaximumFiles = 240;
        private const long MaximumEntrySize = 2 * 1024 * 1024;

        internal BitmapSource Image;
        internal string Badge, Hint;

        internal static string GetPath(ExternalCadAsset asset, string host)
        {
            var key = string.Join("\n", asset.Path.ToUpperInvariant(), asset.Size.ToString(CultureInfo.InvariantCulture),
                asset.LastWriteUtc.Ticks.ToString(CultureInfo.InvariantCulture), host, "browse-2");
            using (var hash = SHA256.Create())
            {
                var name = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-", "");
                try { return Path.Combine(UserDataPaths.TemporaryDirectory, "external-cad-cards-v1", name + ".wlthumb"); }
                catch (Exception error) when (IsCacheError(error)) { return null; }
            }
        }

        internal static ExternalCadThumbnailCache Read(string path)
        {
            if (path == null || !File.Exists(path)) return null;
            try
            {
                using (var file = File.OpenRead(path))
                using (var reader = new BinaryReader(file, Encoding.UTF8))
                {
                    if (file.Length > MaximumEntrySize) return null;
                    var badge = reader.ReadString();
                    var hint = reader.ReadString();
                    using (var pixels = new MemoryStream())
                    {
                        file.CopyTo(pixels);
                        pixels.Position = 0;
                        var image = BitmapFrame.Create(pixels, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                        if (image.PixelWidth != 560 || image.PixelHeight != 348) return null;
                        image.Freeze();
                        return new ExternalCadThumbnailCache { Image = image, Badge = badge.Length == 0 ? null : badge, Hint = hint.Length == 0 ? null : hint };
                    }
                }
            }
            catch (Exception error) when (IsCacheError(error)) { return null; }
        }

        internal void Save(string path)
        {
            if (path == null) return;
            var folder = Path.GetDirectoryName(path);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(folder);
                using (var file = File.Open(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(file, Encoding.UTF8))
                {
                    writer.Write(Badge ?? "");
                    writer.Write(Hint ?? "");
                    writer.Flush();
                    // The PNG codec needs a stream starting at position zero.
                    using (var pixels = new MemoryStream())
                    {
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(Image));
                        encoder.Save(pixels);
                        if (pixels.Length + file.Length > MaximumEntrySize) return;
                        pixels.Position = 0;
                        pixels.CopyTo(file);
                    }
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                var files = new DirectoryInfo(folder).GetFiles("*.wlthumb");
                if (files.Length > MaximumFiles)
                    foreach (var file in files.OrderByDescending(item => item.LastWriteTimeUtc).Skip(MaximumFiles)) file.Delete();
            }
            catch (Exception error) when (IsCacheError(error)) { }
            finally { try { File.Delete(temporary); } catch (Exception error) when (IsCacheError(error)) { } }
        }

        private static bool IsCacheError(Exception error) => error is IOException || error is UnauthorizedAccessException
            || error is FormatException || error is ArgumentException || error is NotSupportedException || error is InvalidOperationException
            || error is System.Runtime.InteropServices.COMException;
    }
}
