using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BatchPdfPublisher.Services
{
    internal static class ExternalCadEmbeddedThumbnail
    {
        private const int MaximumBytes = 512 * 1024;
        private static readonly byte[] PreviewStart = { 0x1F, 0x25, 0x6D, 0x07, 0xD4, 0x36, 0x28, 0x28,
            0x9D, 0x57, 0xCA, 0x3F, 0x9D, 0x44, 0x10, 0x2B };

        // DWG file header and Picture section are documented in the ODA format reference.
        // The preview is optional. Only handle a bounded uncompressed bitmap here.
        internal static BitmapSource Read(string path)
        {
            try
            {
                using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var input = new BinaryReader(stream))
                {
                    var version = Encoding.ASCII.GetString(input.ReadBytes(6));
                    if (!version.StartsWith("AC10", StringComparison.Ordinal) || !int.TryParse(version.Substring(4), out var release)
                        || release < 12 || release > 32) return null;
                    stream.Position = 13;
                    var section = input.ReadUInt32();
                    if (section < 17 || section + 21L > stream.Length) return null;
                    stream.Position = section;
                    if (!input.ReadBytes(16).SequenceEqual(PreviewStart)) return null;
                    var length = input.ReadUInt32();
                    var entries = input.ReadByte();
                    var limit = section + 20L + length;
                    if (entries > 32 || stream.Position + entries * 9L > limit || limit > stream.Length) return null;
                    for (var index = 0; index < entries; index++)
                    {
                        var kind = input.ReadByte();
                        var address = input.ReadUInt32();
                        var count = input.ReadUInt32();
                        if (kind != 2 || count < 40 || count > MaximumBytes || address < stream.Position + (entries - index - 1) * 9L
                            || address + (long)count > limit) continue;
                        stream.Position = address;
                        return DecodeDib(input.ReadBytes((int)count));
                    }
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException
                || error is NotSupportedException || error is InvalidOperationException || error is System.Runtime.InteropServices.COMException) { }
            return null;
        }

        private static BitmapSource DecodeDib(byte[] dib)
        {
            if (dib.Length < 40 || BitConverter.ToInt32(dib, 0) != 40 || BitConverter.ToInt32(dib, 16) != 0) return null;
            var width = BitConverter.ToInt32(dib, 4);
            var height = (long)BitConverter.ToInt32(dib, 8);
            var bits = BitConverter.ToUInt16(dib, 14);
            if (width < 10 || width > 1024 || Math.Abs(height) < 10 || Math.Abs(height) > 1024
                || BitConverter.ToUInt16(dib, 12) != 1 || (bits != 1 && bits != 4 && bits != 8 && bits != 24 && bits != 32)) return null;
            var colors = BitConverter.ToUInt32(dib, 32);
            var maxColors = bits <= 8 ? 1 << bits : 0;
            if (colors > maxColors) return null;
            var pixelOffset = 40 + 4 * (colors == 0 ? maxColors : (int)colors);
            var stride = (width * bits + 31) / 32 * 4;
            if (pixelOffset + stride * Math.Abs(height) > dib.Length) return null;
            using (var bmp = new MemoryStream())
            using (var output = new BinaryWriter(bmp))
            {
                output.Write((ushort)0x4D42);
                output.Write(dib.Length + 14);
                output.Write(0);
                output.Write(pixelOffset + 14);
                output.Write(dib);
                output.Flush();
                bmp.Position = 0;
                var source = BitmapFrame.Create(bmp, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                return ForDarkCanvas(source);
            }
        }

        private static BitmapSource ForDarkCanvas(BitmapSource source)
        {
            var bitmap = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var width = bitmap.PixelWidth;
            var height = bitmap.PixelHeight;
            var stride = width * 4;
            var pixels = new byte[stride * height];
            bitmap.CopyPixels(pixels, stride, 0);
            int ColorAt(int index) => pixels[index] | (pixels[index + 1] << 8) | (pixels[index + 2] << 16);
            var corners = new[] { 0, stride - 4, pixels.Length - stride, pixels.Length - 4 };
            var background = corners.Select(ColorAt).GroupBy(color => color).OrderByDescending(group => group.Count()).First();
            var hasBackground = background.Count() >= 3;
            var content = 0;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var color = ColorAt(i);
                if (hasBackground && color == background.Key) { pixels[i + 3] = 0; continue; }
                if (pixels[i + 3] == 0) continue;
                if (pixels[i] < 40 && pixels[i + 1] < 40 && pixels[i + 2] < 40)
                    pixels[i] = pixels[i + 1] = pixels[i + 2] = 204;
                content++;
            }
            if (content < 5) return null;
            var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            result.Freeze();
            return result;
        }
    }
}
