using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace BatchPdfPublisher.Services
{
    /// <summary>All persistent user data owned by Wanluo Architecture Tools.</summary>
    public static class UserDataPaths
    {
        public const string PortableRootEnvironmentVariable = "WANLUO_ARCHITECTURE_TOOLS_ROOT";
        public const string UserDataRootEnvironmentVariable = "WANLUO_USER_DATA_ROOT";
        private static readonly object MigrationLock = new object();
        private static bool _migrationChecked;
        private static string _checkedFrameRoot;
        public static string PluginDirectory { get { return FindPluginDirectory(); } }
        public static string RootDirectory
        {
            get
            {
                // An explicit per-process root keeps CAD integration tests separate from real projects.
                var isolatedRoot = Environment.GetEnvironmentVariable(UserDataRootEnvironmentVariable);
                if (!string.IsNullOrWhiteSpace(isolatedRoot)) return Ensure(Path.GetFullPath(isolatedRoot));
                var root = Ensure(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "WanluoArchitectureTools",
                    "用户配置文件"));
                MigratePortableUserData(root);
                return root;
            }
        }
        public static string SettingsDirectory { get { return Ensure(Path.Combine(RootDirectory, "通用设置")); } }
        public static string ProjectsDirectory { get { return Ensure(Path.Combine(RootDirectory, "项目配置")); } }
        public static string LogsDirectory { get { return Ensure(Path.Combine(RootDirectory, "Logs")); } }
        public static string TemporaryDirectory { get { return Ensure(Path.Combine(RootDirectory, "Temp")); } }
        public static string OutputDirectory { get { return Ensure(Path.Combine(RootDirectory, "输出文件")); } }
        public static string FrameTemplatesDirectory => Ensure(Path.Combine(FrameStorageRoot(), "图框模板"));
        public static string CompanyFrameDirectory => Ensure(Path.Combine(FrameStorageRoot(), "公司图框库"));

        public static string SettingsFile(string fileName, params string[] legacyFileNames)
        {
            var target = Path.Combine(SettingsDirectory, fileName);
            if (!File.Exists(target))
            {
                var candidates = new System.Collections.Generic.List<string>();
                candidates.Add(Path.Combine(RootDirectory, "Settings", fileName));
                candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WanluoArchitectureTools", "Settings", fileName));
                if (legacyFileNames != null) foreach (var legacyName in legacyFileNames)
                {
                    if (string.IsNullOrWhiteSpace(legacyName)) continue;
                    if (!Path.IsPathRooted(legacyName)) candidates.Add(Path.Combine(RootDirectory, "Settings", legacyName));
                    candidates.Add(Path.IsPathRooted(legacyName)
                        ? legacyName
                        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), legacyName));
                }
                foreach (var legacy in candidates) try { if (File.Exists(legacy)) { File.Copy(legacy, target, false); break; } } catch { }
            }
            return target;
        }

        public static string RelativeToRoot(string absolutePath)
        {
            var root = RootDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(absolutePath);
            var portable = Path.Combine(PluginDirectory, "用户配置文件") + Path.DirectorySeparatorChar;
            if (full.StartsWith(portable, StringComparison.OrdinalIgnoreCase) &&
                IsFrameStoragePath(full.Substring(portable.Length)))
                return full.Substring(portable.Length);
            return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full.Substring(root.Length) : full;
        }

        public static string ResolveFromRoot(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            if (Path.IsPathRooted(path))
            {
                var legacy = RootDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                var full = Path.GetFullPath(path);
                if (full.StartsWith(legacy, StringComparison.OrdinalIgnoreCase))
                {
                    var relative = full.Substring(legacy.Length);
                    if (IsFrameStoragePath(relative)) return Path.Combine(FrameStorageRoot(), relative);
                }
                return path;
            }
            return Path.Combine(IsFrameStoragePath(path) ? FrameStorageRoot() : RootDirectory, path);
        }

        private static bool IsFrameStoragePath(string path)
        {
            var first = path.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, 2)[0];
            return string.Equals(first, "图框模板", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(first, "公司图框库", StringComparison.OrdinalIgnoreCase);
        }

        private static string FrameStorageRoot()
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(UserDataRootEnvironmentVariable)))
                return RootDirectory;
            return EnsureFrameStorageMigrated(RootDirectory, Path.Combine(PluginDirectory, "用户配置文件"));
        }

        private static string EnsureFrameStorageMigrated(string legacy, string portable)
        {
            if (PathsEqual(legacy, portable)) return portable;

            lock (MigrationLock)
            {
                if (PathsEqual(_checkedFrameRoot ?? legacy, portable)) return portable;
                var marker = Path.Combine(portable, ".frame-storage-v1");
                if (!File.Exists(marker))
                {
                    string key;
                    using (var sha = SHA256.Create())
                        key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(portable.ToUpperInvariant()))).Replace("-", "");
                    using (var gate = new Mutex(false, "WanLuoFrameStorage-" + key))
                    {
                        try
                        {
                            if (!gate.WaitOne(TimeSpan.FromSeconds(30))) throw new IOException("图框模板正在迁移，请稍后重试。");
                        }
                        catch (AbandonedMutexException) { }
                        try
                        {
                            if (!File.Exists(marker))
                            {
                                foreach (var name in new[] { "图框模板", "公司图框库" })
                                    CopyFrameStorage(Path.Combine(legacy, name), Path.Combine(portable, name));
                                File.WriteAllText(Path.Combine(Ensure(portable), Path.GetFileName(marker)), "1");
                            }
                        }
                        finally { gate.ReleaseMutex(); }
                    }
                }
                _checkedFrameRoot = portable;
                return portable;
            }
        }

        private static void CopyFrameStorage(string source, string target)
        {
            if (!Directory.Exists(source)) return;
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                if (Path.GetFileName(file).Equals(".write.lock", StringComparison.OrdinalIgnoreCase)) continue;
                var destination = Path.Combine(target, file.Substring(source.Length + 1));
                if (File.Exists(destination)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { File.Copy(file, temporary); File.Move(temporary, destination); }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
        }

        private static string FindPluginDirectory()
        {
            var configured = Environment.GetEnvironmentVariable(PortableRootEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured)) return Path.GetFullPath(configured);
            var location = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            var current = new DirectoryInfo(string.IsNullOrWhiteSpace(location) ? AppDomain.CurrentDomain.BaseDirectory : location);
            for (var level = 0; current != null && level < 6; level++, current = current.Parent)
            {
                var marker = Path.Combine(current.FullName, "portable-root.txt");
                try { if (File.Exists(marker)) { var portable = File.ReadAllText(marker).Trim(); if (Directory.Exists(portable)) return Path.GetFullPath(portable); } } catch { }
                if (File.Exists(Path.Combine(current.FullName, "万落建筑工具启动器.exe")) || (Directory.Exists(Path.Combine(current.FullName, "CadApi")) && Directory.Exists(Path.Combine(current.FullName, "Resources")))) return current.FullName;
            }
            return Path.GetFullPath(string.IsNullOrWhiteSpace(location) ? AppDomain.CurrentDomain.BaseDirectory : location);
        }

        private static void MigratePortableUserData(string targetRoot)
        {
            lock (MigrationLock)
            {
                if (_migrationChecked) return;
                _migrationChecked = true;
                var sourceRoot = Path.Combine(PluginDirectory, "用户配置文件");
                if (PathsEqual(sourceRoot, targetRoot) || !Directory.Exists(sourceRoot)) return;
                MergeDirectory(sourceRoot, targetRoot, new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "运行文件", "Logs", "Temp", "图框模板", "公司图框库", ".frame-storage-v1"
                });
            }
        }

        private static void MergeDirectory(string sourceRoot, string targetRoot, ISet<string> excludedTopLevelNames)
        {
            foreach (var sourceFile in Directory.GetFiles(sourceRoot, "*", SearchOption.AllDirectories))
            {
                var relative = sourceFile.Substring(sourceRoot.TrimEnd(Path.DirectorySeparatorChar).Length).TrimStart(Path.DirectorySeparatorChar);
                var topLevel = relative.Split(Path.DirectorySeparatorChar)[0];
                if (excludedTopLevelNames.Contains(topLevel)) continue;
                var targetFile = Path.Combine(targetRoot, relative);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(targetFile));
                    if (!File.Exists(targetFile)) File.Copy(sourceFile, targetFile, false);
                }
                catch { }
            }
        }

        private static bool PathsEqual(string left, string right)
        {
            return string.Equals(Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }

        private static string Ensure(string path)
        {
            Directory.CreateDirectory(path);
            return path;
        }
    }
}
