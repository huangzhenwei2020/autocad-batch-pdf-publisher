using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace BatchPdfPublisher.Services
{
    internal static class DrawingPackageService
    {
        internal static void Create(IReadOnlyList<string> paths, string destination, bool replaceExisting)
        {
            if (paths.Count == 0)
                throw new ArgumentException("请先勾选要打包的 DWG。", nameof(paths));
            if (!string.Equals(Path.GetExtension(destination), ".zip", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("请选择扩展名为 .zip 的输出文件。", nameof(destination));

            var sourceNames = paths.Select(Path.GetFileName).ToArray();
            var reservedNames = new HashSet<string>(sourceNames, StringComparer.OrdinalIgnoreCase);
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            destination = Path.GetFullPath(destination);
            var temporaryPath = Path.Combine(Path.GetDirectoryName(destination), $".bpp-{Guid.NewGuid():N}.tmp");

            try
            {
                using (var archiveStream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create))
                {
                    for (int index = 0; index < paths.Count; index++)
                    {
                        var entryName = GetEntryName(sourceNames[index], reservedNames, usedNames);
                        CopyDrawing(archive, paths[index], entryName);
                    }
                }

                if (replaceExisting)
                    File.Replace(temporaryPath, destination, null);
                else
                    File.Move(temporaryPath, destination);
            }
            finally
            {
                try { File.Delete(temporaryPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        private static string GetEntryName(string sourceName, HashSet<string> reservedNames, HashSet<string> usedNames)
        {
            if (usedNames.Add(sourceName))
                return sourceName;

            var baseName = Path.GetFileNameWithoutExtension(sourceName);
            var extension = Path.GetExtension(sourceName);
            for (int number = 2; ; number++)
            {
                var name = baseName + " (" + number.ToString(CultureInfo.InvariantCulture) + ")" + extension;
                if (!reservedNames.Contains(name) && usedNames.Add(name))
                    return name;
            }
        }

        private static void CopyDrawing(ZipArchive archive, string path, string entryName)
        {
            try
            {
                using (var input = File.OpenRead(path))
                using (var output = archive.CreateEntry(entryName, CompressionLevel.Fastest).Open())
                    input.CopyTo(output);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                throw new IOException($"打包图纸时出错：{path}\n{exception.Message}", exception);
            }
        }
    }
}
