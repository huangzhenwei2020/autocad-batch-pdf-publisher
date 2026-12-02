using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Microsoft.Win32;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using OpenFileDialog = System.Windows.Forms.OpenFileDialog;

namespace BatchPdfPublisherLauncher
{
    internal static class Program
    {
        private const string PluginAssemblyName = "BatchPdfPublisher.dll";
        private const string PdfDependencyName = "PdfSharp.dll";
        private const string PdfPreviewDependencyName = "pdfium.dll";
        private const string ArrowLibraryName = "WanLuoArrowSymbols.dwg";
        private static readonly string ArrowLibraryRelativePath = Path.Combine("Resources", "Blocks", ArrowLibraryName);
        private static readonly string PlotterResourceDirectory = Path.Combine("Resources", "Plotters");
        private const string PlotterConfigName = "BatchPdfPublisher.pc3";
        private const string PlotterMediaName = "BatchPdfPublisher.pmp";
        private const string LastPlatformFileName = "BatchPdfPublisher.last-platform.txt";
        private const string ArchitecturePayloadResourceName = "WanluoArchitectureTools.CadArchSpecEditor.bundle.zip";
        private const string StairPayloadR24ResourceName = "WanluoArchitectureTools.StairDetail.R24.zip";
        private const string StairPayloadR25ResourceName = "WanluoArchitectureTools.StairDetail.R25.zip";
        private static readonly string PackageRoot = Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory);
        private static readonly string UserDataRoot = ResolveUserDataRoot();
        private static readonly string LaunchLogPath = Path.Combine(EnsureDirectory(Path.Combine(UserDataRoot, "Logs")), "launcher.log");
        private static readonly string LoadReceiptPath = Path.Combine(EnsureDirectory(Path.Combine(UserDataRoot, "Temp")), "WanluoArchitectureTools.loaded.log");
        private static readonly Stopwatch StartupWatch = Stopwatch.StartNew();
        internal static long StartupMilliseconds { get { return StartupWatch.ElapsedMilliseconds; } }
        [STAThread]
        private static void Main(string[] args)
        {
            try
            {
                AdaptiveForm.InitializeDpiAwareness();
                Environment.SetEnvironmentVariable("WANLUO_ARCHITECTURE_TOOLS_ROOT", PackageRoot, EnvironmentVariableTarget.Process);
                Environment.SetEnvironmentVariable("WANLUO_ARCHITECTURE_TOOLS_USER_DATA_ROOT", UserDataRoot, EnvironmentVariableTarget.Process);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Log("启动器开始运行");
                if (args != null && args.Any(argument => string.Equals(argument, "--cloud-sync-agent", StringComparison.OrdinalIgnoreCase)))
                {
                    using (var mutex = new Mutex(true, @"Local\WanluoArchitectureTools.CloudSyncAgent", out var ownsMutex))
                    {
                        if (!ownsMutex) return;
                        Application.Run(new CloudSyncAgentContext());
                    }
                    return;
                }
                var entrySmoke = args == null ? -1 : Array.IndexOf(args, "--entry-smoke");
                if (entrySmoke >= 0)
                {
                    if (entrySmoke + 1 >= args.Length) throw new ArgumentException("入口自测需要输出目录。");
                    LauncherEntryWindow.Smoke(args[entrySmoke + 1]);
                    return;
                }
                if (args != null && args.Contains("--project-files"))
                {
                    using (var manager = new ProjectManagerForm()) manager.ShowDialog();
                    return;
                }
                EnsureCloudSyncAgentRunning();
                var projectIndex = args == null ? -1 : Array.IndexOf(args, "--project");
                if (projectIndex >= 0 && projectIndex + 1 < args.Length)
                {
                    var store = new BatchPdfPublisher.Services.PublishPlanStore();
                    var projectFolder = Path.GetFullPath(args[projectIndex + 1]).TrimEnd('\\');
                    var project = store.LoadProjects(false).FirstOrDefault(item => string.Equals(Path.GetFullPath(store.GetProjectFolder(item)).TrimEnd('\\'), projectFolder, StringComparison.OrdinalIgnoreCase));
                    if (project != null) store.SetActiveProject(project.Name);
                }
                var directCad = args != null && args.Contains("--cad");
                var directStandalone = args != null && args.Contains("--standalone");
                if (!directCad && !directStandalone)
                {
                    var entry = new LauncherEntryWindow();
                    if (entry.ShowDialog() != true) return;
                    directStandalone = entry.Mode == LauncherEntryMode.Standalone;
                }
                if (directStandalone)
                {
                    var store = new BatchPdfPublisher.Services.PublishPlanStore();
                    var project = store.GetActiveProject();
                    Process.Start(StandaloneLaunch.Create(PackageRoot, store.GetProjectFolder(project)));
                    Log("独立工作台已启动");
                    return;
                }
                var launcherDirectory = AppDomain.CurrentDomain.BaseDirectory;
                var lastPlatform = LoadLastPlatform();
                // Cached platform discovery is cheaper than starting the thread pool on a
                // cold .NET Framework process. Complete it first, then build one final frame.
                var platforms = FindPlatforms();
                LauncherOptions options;
                using (var picker = new PlatformPicker(platforms, lastPlatform, false))
                {
                    Log("环境检测和完整界面准备完成（" + StartupMilliseconds + " ms）");
                    picker.BeginBackgroundDiscovery(null, HasRunningCad);
                    Log("启动窗口构造完成（" + StartupMilliseconds + " ms）");
                    if (picker.ShowDialog() != DialogResult.OK) return;
                    if (picker.UninstallRequested)
                    {
                        UninstallPlugin();
                        MessageBox.Show("“万落建筑工具”及永久自动加载配置已卸载。工程文件和 CAD 图纸不会删除。", "卸载完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    if (picker.Options.Platform == null) throw new FileNotFoundException("未找到可用的 AutoCAD 安装。请先安装 AutoCAD，或检查安装权限。");
                    options = picker.Options;
                }
                var payload = ResolvePluginPayload(launcherDirectory, options.Platform.Release);
                var sourcePlotterConfig = ResolveResourceFile(launcherDirectory, PlotterResourceDirectory, PlotterConfigName);
                var sourcePlotterMedia = ResolveResourceFile(launcherDirectory, PlotterResourceDirectory, PlotterMediaName);
                if (!File.Exists(sourcePlotterConfig) || !File.Exists(sourcePlotterMedia))
                    throw new FileNotFoundException("发布包的 Resources\\Plotters 中缺少 BatchPdfPublisher.pc3/pmp 毫米纸张库，请使用完整发布包。");

                File.WriteAllText(LastPlatformPath(), options.Platform.Id);
                InstallPlotterProfiles(sourcePlotterConfig, sourcePlotterMedia);
                // A previous standalone BPP/spec installation may still be configured
                // for LoadOnStartup. Loading the same commands again from the suite
                // path creates two assembly instances and can terminate AutoCAD/T20
                // in native UI code. Always remove legacy/unified autoload bundles
                // first; permanent installation recreates one clean unified bundle.
                RemoveAutoLoadBundles();
                var pluginAssembly = InstallPlugin(payload, options.InstallPermanently);
                var paddleOcrWorker = InstallPaddleOcr(launcherDirectory, options.InstallPermanently);
                if (!string.IsNullOrWhiteSpace(paddleOcrWorker))
                    Environment.SetEnvironmentVariable("WANLUO_LINEVISION_PADDLE_WORKER", paddleOcrWorker, EnvironmentVariableTarget.Process);
                var architectureAssembly = InstallArchitectureAssistant(launcherDirectory, payload.Band, options.InstallPermanently);
                var stairAssembly = InstallStairDetail(launcherDirectory, payload.Band, options.InstallPermanently);
                PrepareStairHatchPatterns(stairAssembly);
                ValidateInstalledComponents(payload.Band, pluginAssembly, architectureAssembly, stairAssembly);
                if (options.InstallPermanently) InstallAutoLoadBundle(pluginAssembly, payload.PdfDependencyPath, payload.Band, architectureAssembly, stairAssembly);
                Log((options.InstallPermanently ? "已部署插件: " : "便携加载插件: ") + pluginAssembly);
                if (!string.IsNullOrWhiteSpace(architectureAssembly)) Log((options.InstallPermanently ? "已部署建筑说明助手: " : "便携加载建筑说明助手: ") + architectureAssembly);
                if (!string.IsNullOrWhiteSpace(stairAssembly)) Log((options.InstallPermanently ? "已部署一键楼梯大样: " : "便携加载一键楼梯大样: ") + stairAssembly);
                if (!string.IsNullOrWhiteSpace(paddleOcrWorker)) Log((options.InstallPermanently ? "已部署 PaddleOCR 增强组件: " : "便携使用 PaddleOCR 增强组件: ") + paddleOcrWorker);
                var assemblies = new[] { pluginAssembly, architectureAssembly, stairAssembly }.Where(x => !string.IsNullOrWhiteSpace(x)).ToArray();
                if (options.LoadIntoRunningCad)
                {
                    if (!TrySendLoad(options.Platform.ProgId, assemblies))
                        throw new InvalidOperationException("没有连接到已启动的 CAD。请确认目标 CAD 已完全打开，或取消“加载到已启动 CAD”后重新运行启动器。");
                }
                else StartPlatform(options.Platform, options.InstallPermanently ? new string[0] : assemblies);
            }
            catch (Exception exception)
            {
                Log("启动失败: " + exception);
                var smokeIndex = args == null ? -1 : Array.IndexOf(args, "--entry-smoke");
                if (smokeIndex >= 0 && smokeIndex + 1 < args.Length)
                {
                    Directory.CreateDirectory(args[smokeIndex + 1]);
                    File.WriteAllText(Path.Combine(args[smokeIndex + 1], "launcher-failure.txt"), exception.ToString());
                    Environment.ExitCode = 1;
                    return;
                }
                MessageBox.Show(exception.Message, "万落建筑工具启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void EnsureCloudSyncAgentRunning()
        {
            try
            {
                var executable = Assembly.GetExecutingAssembly().Location;
                Process.Start(new ProcessStartInfo
                {
                    FileName = executable,
                    Arguments = "--cloud-sync-agent",
                    WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                });
            }
            catch (Exception exception)
            {
                Log("后台云同步启动失败: " + exception.Message);
            }
        }

        private static List<PlatformOption> FindAutoCadPlatforms()
        {
            var result = new List<PlatformOption>();
            foreach (var version in FindAutoCadInstallations())
                result.Add(new PlatformOption(version.DisplayName, "acad-" + version.Release, version.Executable, "/nologo /p \"<<Unnamed Profile>>\"", version.WorkingDirectory, version.ProgId, "无天正", version.DisplayName, version.Release));
            return result;
        }

        private static List<PlatformOption> FindPlatforms()
        {
            var cached = ReadPlatformCache();
            if (cached.Count > 0) return cached;
            var result = CompletePlatformDiscovery(FindAutoCadPlatforms());
            WritePlatformCache(result);
            return result;
        }

        private static List<PlatformOption> ReadPlatformCache()
        {
            var result = new List<PlatformOption>();
            try
            {
                var path = Path.Combine(UserDataRoot, "Settings", "launcher-platforms.cache");
                if (!File.Exists(path) || DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromDays(7)) return result;
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    var parts = line.Split('\t');
                    if (parts.Length != 9) continue;
                    var values = parts.Select(x => Encoding.UTF8.GetString(Convert.FromBase64String(x))).ToArray();
                    if (!File.Exists(values[2])) { result.Clear(); return result; }
                    result.Add(new PlatformOption(values[0], values[1], values[2], values[3], values[4], values[5], values[6], values[7], values[8]));
                }
            }
            catch { result.Clear(); }
            return result;
        }

        private static void WritePlatformCache(IList<PlatformOption> platforms)
        {
            if (platforms == null || platforms.Count == 0) return;
            try
            {
                var directory = EnsureDirectory(Path.Combine(UserDataRoot, "Settings"));
                var lines = platforms.Select(x => string.Join("\t", new[]
                {
                    x.DisplayName, x.Id, x.Executable, x.Arguments, x.WorkingDirectory,
                    x.ProgId, x.TianzhengName, x.CadName, x.Release
                }.Select(value => Convert.ToBase64String(Encoding.UTF8.GetBytes(value ?? string.Empty)))));
                File.WriteAllLines(Path.Combine(directory, "launcher-platforms.cache"), lines, Encoding.UTF8);
            }
            catch { }
        }

        private static List<PlatformOption> CompletePlatformDiscovery(IList<PlatformOption> cadPlatforms)
        {
            var result = new List<PlatformOption>(cadPlatforms ?? new PlatformOption[0]);
            // The machine may have T20 as the default AutoCAD profile. Force
            // the unnamed vanilla profile so launching plain AutoCAD cannot
            // pull the T20 ARX/LSP startup chain into the session.
            foreach (var tz in FindTianzhengInstallations())
                foreach (var cad in cadPlatforms)
                    result.Add(new PlatformOption(tz.Name + " + " + cad.CadName, tz.Id + "-" + cad.Id, tz.Executable, "", Path.GetDirectoryName(tz.Executable), cad.ProgId, tz.Name, cad.CadName, cad.Release));
            return result;
        }

        private static List<AcadInstallation> FindAutoCadInstallations()
        {
            var result = new List<AcadInstallation>();
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var root = baseKey.OpenSubKey("SOFTWARE\\Autodesk\\AutoCAD"))
                    {
                        if (root == null) continue;
                        foreach (var release in root.GetSubKeyNames().Where(x => x.StartsWith("R", StringComparison.OrdinalIgnoreCase)))
                        using (var releaseKey = root.OpenSubKey(release))
                        {
                            if (!IsSupportedRelease(release)) continue;
                            if (releaseKey == null) continue;
                            foreach (var product in releaseKey.GetSubKeyNames())
                            using (var productKey = releaseKey.OpenSubKey(product))
                            using (var install = productKey?.OpenSubKey("Install"))
                            {
                                var dir = ReadAcadInstallDirectory(productKey, install);
                                var exe = string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, "acad.exe");
                                if (!File.Exists(exe)) continue;
                                var progId = "AutoCAD.Application." + release.Substring(1);
                                var display = ReadCadDisplayName(productKey, install, release);
                                if (!result.Any(x => string.Equals(x.Executable, exe, StringComparison.OrdinalIgnoreCase)))
                                    result.Add(new AcadInstallation(display, release.Substring(1), exe, dir, progId));
                            }
                        }
                    }
                }
                catch { }
            }
            return result.OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static bool IsSupportedRelease(string release)
        {
            Version version;
            return Version.TryParse((release ?? string.Empty).TrimStart('R', 'r'), out version)
                && (version.Major == 24 || version.Major == 25);
        }

        private static string ReadCadDisplayName(RegistryKey productKey, RegistryKey install, string release)
        {
            var name = ReadRegistryString(productKey, "ProductName", "ProductNameGlob", "ProductNameForDisplay")
                ?? ReadRegistryString(install, "ProductName", "ProductNameForDisplay");
            var yearMatch = Regex.Match((name ?? string.Empty) + " " + release, @"(?:20)(2[0-9])");
            if (yearMatch.Success) return "AutoCAD " + yearMatch.Value;
            var releaseNumber = release.StartsWith("R", StringComparison.OrdinalIgnoreCase) ? release.Substring(1) : release;
            var knownYears = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["24.0"] = 2021, ["24.1"] = 2022, ["24.2"] = 2023, ["24.3"] = 2024,
                ["25.0"] = 2025, ["25.1"] = 2026
            };
            if (knownYears.TryGetValue(releaseNumber, out var year)) return "AutoCAD " + year;
            return string.IsNullOrWhiteSpace(name) ? "AutoCAD" : name.Trim();
        }

        private static string ReadAcadInstallDirectory(RegistryKey productKey, RegistryKey install)
        {
            // Different AutoCAD/Tianzheng installers store the directory on
            // either the localized product key or the nested Install key.
            var value = ReadRegistryString(install, "INSTALLDIR", "InstallLocation", "Location", "AcadLocation")
                ?? ReadRegistryString(productKey, "INSTALLDIR", "InstallLocation", "AcadLocation", "Location");
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static string ReadRegistryString(RegistryKey key, params string[] names)
        {
            if (key == null) return null;
            foreach (var name in names)
            {
                var value = key.GetValue(name) as string;
                if (!string.IsNullOrWhiteSpace(value)) return value;
            }
            return null;
        }

        private static PluginPayload ResolvePluginPayload(string launcherDirectory, string release)
        {
            var band = GetApiBand(release);
            var bandDirectory = Path.Combine(launcherDirectory, "CadApi", band);
            var assembly = Path.Combine(bandDirectory, PluginAssemblyName);
            // CAD locks a loaded managed assembly until the process exits. During
            // development/update, allow a freshly compiled side-by-side payload
            // to take precedence without trying to overwrite that locked file.
            var sideBySideAssembly = Directory.Exists(bandDirectory)
                ? Directory.GetFiles(bandDirectory, "BatchPdfPublisher*.dll")
                    .Where(x => !string.Equals(Path.GetFileName(x), PluginAssemblyName, StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault()
                : null;
            if (!string.IsNullOrWhiteSpace(sideBySideAssembly) && (!File.Exists(assembly)
                || File.GetLastWriteTimeUtc(sideBySideAssembly) > File.GetLastWriteTimeUtc(assembly)))
                assembly = sideBySideAssembly;
            var dependency = Path.Combine(bandDirectory, PdfDependencyName);
            var previewDependency = Path.Combine(bandDirectory, PdfPreviewDependencyName);
            var arrowLibrary = ResolveResourceFile(launcherDirectory, Path.Combine("Resources", "Blocks"), ArrowLibraryName);
            if (string.Equals(band, "R24", StringComparison.OrdinalIgnoreCase) && !File.Exists(assembly))
            {
                assembly = Path.Combine(launcherDirectory, PluginAssemblyName);
                dependency = Path.Combine(launcherDirectory, PdfDependencyName);
                previewDependency = Path.Combine(launcherDirectory, PdfPreviewDependencyName);
            }
            if (!File.Exists(assembly) || !File.Exists(dependency) || !File.Exists(previewDependency) || !File.Exists(arrowLibrary))
                throw new FileNotFoundException(
                    "已识别 " + FormatRelease(release) + "，但发布包中缺少对应的 " + band + " 插件组件。\r\n\r\n"
                    + "预期目录：" + bandDirectory + "\r\n"
                    + "请使用包含 AutoCAD 2021–2026 分代 DLL 的完整发布包。");
            return new PluginPayload(band, assembly, dependency, previewDependency, arrowLibrary);
        }

        private static string ResolveResourceFile(string launcherDirectory, string resourceDirectory, string fileName)
        {
            var organized = Path.Combine(launcherDirectory, resourceDirectory, fileName);
            if (File.Exists(organized)) return organized;
            // Compatibility with packages created before resources were grouped.
            return Path.Combine(launcherDirectory, fileName);
        }

        private static string GetApiBand(string release)
        {
            if (!Version.TryParse((release ?? string.Empty).TrimStart('R', 'r'), out var version))
                throw new InvalidOperationException("无法识别 AutoCAD 内部版本号：" + release);
            if (version.Major == 24) return "R24";
            if (version.Major == 25) return "R25";
            throw new NotSupportedException("当前启动器只支持 AutoCAD 2021–2026，检测到内部版本：" + release);
        }

        private static string FormatRelease(string release)
        {
            var display = ReadCadDisplayName(null, null, "R" + (release ?? string.Empty).TrimStart('R', 'r'));
            return display + "（R" + (release ?? string.Empty).TrimStart('R', 'r') + "）";
        }

        private static List<TianzhengInstallation> FindTianzhengInstallations()
        {
            var cached = ReadTianzhengCache();
            if (cached.Count > 0) return cached;
            var result = new List<TianzhengInstallation>();
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var drive in DriveInfo.GetDrives().Where(x => x.DriveType == DriveType.Fixed && x.IsReady))
            {
                roots.Add(Path.Combine(drive.RootDirectory.FullName, "Tangent"));
                roots.Add(Path.Combine(drive.RootDirectory.FullName, "Program Files", "Tangent"));
                roots.Add(Path.Combine(drive.RootDirectory.FullName, "Program Files (x86)", "Tangent"));
            }
            foreach (var root in FindTianzhengUninstallLocations()) roots.Add(root);
            foreach (var root in roots)
            {
                ScanTianzhengDirectory(result, root, root);
            }
            // Installed Tianzheng products publish their real launcher in the
            // Start Menu. Reading shortcuts also covers custom drives and
            // T20-Elec/T20-Water/T20-Hvac/T20-Struct product folders.
            var shortcutRoots = new[] { Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), Environment.GetFolderPath(Environment.SpecialFolder.StartMenu) };
            foreach (var root in shortcutRoots)
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (var link in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                    {
                        // Resolving a shortcut creates a WScript COM object. Most Start Menu
                        // links are unrelated, so filter their paths before paying that cost.
                        if (!Regex.IsMatch(link, "天正|T20|T30|Tangent", RegexOptions.IgnoreCase)) continue;
                        var target = ResolveShortcut(link);
                        if (!string.IsNullOrWhiteSpace(target) && File.Exists(target)) AddTianzheng(result, target, link);
                    }
                }
                catch { }
            }
            WriteTianzhengCache(result);
            return result;
        }

        private static List<TianzhengInstallation> ReadTianzhengCache()
        {
            var result = new List<TianzhengInstallation>();
            try
            {
                var path = Path.Combine(UserDataRoot, "Settings", "tianzheng-installations.cache");
                if (!File.Exists(path) || DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromDays(7)) return result;
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    var parts = line.Split('\t');
                    if (parts.Length != 3) continue;
                    var name = Encoding.UTF8.GetString(Convert.FromBase64String(parts[0]));
                    var id = Encoding.UTF8.GetString(Convert.FromBase64String(parts[1]));
                    var executable = Encoding.UTF8.GetString(Convert.FromBase64String(parts[2]));
                    if (File.Exists(executable)) result.Add(new TianzhengInstallation(name, id, executable));
                }
            }
            catch { result.Clear(); }
            return result;
        }

        private static void WriteTianzhengCache(IList<TianzhengInstallation> installations)
        {
            if (installations == null || installations.Count == 0) return;
            try
            {
                var directory = EnsureDirectory(Path.Combine(UserDataRoot, "Settings"));
                var lines = installations.Select(x => string.Join("\t",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(x.Name ?? string.Empty)),
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(x.Id ?? string.Empty)),
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(x.Executable ?? string.Empty))));
                File.WriteAllLines(Path.Combine(directory, "tianzheng-installations.cache"), lines, Encoding.UTF8);
            }
            catch { }
        }

        private static IEnumerable<string> FindTianzhengUninstallLocations()
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(hive, view))
                    using (var uninstall = baseKey.OpenSubKey("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall"))
                    {
                        if (uninstall == null) continue;
                        foreach (var name in uninstall.GetSubKeyNames())
                        using (var product = uninstall.OpenSubKey(name))
                        {
                            var displayName = ReadRegistryString(product, "DisplayName") ?? string.Empty;
                            var publisher = ReadRegistryString(product, "Publisher") ?? string.Empty;
                            if (!Regex.IsMatch(displayName + " " + publisher, "天正|T20|T30|Tangent", RegexOptions.IgnoreCase)) continue;
                            var location = ReadRegistryString(product, "InstallLocation", "InstallPath", "Path");
                            if (!string.IsNullOrWhiteSpace(location)) result.Add(location.Trim().Trim('"'));
                            var icon = ReadRegistryString(product, "DisplayIcon");
                            if (!string.IsNullOrWhiteSpace(icon))
                            {
                                var executable = icon.Trim().Trim('"').Split(',')[0].Trim().Trim('"');
                                if (File.Exists(executable)) result.Add(Path.GetDirectoryName(executable));
                            }
                        }
                    }
                }
                catch { }
            }
            return result;
        }

        private static void ScanTianzhengDirectory(List<TianzhengInstallation> result, string root, string hint)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;
            try
            {
                foreach (var file in Directory.EnumerateFiles(root, "*.exe", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
                    if (!(name.Contains("tgstart") || name.Contains("t20start") || name.Contains("t30start") || name.Contains("telec") || name.Contains("tmelec") || name.Contains("tarch"))) continue;
                    var version = FileVersionInfo.GetVersionInfo(file);
                    AddTianzheng(result, file, hint + " " + version.ProductName + " " + version.FileDescription);
                }
            }
            catch { }
        }

        internal static TianzhengInstallation CreateTianzhengInstallation(string executable)
        {
            var result = new List<TianzhengInstallation>();
            var version = FileVersionInfo.GetVersionInfo(executable);
            AddTianzheng(result, executable, executable + " " + version.ProductName + " " + version.FileDescription);
            if (result.Count == 0 && Path.GetFileNameWithoutExtension(executable).IndexOf("start", StringComparison.OrdinalIgnoreCase) >= 0)
                result.Add(new TianzhengInstallation("天正 建筑", "manual-" + GetFileHash(executable).Substring(0, 8), executable));
            return result.FirstOrDefault();
        }

        private static void AddTianzheng(List<TianzhengInstallation> result, string executable, string hint)
        {
            if (!string.Equals(Path.GetExtension(executable), ".exe", StringComparison.OrdinalIgnoreCase)) return;
            var fullName = (executable + " " + hint).ToLowerInvariant();
            if (!(fullName.Contains("t20") || fullName.Contains("t30") || fullName.Contains("tangent") || fullName.Contains("天正"))) return;
            var product = fullName.Contains("elec") || fullName.Contains("电气") ? "天正电气" :
                fullName.Contains("water") || fullName.Contains("给排水") ? "天正给排水" :
                fullName.Contains("hvac") || fullName.Contains("暖通") ? "天正暖通" :
                fullName.Contains("struct") || fullName.Contains("结构") ? "天正结构" : "天正建筑";
            var match = Regex.Match(fullName, @"(?:t20|t30)[^v\d]{0,2}v?(\d+)(?:[\._](\d+))?", RegexOptions.IgnoreCase);
            var version = match.Success ? " V" + match.Groups[1].Value + (match.Groups[2].Success ? "." + match.Groups[2].Value : ".0") : "";
            var generation = fullName.Contains("t30") ? "T30" : fullName.Contains("t20") ? "T20" : "天正";
            var display = generation + " " + product + version;
            var id = display + "-" + GetFileHash(executable).Substring(0, 8);
            if (!result.Any(x => string.Equals(x.Executable, executable, StringComparison.OrdinalIgnoreCase))) result.Add(new TianzhengInstallation(display, id, executable));
        }

        private static string ResolveShortcut(string link)
        {
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                var shell = Activator.CreateInstance(shellType);
                var shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { link });
                return shortcut.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, shortcut, null) as string;
            }
            catch { return null; }
        }

        private static string FindAcadInstallDirectory(string release)
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var releaseKey = baseKey.OpenSubKey("SOFTWARE\\Autodesk\\AutoCAD\\R" + release))
                    {
                        if (releaseKey == null) continue;
                        foreach (var product in releaseKey.GetSubKeyNames())
                        using (var productKey = releaseKey.OpenSubKey(product))
                        using (var install = productKey?.OpenSubKey("Install"))
                        {
                            var value = ReadAcadInstallDirectory(productKey, install);
                            if (!string.IsNullOrWhiteSpace(value) && File.Exists(Path.Combine(value, "acad.exe"))) return value;
                        }
                    }
                }
                catch { }
            }
            return null;
        }

        private static void AddIfExists(List<PlatformOption> platforms, PlatformOption option)
        {
            if (File.Exists(option.Executable)) platforms.Add(option);
        }

        private static void StartPlatform(PlatformOption platform, IList<string> installedAssemblies)
        {
            Log("启动平台: " + platform.DisplayName);
            TryDelete(LoadReceiptPath);
            var loadableAssemblies = installedAssemblies.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var deferred=CadStartupGate.DeferLoad(platform.TianzhengName,loadableAssemblies.Length);
            var previousPids=Process.GetProcessesByName("acad").Select(p=>p.Id).ToArray();
            var arguments=platform.Arguments;
            if(!deferred)
            {
                var startupScript = Path.Combine(EnsureDirectory(Path.Combine(UserDataRoot, "Temp")), "BatchPdfPublisher." + Guid.NewGuid().ToString("N") + ".scr");
                File.WriteAllText(startupScript, CadLoadScriptBuilder.CreateLoadRequest(loadableAssemblies, Path.GetDirectoryName(startupScript), false), Encoding.Default);
                arguments+=" /b \""+startupScript+"\"";
            }
            var sentUtc = DateTime.UtcNow;
            Process.Start(new ProcessStartInfo
            {
                FileName = platform.Executable,
                Arguments = arguments,
                // AutoCAD resolves stand-alone custom PAT files from the process startup
                // directory and caches that lookup. Start in the plugin's portable hatch
                // asset folder; no AutoCAD support folder or registry profile is modified.
                WorkingDirectory = EnsureDirectory(Path.Combine(UserDataRoot, "填充素材")),
                UseShellExecute = true
            });

            if(deferred)
            {
                Log("天正便携加载：不在 /b 启动脚本中 NETLOAD，等待本次目标 CAD 持续空闲后提交一次。");
                LoadAfterPlatformReady(platform,loadableAssemblies,previousPids);
                return;
            }

            if (!WaitForCadProcess(45))
                throw new InvalidOperationException(platform.DisplayName + " 启动后没有检测到 AutoCAD 进程。请确认平台可以单独正常启动。\r\n\r\n插件文件已经安装，进入 CAD 后仍可手工执行 BPPUBLISH。\r\n\r\n如使用天正，请从选择列表中选择“T20 天正建筑”，不要选择普通 AutoCAD 2022。 ");

            if (!WaitForLoadReceipt(60, loadableAssemblies.FirstOrDefault(), 0, sentUtc))
                throw new InvalidOperationException(platform.DisplayName + " 已启动，但插件在 60 秒内没有返回加载成功信息。\r\n\r\n请关闭 CAD 后重试；日志：" + LaunchLogPath);
            Log(loadableAssemblies.Length > 0 ? "插件已通过启动脚本确认加载成功" : "插件已通过统一 Bundle 确认加载成功");
        }

        private static void LoadAfterPlatformReady(PlatformOption platform,string[] assemblies,int[] previousPids)
        {
            var watch=Stopwatch.StartNew();var gate=new CadStartupGate();
            var lastState="等待目标 CAD 注册 COM 服务";
            while(watch.Elapsed<TimeSpan.FromSeconds(120))
            {
                object application=null,document=null,state=null;
                var submitted=false;
                try
                {
                    // Do not fall back to another installed version or an older session.
                    application=Marshal.GetActiveObject(platform.ProgId);
                    var window=application.GetType().InvokeMember("HWND",BindingFlags.GetProperty,null,application,null);
                    uint pid;GetWindowThreadProcessId(new IntPtr(Convert.ToInt64(window)),out pid);
                    if(pid==0||previousPids.Contains((int)pid))throw new InvalidOperationException("目标 COM 仍指向之前的 CAD 窗口");
                    var version=Convert.ToString(application.GetType().InvokeMember("Version",BindingFlags.GetProperty,null,application,null));
                    if(!CadStartupGate.MatchesRelease(version,platform.Release))
                        throw new InvalidOperationException("目标 CAD 版本不匹配："+version);
                    document=application.GetType().InvokeMember("ActiveDocument",BindingFlags.GetProperty,null,application,null);
                    state=application.GetType().InvokeMember("GetAcadState",BindingFlags.InvokeMethod,null,application,null);
                    var quiet=Convert.ToBoolean(state.GetType().InvokeMember("IsQuiescent",BindingFlags.GetProperty,null,state,null))
                        && Convert.ToInt32(document.GetType().InvokeMember("GetVariable",BindingFlags.InvokeMethod,null,document,new object[]{"CMDACTIVE"}))==0
                        && string.IsNullOrEmpty(Convert.ToString(document.GetType().InvokeMember("GetVariable",BindingFlags.InvokeMethod,null,document,new object[]{"CMDNAMES"})));
                    var name=Convert.ToString(document.GetType().InvokeMember("Name",BindingFlags.GetProperty,null,document,null));
                    var fullName=Convert.ToString(document.GetType().InvokeMember("FullName",BindingFlags.GetProperty,null,document,null));
                    quiet=quiet&&!string.IsNullOrWhiteSpace(name);
                    lastState="CAD PID="+pid+"，"+(quiet?"等待持续空闲":"启动或命令尚未结束");
                    if(gate.Observe((int)pid,name+"|"+fullName,quiet,watch.Elapsed))
                    {
                        var since=DateTime.UtcNow;submitted=true;
                        Log("天正目标 CAD 已持续空闲，提交唯一加载请求：PID="+pid+"，版本="+version);
                        SendCommand(document,CadLoadScriptBuilder.CreateLoadRequest(assemblies, Path.Combine(UserDataRoot, "Temp"), true));
                        if(!WaitForLoadReceipt(30,assemblies[0],(int)pid,since))
                            throw new InvalidOperationException("已发送一次空闲加载请求，但目标 CAD 尚未完成 BPPSTARTUP；未重复排队，请检查 CAD 命令历史。");
                        Log("天正插件已通过空闲加载确认成功：PID="+pid);
                        return;
                    }
                }
                catch(Exception ex)
                {
                    if(submitted)throw;
                    lastState=ex.GetBaseException().Message;gate.Observe(0,null,false,watch.Elapsed);
                }
                finally
                {
                    foreach(var value in new[]{state,document,application})
                        if(value!=null&&Marshal.IsComObject(value))try{Marshal.ReleaseComObject(value);}catch{ }
                }
                Thread.Sleep(500);
            }
            throw new InvalidOperationException("天正已启动，但目标 CAD 在 120 秒内未达到稳定空闲状态，未发送加载命令，也未取消你的操作。\r\n"+lastState+"\r\n日志："+LaunchLogPath);
        }

        private static void UninstallPlugin()
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            RemoveAutoLoadBundles();
            var releases = Path.Combine(appData, "BatchPdfPublisher", "releases");
            if (Directory.Exists(releases)) Directory.Delete(releases, true);
            TryDelete(LastPlatformPath());
            var suiteFiles = Path.Combine(appData, "WanluoArchitectureTools");
            var runtimeFiles = Path.Combine(suiteFiles, "用户配置文件", "运行文件");
            if (Directory.Exists(runtimeFiles)) Directory.Delete(runtimeFiles, true);
            var autodeskRoot = Path.Combine(appData, "Autodesk");
            if (Directory.Exists(autodeskRoot))
                foreach (var plotters in EnumerateDirectoriesSafely(autodeskRoot, "Plotters"))
                {
                    TryDelete(Path.Combine(plotters, PlotterConfigName));
                    TryDelete(Path.Combine(plotters, "PMP Files", PlotterMediaName));
                }
        }

        private static void RemoveAutoLoadBundles()
        {
            var pluginRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Autodesk", "ApplicationPlugins");
            foreach (var name in new[] { "WanluoArchitectureTools.bundle", "BatchPdfPublisher.bundle", "CadArchSpecEditor.bundle", "WanLuoArchitecture2022.bundle" })
            {
                var bundle = Path.Combine(pluginRoot, name);
                if (Directory.Exists(bundle)) Directory.Delete(bundle, true);
            }
        }

        private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }

        private static string ResolveUserDataRoot()
        {
            var explicitRoot = Environment.GetEnvironmentVariable("WANLUO_USER_DATA_ROOT");
            if (!string.IsNullOrWhiteSpace(explicitRoot))
            {
                explicitRoot = Path.GetFullPath(explicitRoot);
                Directory.CreateDirectory(explicitRoot);
                return explicitRoot;
            }
            var stableRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "WanluoArchitectureTools",
                "用户配置文件");
            Directory.CreateDirectory(stableRoot);
            MergePortableUserData(Path.Combine(PackageRoot, "用户配置文件"), stableRoot);
            return stableRoot;
        }

        private static void MergePortableUserData(string sourceRoot, string targetRoot)
        {
            if (!Directory.Exists(sourceRoot) || PathsEqual(sourceRoot, targetRoot)) return;
            foreach (var sourceFile in Directory.GetFiles(sourceRoot, "*", SearchOption.AllDirectories))
            {
                var relative = sourceFile.Substring(sourceRoot.TrimEnd(Path.DirectorySeparatorChar).Length).TrimStart(Path.DirectorySeparatorChar);
                var topLevel = relative.Split(Path.DirectorySeparatorChar)[0];
                if (new[] { "运行文件", "Logs", "Temp" }.Contains(topLevel, StringComparer.OrdinalIgnoreCase)) continue;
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

        private static bool WaitForCadProcess(int seconds)
        {
            for (var i = 0; i < seconds; i++)
            {
                if (Process.GetProcessesByName("acad").Length > 0) return true;
                Thread.Sleep(1000);
            }
            return false;
        }

        private static bool HasRunningCad()
        {
            if (HasRunningCadProcess()) return true;
            foreach (var progId in KnownProgIds())
                try { if (Marshal.GetActiveObject(progId) != null) return true; } catch { }
            return false;
        }

        private static bool HasRunningCadProcess()
        {
            try { return Process.GetProcessesByName("acad").Length > 0; }
            catch { return false; }
        }

        private static bool TrySendLoad(string progId, IList<string> installedAssemblies)
        {
            TryDelete(LoadReceiptPath);
            var progIds = new[] { progId }.Concat(KnownProgIds())
                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var submitted = false;
            for (var attempt = 0; attempt < 15; attempt++)
            {
                try
                {
                    object application = null;
                    Exception last = null;
                    foreach (var candidate in progIds)
                    {
                        try { application = Marshal.GetActiveObject(candidate); break; }
                        catch (Exception exception) { last = exception; }
                    }
                    if (application == null) throw last ?? new InvalidOperationException("AutoCAD COM 服务尚未注册");
                    var state = application.GetType().InvokeMember("GetAcadState", BindingFlags.InvokeMethod, null, application, null);
                    if (!Convert.ToBoolean(state.GetType().InvokeMember("IsQuiescent", BindingFlags.GetProperty, null, state, null)))
                        throw new InvalidOperationException("CAD 正在执行命令或等待输入，请先按 Esc 回到空闲命令行。");
                    var document = application.GetType().InvokeMember("ActiveDocument", BindingFlags.GetProperty, null, application, null);
                    var loadableAssemblies = installedAssemblies.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                    var window = application.GetType().InvokeMember("HWND", BindingFlags.GetProperty, null, application, null);
                    uint pid;
                    GetWindowThreadProcessId(new IntPtr(Convert.ToInt64(window)), out pid);
                    if (pid == 0) throw new InvalidOperationException("无法确认目标 CAD 进程，未发送加载命令。");
                    var sentUtc = DateTime.UtcNow;
                    submitted = true;
                    SendCommand(document, CadLoadScriptBuilder.CreateLoadRequest(loadableAssemblies, Path.Combine(UserDataRoot, "Temp"), true));
                    if (!WaitForLoadReceipt(30, loadableAssemblies.FirstOrDefault(), (int)pid, sentUtc))
                        throw new InvalidOperationException("已发送一次加载请求，但目标 CAD 尚未完成 BPPSTARTUP。未重复排队；请检查命令行和启动日志。");
                    Log("已向运行中的 AutoCAD 加载插件并收到成功回执；未自动打开 BPP 面板");
                    return true;
                }
                catch (Exception exception)
                {
                    Log("COM 尝试 " + (attempt + 1) + " 失败: " + exception.Message);
                    if (submitted) throw;
                    Thread.Sleep(1000);
                }
            }
            return false;
        }

        private static IEnumerable<string> KnownProgIds()
        {
            var releases = new[] { "19.1", "20.0", "20.1", "21.0", "22.0", "23.0", "23.1", "24.0", "24.1", "24.2", "24.3", "25.0", "25.1" };
            return releases.Select(x => "AutoCAD.Application." + x);
        }

        private static void SendCommand(object document, string command)
        {
            document.GetType().InvokeMember("SendCommand", BindingFlags.InvokeMethod, null, document, new object[] { command });
        }

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        internal static void Log(string message)
        {
            try { File.AppendAllText(LaunchLogPath, DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff") + " " + message + Environment.NewLine); } catch { }
        }

        private static string LoadLastPlatform()
        {
            var path = LastPlatformPath();
            return File.Exists(path) ? File.ReadAllText(path).Trim() : string.Empty;
        }

        private static string LastPlatformPath()
        {
            var target = Path.Combine(EnsureDirectory(Path.Combine(UserDataRoot, "Settings")), "last-platform.txt");
            var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), LastPlatformFileName);
            try { if (!File.Exists(target) && File.Exists(legacy)) File.Copy(legacy, target, false); } catch { }
            return target;
        }

        private static string EnsureDirectory(string path) { Directory.CreateDirectory(path); return path; }

        private static void InstallPlotterProfiles(string sourcePlotterConfig, string sourcePlotterMedia)
        {
            var autodeskRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Autodesk");
            if (!Directory.Exists(autodeskRoot)) throw new DirectoryNotFoundException("未找到 AutoCAD 用户配置目录。");
            var plotterDirectories = EnumerateDirectoriesSafely(autodeskRoot, "Plotters")
                .Where(path => path.IndexOf("AutoCAD ", StringComparison.OrdinalIgnoreCase) >= 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (plotterDirectories.Count == 0) throw new DirectoryNotFoundException("未找到 AutoCAD Plotters 目录，请先启动一次 CAD。");

            foreach (var plotterDirectory in plotterDirectories)
            {
                var pmpDirectory = Path.Combine(plotterDirectory, "PMP Files");
                Directory.CreateDirectory(pmpDirectory);
                var targetPc3 = Path.Combine(plotterDirectory, PlotterConfigName);
                var targetPmp = Path.Combine(pmpDirectory, PlotterMediaName);
                // 纸张库文件可能带只读属性（手工复制过来、用户自己设过、或从只读来源
                // 复制时被继承）。只读会让 File.Copy 覆盖和 File.WriteAllBytes 抛
                // UnauthorizedAccessException，整个启动器都起不来，所以部署前先清掉。
                ClearReadOnly(targetPc3);
                ClearReadOnly(targetPmp);
                File.Copy(sourcePlotterConfig, targetPc3, true);
                File.Copy(sourcePlotterMedia, targetPmp, true);
                BindPmp(targetPc3, targetPmp);
                BindPmpSelfPath(targetPmp);
                Log("已部署毫米纸张库: " + plotterDirectory);
            }
        }

        // 清掉只读属性。文件不存在、本来可写、或确实无权修改时都不抛异常：
        // 前两种情况无需处理，最后一种留给后续写入抛出带着路径的原始错误。
        private static void ClearReadOnly(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReadOnly) == 0) return;
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                Log("已清除纸张库文件的只读属性: " + path);
            }
            catch (Exception exception)
            {
                Log("清除只读属性失败，继续尝试部署: " + path + "；" + exception.Message);
            }
        }

        private static IEnumerable<string> EnumerateDirectoriesSafely(string root, string wantedName)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                string[] children;
                try { children = Directory.GetDirectories(directory); }
                catch (UnauthorizedAccessException exception)
                {
                    Log("跳过无权访问的 Autodesk 配置目录: " + directory + "；" + exception.Message);
                    continue;
                }
                catch (IOException exception)
                {
                    Log("跳过无法读取的 Autodesk 配置目录: " + directory + "；" + exception.Message);
                    continue;
                }
                foreach (var child in children)
                {
                    FileAttributes attributes;
                    try { attributes = File.GetAttributes(child); }
                    catch (UnauthorizedAccessException) { continue; }
                    catch (IOException) { continue; }
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (string.Equals(Path.GetFileName(child), wantedName, StringComparison.OrdinalIgnoreCase))
                        yield return child;
                    pending.Push(child);
                }
            }
        }

        private static void BindPmpSelfPath(string pmpPath)
        {
            RewriteCompressedPlotterFile(pmpPath, text =>
            {
                var rewritten = Regex.Replace(text, "user_defined_model_pathname=\\\"[^\\r\\n]*", "user_defined_model_pathname=\"" + pmpPath);
                if (rewritten.IndexOf("user_defined_model_pathname=\"" + pmpPath, StringComparison.OrdinalIgnoreCase) < 0)
                    throw new InvalidDataException("写入 BatchPdfPublisher.pmp 自身路径失败。");
                return rewritten;
            });
        }

        private static void BindPmp(string pc3Path, string pmpPath)
        {
            RewriteCompressedPlotterFile(pc3Path, text =>
            {
                // AutoCAD's PC3/PMP text grammar uses an opening quote and the
                // end of the line as the value terminator. A closing quote is
                // treated as part of the filename (for example "file.pmp\"").
                var rewritten = Regex.Replace(text, "user_defined_model_pathname=\\\"[^\\r\\n]*", "user_defined_model_pathname=\"" + pmpPath);
                var expectedBinding = "user_defined_model_pathname=\"" + pmpPath;
                if (rewritten.IndexOf(expectedBinding, StringComparison.OrdinalIgnoreCase) < 0)
                    throw new InvalidDataException("写入 BatchPdfPublisher.pc3 的 PMP 路径时产生了非法转义语法。");
                return rewritten;
            });
        }

        private static void RewriteCompressedPlotterFile(string path, Func<string, string> rewrite)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 64 || Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 60)).IndexOf("PIAFILEVERSION_2.0,PC3VER1,compress", StringComparison.Ordinal) < 0)
                throw new InvalidDataException(Path.GetFileName(path) + " 不是可识别的 AutoCAD 压缩配置文件。");
            var compressed = new MemoryStream(bytes, 62, bytes.Length - 62, false);
            var decoded = new MemoryStream();
            using (var inflater = new DeflateStream(compressed, CompressionMode.Decompress)) inflater.CopyTo(decoded);
            var raw = decoded.ToArray();
            var encoding = Encoding.GetEncoding(936);
            raw = encoding.GetBytes(rewrite(encoding.GetString(raw)));
            var packed = new MemoryStream();
            packed.WriteByte(0x78); packed.WriteByte(0xDA);
            using (var deflater = new DeflateStream(packed, CompressionMode.Compress, true)) deflater.Write(raw, 0, raw.Length);
            var checksum = Adler32(raw);
            packed.Write(checksum, 0, checksum.Length);
            var prefix = new byte[60]; Array.Copy(bytes, prefix, prefix.Length);
            Array.Copy(BitConverter.GetBytes(raw.Length), 0, prefix, 52, 4);
            Array.Copy(BitConverter.GetBytes((int)packed.Length), 0, prefix, 56, 4);
            using (var output = new MemoryStream())
            {
                output.Write(prefix, 0, prefix.Length);
                var payload = packed.ToArray(); output.Write(payload, 0, payload.Length);
                ClearReadOnly(path);
                File.WriteAllBytes(path, output.ToArray());
            }
        }

        private static byte[] Adler32(byte[] data)
        {
            var a = 1; var b = 0;
            foreach (var value in data) { a = (a + value) % 65521; b = (b + a) % 65521; }
            return new[] { (byte)(b >> 8), (byte)b, (byte)(a >> 8), (byte)a };
        }

        private static string InstallPlugin(PluginPayload payload, bool installPermanently)
        {
            if (!installPermanently) return payload.AssemblyPath;
            var contentsDirectory = Path.Combine(UserDataRoot, "运行文件", "releases", payload.Band);
            Directory.CreateDirectory(contentsDirectory);
            var hash = GetFileHash(payload.AssemblyPath).Substring(0, 12);
            var installedFileName = "BatchPdfPublisher." + hash + ".dll";
            var installedAssembly = Path.Combine(contentsDirectory, installedFileName);
            if (!File.Exists(installedAssembly) || new FileInfo(installedAssembly).Length != new FileInfo(payload.AssemblyPath).Length)
                File.Copy(payload.AssemblyPath, installedAssembly, true);
            File.Copy(payload.PdfDependencyPath, Path.Combine(contentsDirectory, PdfDependencyName), true);
            File.Copy(payload.PdfPreviewDependencyPath, Path.Combine(contentsDirectory, PdfPreviewDependencyName), true);
            var previewLicenses = Path.Combine(Path.GetDirectoryName(payload.PdfPreviewDependencyPath), "licenses", "Pdfium");
            if (Directory.Exists(previewLicenses)) CopyDirectory(previewLicenses, Path.Combine(contentsDirectory, "licenses", "Pdfium"));
            File.WriteAllText(Path.Combine(contentsDirectory, "portable-root.txt"), PackageRoot, Encoding.UTF8);
            var resourceDirectory = Path.Combine(contentsDirectory, "Resources", "Blocks");
            Directory.CreateDirectory(resourceDirectory);
            File.Copy(payload.ArrowLibraryPath, Path.Combine(resourceDirectory, ArrowLibraryName), true);
            var legacyArrowLibrary = Path.Combine(contentsDirectory, ArrowLibraryName);
            if (File.Exists(legacyArrowLibrary)) File.Delete(legacyArrowLibrary);
            return installedAssembly;
        }

        private static string InstallPaddleOcr(string launcherDirectory, bool installPermanently)
        {
            var source = Path.Combine(launcherDirectory, "OcrEngine", "LineVisionPaddleOcrWorker");
            var sourceExecutable = Path.Combine(source, "LineVisionPaddleOcrWorker.exe");
            var sourceManifest = Path.Combine(source, "component-manifest.json");
            if (!File.Exists(sourceExecutable) || !File.Exists(sourceManifest)) return null;
            if (!installPermanently) return sourceExecutable;

            var runtimeRoot = EnsureDirectory(Path.Combine(UserDataRoot, "运行文件"));
            var target = Path.Combine(runtimeRoot, "LineVisionPaddleOcrWorker");
            var targetExecutable = Path.Combine(target, "LineVisionPaddleOcrWorker.exe");
            var targetManifest = Path.Combine(target, "component-manifest.json");
            if (File.Exists(targetExecutable) && File.Exists(targetManifest)
                && string.Equals(GetFileHash(sourceManifest), GetFileHash(targetManifest), StringComparison.OrdinalIgnoreCase))
                return targetExecutable;

            // Copy the large component to a sibling staging directory first.
            // The active copy is replaced only after the manifest and executable
            // have both arrived, so an interrupted install keeps the old OCR usable.
            var staging = target + ".stage-" + Guid.NewGuid().ToString("N");
            var backup = target + ".previous-" + Guid.NewGuid().ToString("N");
            try
            {
                CopyDirectory(source, staging);
                var stagedExecutable = Path.Combine(staging, "LineVisionPaddleOcrWorker.exe");
                var stagedManifest = Path.Combine(staging, "component-manifest.json");
                if (!File.Exists(stagedExecutable) || !File.Exists(stagedManifest)
                    || !string.Equals(GetFileHash(sourceManifest), GetFileHash(stagedManifest), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("PaddleOCR 增强组件复制不完整，已保留原运行版本。");

                if (Directory.Exists(target)) Directory.Move(target, backup);
                Directory.Move(staging, target);
                try { if (Directory.Exists(backup)) Directory.Delete(backup, true); } catch { }
                return targetExecutable;
            }
            catch
            {
                try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
                try { if (!Directory.Exists(target) && Directory.Exists(backup)) Directory.Move(backup, target); } catch { }
                throw;
            }
        }

        private static bool WaitForLoadReceipt(int seconds, string assembly, int pid, DateTime sinceUtc)
        {
            for (var i = 0; i < seconds * 2; i++)
            {
                try
                {
                    if (File.Exists(LoadReceiptPath) && CadLoadScriptBuilder.HasCompleteReceipt(
                        File.ReadAllText(LoadReceiptPath), assembly, pid, sinceUtc)) return true;
                }
                catch { }
                Thread.Sleep(500);
            }
            return false;
        }

        private static string InstallArchitectureAssistant(string launcherDirectory, string band, bool installPermanently)
        {
            var hostName = string.Equals(band, "R24", StringComparison.OrdinalIgnoreCase) ? "CadArchSpec.Host.AutoCAD2022.dll" :
                string.Equals(band, "R25", StringComparison.OrdinalIgnoreCase) ? "CadArchSpec.Host.AutoCAD2026.dll" : null;
            if (hostName == null) return null;
            var source = Path.Combine(launcherDirectory, "ArchitectureAssistant", band);
            var sourceHost = Path.Combine(source, hostName);
            if (!File.Exists(sourceHost))
            {
                source = ExtractEmbeddedArchitectureAssistant(band, hostName);
                sourceHost = Path.Combine(source, hostName);
            }
            if (!File.Exists(sourceHost))
                throw new FileNotFoundException("未能准备建筑设计说明助手的 " + band + " 组件。", sourceHost);
            if (!installPermanently) return sourceHost;
            var target = Path.Combine(UserDataRoot, "运行文件", "ArchitectureAssistant", band);
            CopyDirectory(source, target);
            return Path.Combine(target, hostName);
        }

        private static string InstallStairDetail(string launcherDirectory, string band, bool installPermanently)
        {
            var hostName = string.Equals(band, "R24", StringComparison.OrdinalIgnoreCase) ? "WL.Stair.Cad2022.dll" :
                string.Equals(band, "R25", StringComparison.OrdinalIgnoreCase) ? "WL.Stair.Cad2026.dll" : null;
            if (hostName == null) return null;
            var source = Path.Combine(launcherDirectory, "StairDetail", band);
            var sourceHost = Path.Combine(source, hostName);
            if (!File.Exists(sourceHost))
            {
                source = ExtractEmbeddedStairDetail(band, hostName);
                sourceHost = Path.Combine(source, hostName);
            }
            if (!File.Exists(sourceHost))
                throw new FileNotFoundException("未能准备一键楼梯大样的 " + band + " 组件。", sourceHost);
            if (!installPermanently) return sourceHost;
            var target = Path.Combine(UserDataRoot, "运行文件", "StairDetail", band);
            CopyDirectory(source, target);
            return Path.Combine(target, hostName);
        }

        private static void PrepareStairHatchPatterns(string stairAssembly)
        {
            if (string.IsNullOrWhiteSpace(stairAssembly) || !File.Exists(stairAssembly)) return;
            var source = Path.Combine(Path.GetDirectoryName(stairAssembly), "HatchPatterns");
            var target = EnsureDirectory(Path.Combine(UserDataRoot, "填充素材"));
            if (Directory.Exists(source))
            {
                foreach (var file in Directory.GetFiles(source, "*.pat"))
                    File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
            }
            var supportPath = Environment.GetEnvironmentVariable("ACAD") ?? string.Empty;
            if (!supportPath.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Any(path => string.Equals(path.Trim(), target, StringComparison.OrdinalIgnoreCase)))
            {
                Environment.SetEnvironmentVariable("ACAD",
                    string.IsNullOrWhiteSpace(supportPath) ? target : supportPath.TrimEnd(';') + ";" + target,
                    EnvironmentVariableTarget.Process);
            }
            Log("已部署楼梯填充素材并加入 CAD 支持路径: " + target);
        }

        private static string ExtractEmbeddedStairDetail(string band, string hostName)
        {
            var resourceName = string.Equals(band, "R24", StringComparison.OrdinalIgnoreCase) ? StairPayloadR24ResourceName :
                string.Equals(band, "R25", StringComparison.OrdinalIgnoreCase) ? StairPayloadR25ResourceName : null;
            if (resourceName == null)
                throw new NotSupportedException("一键楼梯大样当前没有 " + band + " 专用运行组件。");
            return ExtractFlatPayload(resourceName, "StairDetail", band, hostName);
        }

        private static string ExtractFlatPayload(string resourceName, string componentName, string band, string hostName)
        {
            var assembly = Assembly.GetExecutingAssembly();
            using (var resource = assembly.GetManifestResourceStream(resourceName))
            {
                if (resource == null) throw new FileNotFoundException("启动器内未找到 " + componentName + " 资源。");
                string payloadHash;
                using (var sha256 = SHA256.Create())
                {
                    payloadHash = string.Concat(sha256.ComputeHash(resource).Take(8).Select(x => x.ToString("x2")));
                    resource.Position = 0;
                }
                var cacheRoot = Path.Combine(UserDataRoot, "运行缓存", componentName, payloadHash, band);
                var cachedHost = Path.Combine(cacheRoot, hostName);
                var completionMarker = Path.Combine(cacheRoot, ".complete");
                var mutexName = "Local\\WanluoPayload_" + componentName + "_" + payloadHash + "_" + band;
                using (var extractionMutex = new Mutex(false, mutexName))
                {
                    var lockTaken = false;
                    try
                    {
                        try { lockTaken = extractionMutex.WaitOne(TimeSpan.FromSeconds(30)); }
                        catch (AbandonedMutexException) { lockTaken = true; }
                        if (!lockTaken) throw new TimeoutException("等待 " + componentName + " 资源准备超时，请稍后重试。");
                        if (File.Exists(cachedHost) && File.Exists(completionMarker)) return cacheRoot;
                        if (Directory.Exists(cacheRoot)) Directory.Delete(cacheRoot, true);
                        Directory.CreateDirectory(cacheRoot);
                        var normalizedRoot = Path.GetFullPath(cacheRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                        using (var archive = new ZipArchive(resource, ZipArchiveMode.Read, false))
                        {
                            foreach (var entry in archive.Entries)
                            {
                                var relativePath = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                                if (string.IsNullOrWhiteSpace(relativePath)) continue;
                                var destination = Path.GetFullPath(Path.Combine(cacheRoot, relativePath));
                                if (!destination.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                                    throw new InvalidDataException(componentName + " 资源包含不安全路径：" + entry.FullName);
                                if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) { Directory.CreateDirectory(destination); continue; }
                                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                                using (var input = entry.Open())
                                using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None)) input.CopyTo(output);
                            }
                        }
                        if (!File.Exists(cachedHost)) throw new InvalidDataException("内置资源中缺少 " + hostName + "。");
                        File.WriteAllText(completionMarker, payloadHash, Encoding.ASCII);
                        return cacheRoot;
                    }
                    finally { if (lockTaken) extractionMutex.ReleaseMutex(); }
                }
            }
        }

        private static void ValidateInstalledComponents(string band, string pluginAssembly, string architectureAssembly, string stairAssembly)
        {
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(pluginAssembly) || !File.Exists(pluginAssembly)) missing.Add("批量 PDF / 图框 / 目录 / 属性 / 制图 / 门窗 / 房间主模块");
            if (string.Equals(band, "R24", StringComparison.OrdinalIgnoreCase) || string.Equals(band, "R25", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(architectureAssembly) || !File.Exists(architectureAssembly)) missing.Add("建筑设计说明助手");
                if (string.IsNullOrWhiteSpace(stairAssembly) || !File.Exists(stairAssembly)) missing.Add("一键楼梯大样");
            }
            if (missing.Count > 0)
                throw new InvalidDataException("安装包组件不完整，以下功能没有成功部署：\r\n\r\n- " + string.Join("\r\n- ", missing) + "\r\n\r\n安装已停止，请重新取得完整发布包。");
            Log("组件完整性检查通过: " + band);
        }

        private static string ExtractEmbeddedArchitectureAssistant(string band, string hostName)
        {
            var assembly = Assembly.GetExecutingAssembly();
            using (var resource = assembly.GetManifestResourceStream(ArchitecturePayloadResourceName))
            {
                if (resource == null)
                    throw new FileNotFoundException("启动器内未找到建筑设计说明助手资源。");

                string payloadHash;
                using (var sha256 = SHA256.Create())
                {
                    payloadHash = string.Concat(sha256.ComputeHash(resource).Take(8).Select(x => x.ToString("x2")));
                    resource.Position = 0;
                }

                var cacheRoot = Path.Combine(UserDataRoot, "运行缓存", "ArchitectureAssistant", payloadHash, band);
                var cachedHost = Path.Combine(cacheRoot, hostName);
                var completionMarker = Path.Combine(cacheRoot, ".complete");
                var mutexName = "Local\\WanluoArchitecturePayload_" + payloadHash + "_" + band;
                using (var extractionMutex = new Mutex(false, mutexName))
                {
                    var lockTaken = false;
                    try
                    {
                        try { lockTaken = extractionMutex.WaitOne(TimeSpan.FromSeconds(30)); }
                        catch (AbandonedMutexException) { lockTaken = true; }
                        if (!lockTaken) throw new TimeoutException("等待建筑设计说明助手资源准备超时，请稍后重试。");
                        if (File.Exists(cachedHost) && File.Exists(completionMarker)) return cacheRoot;

                        if (Directory.Exists(cacheRoot)) Directory.Delete(cacheRoot, true);
                        Directory.CreateDirectory(cacheRoot);
                        var versionDirectory = string.Equals(band, "R24", StringComparison.OrdinalIgnoreCase) ? "R24.1" : "R25.1";
                        var prefix = "Contents/" + versionDirectory + "/";
                        var normalizedRoot = Path.GetFullPath(cacheRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                        using (var archive = new ZipArchive(resource, ZipArchiveMode.Read, false))
                        {
                            foreach (var entry in archive.Entries.Where(x => x.FullName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                            {
                                var relativePath = entry.FullName.Substring(prefix.Length).Replace('/', Path.DirectorySeparatorChar);
                                if (string.IsNullOrWhiteSpace(relativePath)) continue;
                                var destination = Path.GetFullPath(Path.Combine(cacheRoot, relativePath));
                                if (!destination.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                                    throw new InvalidDataException("建筑设计说明助手资源包含不安全路径：" + entry.FullName);
                                if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                                {
                                    Directory.CreateDirectory(destination);
                                    continue;
                                }
                                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                                using (var input = entry.Open())
                                using (var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                                    input.CopyTo(output);
                            }
                        }
                        if (!File.Exists(cachedHost))
                            throw new InvalidDataException("内置资源中缺少 " + hostName + "。");
                        File.WriteAllText(completionMarker, payloadHash, Encoding.ASCII);
                        return cacheRoot;
                    }
                    finally
                    {
                        if (lockTaken) extractionMutex.ReleaseMutex();
                    }
                }
            }
        }

        private static void CopyDirectory(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (var directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(target, directory.Substring(source.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var destination = Path.Combine(target, file.Substring(source.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                File.Copy(file, destination, true);
            }
        }

        private static void InstallAutoLoadBundle(string installedAssembly, string sourcePdfDependency, string band, string architectureAssembly, string stairAssembly)
        {
            var applicationPlugins = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Autodesk", "ApplicationPlugins");
            var bundle = Path.Combine(applicationPlugins, "WanluoArchitectureTools.bundle");
            var contents = Path.Combine(bundle, "Contents", band);
            Directory.CreateDirectory(contents);
            File.Copy(installedAssembly, Path.Combine(contents, PluginAssemblyName), true);
            File.Copy(sourcePdfDependency, Path.Combine(contents, PdfDependencyName), true);
            var sourcePreviewDependency = Path.Combine(Path.GetDirectoryName(installedAssembly), PdfPreviewDependencyName);
            if (!File.Exists(sourcePreviewDependency)) throw new FileNotFoundException("永久安装缺少打印预览组件。", sourcePreviewDependency);
            File.Copy(sourcePreviewDependency, Path.Combine(contents, PdfPreviewDependencyName), true);
            var previewLicenses = Path.Combine(Path.GetDirectoryName(installedAssembly), "licenses", "Pdfium");
            if (Directory.Exists(previewLicenses)) CopyDirectory(previewLicenses, Path.Combine(contents, "licenses", "Pdfium"));
            File.WriteAllText(Path.Combine(contents, "portable-root.txt"), PackageRoot, Encoding.UTF8);
            var installedArrowLibrary = Path.Combine(Path.GetDirectoryName(installedAssembly), ArrowLibraryRelativePath);
            if (!File.Exists(installedArrowLibrary)) installedArrowLibrary = Path.Combine(Path.GetDirectoryName(installedAssembly), ArrowLibraryName);
            if (File.Exists(installedArrowLibrary))
            {
                var resourceDirectory = Path.Combine(contents, "Resources", "Blocks");
                Directory.CreateDirectory(resourceDirectory);
                File.Copy(installedArrowLibrary, Path.Combine(resourceDirectory, ArrowLibraryName), true);
            }
            if (!string.IsNullOrWhiteSpace(architectureAssembly))
                CopyDirectory(Path.GetDirectoryName(architectureAssembly), Path.Combine(contents, "ArchitectureAssistant"));
            if (!string.IsNullOrWhiteSpace(stairAssembly))
                CopyDirectory(Path.GetDirectoryName(stairAssembly), Path.Combine(contents, "StairDetail"));
            ValidateBundleContents(contents, band);
            var oldBatchBundle = Path.Combine(applicationPlugins, "BatchPdfPublisher.bundle");
            var oldArchitectureBundle = Path.Combine(applicationPlugins, "CadArchSpecEditor.bundle");
            if (Directory.Exists(oldBatchBundle)) Directory.Delete(oldBatchBundle, true);
            if (Directory.Exists(oldArchitectureBundle)) Directory.Delete(oldArchitectureBundle, true);
            var installedBands = Directory.GetDirectories(Path.Combine(bundle, "Contents"))
                .Select(Path.GetFileName)
                .Where(x => File.Exists(Path.Combine(bundle, "Contents", x, PluginAssemblyName)))
                .Where(x => new[] { "R24", "R25" }.Contains(x, StringComparer.OrdinalIgnoreCase))
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var package = new StringBuilder();
            package.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
            package.AppendLine("<ApplicationPackage SchemaVersion=\"1.0\" AutodeskProduct=\"AutoCAD\" Name=\"WanluoArchitectureTools\" AppVersion=\"" + WanluoArchitectureTools.ProductVersion.Semantic + "\" ProductCode=\"{7B9E2D72-1C3E-4F3D-9C0C-7D5D3E5A0A01}\">");
            package.AppendLine("  <CompanyDetails Name=\"万落建筑工具\" />");
            foreach (var installedBand in installedBands)
            {
                var range = GetSeriesRangeForBand(installedBand);
                package.AppendLine("  <Components>");
                package.AppendLine("    <RuntimeRequirements OS=\"Win64\" Platform=\"AutoCAD*\" SeriesMin=\"" + range.Item1 + "\" SeriesMax=\"" + range.Item2 + "\" />");
                package.AppendLine("    <ComponentEntry AppName=\"WanluoArchitectureTools-PDF-" + installedBand + "\" ModuleName=\"Contents\\" + installedBand + "\\BatchPdfPublisher.dll\" AppDescription=\"万落建筑工具·批量 PDF 发布\" LoadReasons=\"LoadOnStartup\" />");
                var architectureDirectory = Path.Combine(bundle, "Contents", installedBand, "ArchitectureAssistant");
                var architectureHost = string.Equals(installedBand, "R24", StringComparison.OrdinalIgnoreCase) ? "CadArchSpec.Host.AutoCAD2022.dll" :
                    string.Equals(installedBand, "R25", StringComparison.OrdinalIgnoreCase) ? "CadArchSpec.Host.AutoCAD2026.dll" : null;
                if (architectureHost != null && File.Exists(Path.Combine(architectureDirectory, architectureHost)))
                    package.AppendLine("    <ComponentEntry AppName=\"WanluoArchitectureTools-Spec-" + installedBand + "\" ModuleName=\"Contents\\" + installedBand + "\\ArchitectureAssistant\\" + architectureHost + "\" AppDescription=\"万落建筑工具·建筑设计说明\" LoadReasons=\"LoadOnStartup\" />");
                var stairDirectory = Path.Combine(bundle, "Contents", installedBand, "StairDetail");
                var stairHost = string.Equals(installedBand, "R24", StringComparison.OrdinalIgnoreCase) ? "WL.Stair.Cad2022.dll" :
                    string.Equals(installedBand, "R25", StringComparison.OrdinalIgnoreCase) ? "WL.Stair.Cad2026.dll" : null;
                if (stairHost != null && File.Exists(Path.Combine(stairDirectory, stairHost)))
                    package.AppendLine("    <ComponentEntry AppName=\"WanluoArchitectureTools-Stair-" + installedBand + "\" ModuleName=\"Contents\\" + installedBand + "\\StairDetail\\" + stairHost + "\" AppDescription=\"万落建筑工具·一键楼梯大样\" LoadReasons=\"LoadOnStartup\" />");
                package.AppendLine("  </Components>");
            }
            package.AppendLine("</ApplicationPackage>");
            File.WriteAllText(Path.Combine(bundle, "PackageContents.xml"), package.ToString(), Encoding.UTF8);
        }

        private static void ValidateBundleContents(string contents, string band)
        {
            var missing = new List<string>();
            foreach (var file in new[] { PluginAssemblyName, PdfDependencyName, PdfPreviewDependencyName, ArrowLibraryRelativePath })
                if (!File.Exists(Path.Combine(contents, file))) missing.Add(file);
            if (string.Equals(band, "R24", StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(Path.Combine(contents, "ArchitectureAssistant", "CadArchSpec.Host.AutoCAD2022.dll"))) missing.Add("ArchitectureAssistant\\CadArchSpec.Host.AutoCAD2022.dll");
                if (!File.Exists(Path.Combine(contents, "StairDetail", "WL.Stair.Cad2022.dll"))) missing.Add("StairDetail\\WL.Stair.Cad2022.dll");
            }
            if (string.Equals(band, "R25", StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(Path.Combine(contents, "ArchitectureAssistant", "CadArchSpec.Host.AutoCAD2026.dll"))) missing.Add("ArchitectureAssistant\\CadArchSpec.Host.AutoCAD2026.dll");
                if (!File.Exists(Path.Combine(contents, "StairDetail", "WL.Stair.Cad2026.dll"))) missing.Add("StairDetail\\WL.Stair.Cad2026.dll");
            }
            if (missing.Count > 0) throw new InvalidDataException("自动加载目录组件校验失败：" + string.Join("、", missing));
        }

        private static Tuple<string, string> GetSeriesRangeForBand(string band)
        {
            switch (band)
            {
                case "R24": return Tuple.Create("R24.0", "R24.3");
                case "R25": return Tuple.Create("R25.0", "R25.1");
                default: throw new NotSupportedException("不支持的 AutoCAD API 分代：" + band);
            }
        }

        private static string GetFileHash(string path)
        {
            using (var sha256 = SHA256.Create())
            using (var stream = File.OpenRead(path))
            {
                var hash = sha256.ComputeHash(stream);
                var value = new StringBuilder(hash.Length * 2);
                foreach (var item in hash) value.Append(item.ToString("x2"));
                return value.ToString();
            }
        }

    }

    internal sealed class PlatformOption
    {
        public PlatformOption(string displayName, string id, string executable, string arguments, string workingDirectory, string progId, string release)
        {
            DisplayName = displayName; Id = id; Executable = executable; Arguments = arguments; WorkingDirectory = workingDirectory; ProgId = progId; TianzhengName = "无天正"; CadName = displayName; Release = release;
        }
        public PlatformOption(string displayName, string id, string executable, string arguments, string workingDirectory, string progId, string tianzhengName, string cadName, string release)
        { DisplayName = displayName; Id = id; Executable = executable; Arguments = arguments; WorkingDirectory = workingDirectory; ProgId = progId; TianzhengName = tianzhengName; CadName = cadName; Release = release; }
        public string DisplayName { get; }
        public string Id { get; }
        public string Executable { get; }
        public string Arguments { get; }
        public string WorkingDirectory { get; }
        public string ProgId { get; }
        public string TianzhengName { get; }
        public string CadName { get; }
        public string Release { get; }
        public override string ToString() => DisplayName;
    }

    internal sealed class PluginPayload
    {
        public PluginPayload(string band, string assemblyPath, string pdfDependencyPath, string pdfPreviewDependencyPath, string arrowLibraryPath)
        {
            Band = band; AssemblyPath = assemblyPath; PdfDependencyPath = pdfDependencyPath; PdfPreviewDependencyPath = pdfPreviewDependencyPath; ArrowLibraryPath = arrowLibraryPath;
        }
        public string Band { get; }
        public string AssemblyPath { get; }
        public string PdfDependencyPath { get; }
        public string PdfPreviewDependencyPath { get; }
        public string ArrowLibraryPath { get; }
    }

    internal sealed class TianzhengInstallation
    {
        public TianzhengInstallation(string name, string id, string executable) { Name = name; Id = id; Executable = executable; }
        public string Name { get; }
        public string Id { get; }
        public string Executable { get; }
    }

    internal sealed class AcadInstallation
    {
        public AcadInstallation(string displayName, string release, string executable, string workingDirectory, string progId) { DisplayName = displayName; Release = release; Executable = executable; WorkingDirectory = workingDirectory; ProgId = progId; }
        public string DisplayName { get; }
        public string Release { get; }
        public string Executable { get; }
        public string WorkingDirectory { get; }
        public string ProgId { get; }
    }

    internal sealed class LauncherOptions
    {
        public PlatformOption Platform { get; set; }
        public bool LoadIntoRunningCad { get; set; }
        public bool InstallPermanently { get; set; }
    }

    internal sealed class PlatformPicker : AdaptiveForm
    {
        private static readonly Color Navy = Color.FromArgb(18, 52, 91);
        private static readonly Color Cyan = Color.FromArgb(24, 167, 201);
        private static readonly Color Canvas = Color.FromArgb(244, 247, 250);
        private static readonly Color Muted = Color.FromArgb(92, 108, 124);
        private readonly IList<PlatformOption> _platforms;
        private ComboBox _tianzhengBox;
        private ComboBox _cadBox;
        private CheckBox _runningCad;
        private CheckBox _permanentInstall;
        private Button _startButton;
        private Label _noCadLabel;
        private BufferedScrollPanel _mainScroll;
        private TableLayoutPanel _content;
        private TableLayoutPanel _recent;
        private readonly LauncherShell _shell;
        private readonly string _lastPlatform;
        private readonly bool _initialHasRunningCad;
        private Func<List<PlatformOption>> _discoverPlatforms;
        private Func<bool> _detectRunningCad;
        private bool _discoveryStarted;
        public bool UninstallRequested { get; private set; }
        public LauncherOptions Options => new LauncherOptions
        {
            Platform = _platforms.FirstOrDefault(x => string.Equals(x.TianzhengName, _tianzhengBox.SelectedItem as string, StringComparison.OrdinalIgnoreCase) && string.Equals(x.CadName, _cadBox.SelectedItem as string, StringComparison.OrdinalIgnoreCase)),
            LoadIntoRunningCad = _runningCad.Checked,
            InstallPermanently = _permanentInstall.Checked
        };

        public PlatformPicker(IList<PlatformOption> platforms, string lastPlatform, bool hasRunningCad)
        {
            _platforms = platforms;
            _lastPlatform = lastPlatform;
            _initialHasRunningCad = hasRunningCad;
            Text = "万落建筑工具";
            Icon = LoadIcon();
            ClientSize = new Size(1000, 780);
            MinimumSize = new Size(420, 360);
            MaximizeBox = true;
            _shell = new LauncherShell("home", () => { }, () => OpenProjectManager(), () => ShowLauncherSettings());
            BuildHomeContent();
            Controls.Add(_shell);
        }

        private void BuildHomeContent()
        {
            if (_content != null || IsDisposed) return;
            SuspendLayout();
            _shell.SuspendLayout();
            _shell.Body.SuspendLayout();
            _content = LauncherUi.Stack(24);
            _content.SuspendLayout();
            _mainScroll = (BufferedScrollPanel)LauncherUi.Scroll(_content);
            LauncherUi.Add(_content, LauncherShell.PageHeading("启动工作台", "选择环境，继续设计。"));
            var card = LauncherUi.Card("", ""); card.Controls.Clear(); card.RowStyles.Clear(); card.RowCount = 0;
            card.Name = "EnvironmentCard";
            var environment = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
            environment.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140)); environment.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var illustration = LauncherUi.Stack(); LauncherUi.Add(illustration, LauncherUi.Text("工作环境", 15, true)); LauncherUi.Add(illustration, new Blueprint());
            var fields = LauncherUi.Stack();
            environment.Controls.Add(illustration, 0, 0); environment.Controls.Add(fields, 1, 0); LauncherUi.Add(card, environment); LauncherUi.Add(_content, card);
            environment.SizeChanged += (s, e) => { bool narrow = environment.Width < Math.Max(LogicalToDeviceUnits(500), Font.Height * 30); illustration.Visible = !narrow; environment.ColumnStyles[0].Width = narrow ? 0 : LogicalToDeviceUnits(140); };
            _tianzhengBox = CreateComboBox(); _cadBox = CreateComboBox();
            foreach (var value in _platforms.Select(x => x.TianzhengName).Distinct(StringComparer.OrdinalIgnoreCase)) _tianzhengBox.Items.Add(value);
            var last = _platforms.FirstOrDefault(x => string.Equals(x.Id, _lastPlatform, StringComparison.OrdinalIgnoreCase));
            _tianzhengBox.SelectedIndexChanged += (s, e) => RefreshCadOptions(last?.CadName);
            if (_tianzhengBox.Items.Count > 0) _tianzhengBox.SelectedItem = last?.TianzhengName ?? _tianzhengBox.Items[0];
            LauncherUi.InlineField(fields, "天正产品", _tianzhengBox); LauncherUi.InlineField(fields, "AutoCAD 版本", _cadBox);
            _runningCad = new ToggleSwitch { Text = "连接已运行的 CAD", Checked = _initialHasRunningCad, Enabled = _initialHasRunningCad, AccessibleDescription = _initialHasRunningCad ? "加载插件到已运行的 CAD" : "当前没有运行的 CAD" };
            _permanentInstall = new ToggleSwitch { Text = "随 CAD 自动加载" };
            LauncherUi.Add(fields, _runningCad); LauncherUi.Add(fields, _permanentInstall);
            _startButton = LauncherUi.Button("启动 CAD  →", true); _startButton.AutoSize = false; _startButton.Dock = DockStyle.Fill; _startButton.MinimumSize = new Size(0, 48); _startButton.Margin = new Padding(0, 4, 5, 4); _startButton.Enabled = _platforms.Count > 0; _startButton.DialogResult = DialogResult.OK;
            var browse = LauncherUi.Button("手动选择程序"); browse.AutoSize = false; browse.Dock = DockStyle.Fill; browse.MinimumSize = new Size(0, 48); browse.Margin = new Padding(5, 4, 0, 4); browse.Click += (s, e) => AddManualProgram();
            var launchActions = new TableLayoutPanel { Dock = DockStyle.Top, Height = 56, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            launchActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); launchActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            launchActions.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            launchActions.Controls.Add(_startButton, 0, 0); launchActions.Controls.Add(browse, 1, 0); LauncherUi.Add(fields, launchActions);
            _noCadLabel = LauncherUi.Text("未识别到 CAD，请手动选择程序。", 9, false, LauncherUi.Muted);
            _noCadLabel.Visible = _platforms.Count == 0;
            LauncherUi.Add(fields, _noCadLabel);
            var recentTitle = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 5, 0, 10) }; recentTitle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); recentTitle.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); recentTitle.Controls.Add(LauncherUi.Text("最近项目", 13, true), 0, 0);
            var all = LauncherUi.Button("查看全部  ›"); all.Click += (s, e) => OpenProjectManager(); recentTitle.Controls.Add(all, 1, 0); LauncherUi.Add(_content, recentTitle);
            _recent = LauncherUi.Card("", ""); _recent.Controls.Clear(); _recent.RowStyles.Clear(); _recent.RowCount = 0; _recent.Padding = new Padding(8);
            PopulateRecentProjects(LoadRecentProjectsForStartup());
            LauncherUi.Add(_content, _recent);
            AcceptButton = _startButton;
            _content.ResumeLayout(false);
            _shell.Body.Controls.Add(_mainScroll);
            _shell.Body.ResumeLayout(false);
            _shell.ResumeLayout(false);
            ResumeLayout(false);
            if (IsHandleCreated) LauncherTheme.Apply(this);
            Program.Log("启动页内容已就绪（" + Program.StartupMilliseconds + " ms）");
        }

        internal void BeginBackgroundDiscovery(Func<List<PlatformOption>> discoverPlatforms, Func<bool> detectRunningCad)
        {
            _discoverPlatforms = discoverPlatforms;
            _detectRunningCad = detectRunningCad;
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Program.Log("首屏已显示（" + Program.StartupMilliseconds + " ms）");
            if (_discoveryStarted) return;
            _discoveryStarted = true;
            BeginInvoke(new Action(() =>
            {
                GrowToFitContent();
                StartBackgroundDiscovery();
            }));
        }

        private void StartBackgroundDiscovery()
        {
            if (IsDisposed) return;
            var discoverPlatforms = _discoverPlatforms;
            var detectRunningCad = _detectRunningCad;
            Task.Run(() =>
            {
                List<PlatformOption> discovered = null;
                bool runningCad = false;
                try { if (discoverPlatforms != null) discovered = discoverPlatforms(); } catch { }
                try { if (detectRunningCad != null) runningCad = detectRunningCad(); } catch { }
                try { WriteRecentProjectCache(LoadRecentProjects()); } catch { }
                if (IsDisposed || !IsHandleCreated) return;
                try { BeginInvoke(new Action(() => ApplyBackgroundDiscovery(discovered, runningCad))); }
                catch (InvalidOperationException) { }
            });
        }

        private void ApplyBackgroundDiscovery(List<PlatformOption> discovered, bool runningCad)
        {
            if (IsDisposed) return;
            var selectedTianzheng = _tianzhengBox.SelectedItem as string;
            var selectedCad = _cadBox.SelectedItem as string;
            if (discovered != null && discovered.Count > 0)
            {
                _platforms.Clear();
                foreach (var option in discovered) _platforms.Add(option);
                var remembered = _platforms.FirstOrDefault(x => string.Equals(x.Id, _lastPlatform, StringComparison.OrdinalIgnoreCase));
                _tianzhengBox.BeginUpdate();
                _tianzhengBox.Items.Clear();
                foreach (var value in _platforms.Select(x => x.TianzhengName).Distinct(StringComparer.OrdinalIgnoreCase)) _tianzhengBox.Items.Add(value);
                _tianzhengBox.EndUpdate();
                var preferredTianzheng = _tianzhengBox.Items.Cast<object>().Select(x => x as string)
                    .FirstOrDefault(x => string.Equals(x, selectedTianzheng, StringComparison.OrdinalIgnoreCase)) ?? remembered?.TianzhengName;
                if (_tianzhengBox.Items.Count > 0) _tianzhengBox.SelectedItem = preferredTianzheng ?? _tianzhengBox.Items[0];
                RefreshCadOptions(selectedCad ?? remembered?.CadName);
                _startButton.Enabled = _platforms.Count > 0;
            }
            _noCadLabel.Visible = _platforms.Count == 0;
            _runningCad.Enabled = runningCad;
            _runningCad.Checked = runningCad;
            _runningCad.AccessibleDescription = runningCad ? "加载插件到已运行的 CAD" : "当前没有运行的 CAD";
        }

        private void PopulateRecentProjects(IList<RecentProjectEntry> projects)
        {
            _recent.SuspendLayout();
            _recent.Controls.Clear(); _recent.RowStyles.Clear(); _recent.RowCount = 0;
            if (projects == null) LauncherUi.Add(_recent, LauncherUi.Text("项目列表暂时无法读取，请在项目管理中检查。", 9));
            else if (projects.Count == 0) LauncherUi.Add(_recent, LauncherUi.Text("还没有项目，前往项目管理创建。", 10, false, LauncherUi.Muted));
            else foreach (var project in projects) AddRecentProject(project);
            _recent.ResumeLayout(true);
        }

        private void AddRecentProject(RecentProjectEntry project)
        {
            var item = new ProjectShortcutButton
            {
                Text = project.Name,
                FolderPath = string.IsNullOrWhiteSpace(project.Folder) ? "默认项目文件夹" : project.Folder,
                AccessibleDescription = project.Folder,
                Font = new Font("Microsoft YaHei UI", 10),
                Dock = DockStyle.Top,
                TextAlign = ContentAlignment.MiddleLeft
            };
            item.Click += (s, e) => OpenProjectManager();
            LauncherUi.Add(_recent, item);
        }

        private static List<RecentProjectEntry> LoadRecentProjectsForStartup()
        {
            var cached = ReadRecentProjectCache();
            if (cached.Count > 0) return cached;
            try
            {
                var projects = LoadRecentProjects();
                WriteRecentProjectCache(projects);
                return projects;
            }
            catch { return null; }
        }

        private static List<RecentProjectEntry> LoadRecentProjects()
        {
            return new BatchPdfPublisher.Services.ProjectManagementService().LoadProjects()
                .OrderByDescending(x => Directory.Exists(x.ProjectFolder) ? Directory.GetLastWriteTimeUtc(x.ProjectFolder) : DateTime.MinValue)
                .Take(2)
                .Select(x => new RecentProjectEntry(x.Name, x.ProjectFolder))
                .ToList();
        }

        private static List<RecentProjectEntry> ReadRecentProjectCache()
        {
            var result = new List<RecentProjectEntry>();
            try
            {
                var path = Path.Combine(BatchPdfPublisher.Services.UserDataPaths.SettingsDirectory, "launcher-recent-projects.cache");
                if (!File.Exists(path)) return result;
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    var parts = line.Split('\t');
                    if (parts.Length != 2) continue;
                    result.Add(new RecentProjectEntry(
                        Encoding.UTF8.GetString(Convert.FromBase64String(parts[0])),
                        Encoding.UTF8.GetString(Convert.FromBase64String(parts[1]))));
                }
            }
            catch { result.Clear(); }
            return result;
        }

        private static void WriteRecentProjectCache(IList<RecentProjectEntry> projects)
        {
            if (projects == null) return;
            var lines = projects.Select(x => string.Join("\t",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(x.Name ?? string.Empty)),
                Convert.ToBase64String(Encoding.UTF8.GetBytes(x.Folder ?? string.Empty))));
            File.WriteAllLines(Path.Combine(BatchPdfPublisher.Services.UserDataPaths.SettingsDirectory, "launcher-recent-projects.cache"), lines, Encoding.UTF8);
        }

        private sealed class RecentProjectEntry
        {
            internal RecentProjectEntry(string name, string folder) { Name = name; Folder = folder; }
            internal string Name { get; }
            internal string Folder { get; }
        }

        private void GrowToFitContent()
        {
            if (IsDisposed || WindowState != FormWindowState.Normal || _mainScroll.ClientSize.Height <= 0) return;
            PerformLayout();
            var preferred = _content.GetPreferredSize(new Size(Math.Max(1, _mainScroll.ClientSize.Width), 0));
            var overflow = preferred.Height - _mainScroll.ClientSize.Height;
            if (overflow <= LogicalToDeviceUnits(2)) return;
            var work = Screen.FromControl(this).WorkingArea;
            var gap = Math.Min(LogicalToDeviceUnits(12), Math.Min(work.Width, work.Height) / 20);
            var maximumHeight = Math.Max(Height, work.Height - gap * 2);
            var targetHeight = Math.Min(maximumHeight, Height + overflow + LogicalToDeviceUnits(4));
            if (targetHeight <= Height) return;
            var targetTop = Math.Max(work.Top + gap, Math.Min(Top - (targetHeight - Height) / 2, work.Bottom - gap - targetHeight));
            SetBounds(Left, targetTop, Width, targetHeight);
            PerformLayout();
        }

        /// <summary>打开“项目管理”窗口：不进入 CAD 就能整理项目（改名会同步改写扫描结果与云同步登记）。</summary>
        private async void OpenProjectManager()
        {
            try
            {
                using (var manager = StandaloneLaunch.StartProjectManagement())
                    await System.Threading.Tasks.Task.Run(() => manager.WaitForExit());
                if (IsDisposed) return;
                var projects = LoadRecentProjects();
                WriteRecentProjectCache(projects);
                PopulateRecentProjects(projects);
                GrowToFitContent();
            }
            catch (Exception error)
            {
                if (!IsDisposed) MessageBox.Show(this, error.Message, "项目管理", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape && (_tianzhengBox == null || !_tianzhengBox.DroppedDown) && (_cadBox == null || !_cadBox.DroppedDown))
            { DialogResult = DialogResult.Cancel; Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void ShowLauncherSettings()
        {
            using (var dialog = new AdaptiveForm { Text = "万落建筑工具 · 设置", ClientSize = new Size(520, 370) })
            {
                var body = LauncherUi.Stack(24);
                LauncherUi.Add(body, LauncherUi.Text("设置", 22, true));
                LauncherUi.Add(body, LauncherUi.Text("颜色模式", 12, true));
                LauncherUi.Add(body, LauncherShell.ThemeControls());
                LauncherUi.Add(body, LauncherUi.Text("日间与夜间模式会自动保存，下次启动继续使用。", 10));
                LauncherUi.Add(body, LauncherUi.Text("插件安装", 12, true));
                var uninstall = LauncherUi.Button("卸载插件");
                uninstall.Click += (s, e) => { dialog.Close(); UninstallRequested = true; DialogResult = DialogResult.OK; };
                LauncherUi.Add(body, LauncherUi.Actions(uninstall));
                dialog.Controls.Add(LauncherUi.Scroll(body)); dialog.ShowDialog(this);
            }
        }
        private void AddManualProgram()
        {
            using (var dialog = new OpenFileDialog { Filter = "CAD/天正启动程序 (*.exe)|*.exe", Title = "选择 acad.exe 或天正启动程序" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                var executable = dialog.FileName;
                if (string.Equals(Path.GetFileName(executable), "acad.exe", StringComparison.OrdinalIgnoreCase))
                {
                    var version = FileVersionInfo.GetVersionInfo(executable);
                    var release = version.FileMajorPart + "." + version.FileMinorPart;
                    var cadName = AutoCadNameFromRelease(release);
                    if (cadName == null)
                    {
                        MessageBox.Show(this, "无法从所选 acad.exe 判断受支持的 AutoCAD 2021–2026 版本。", "手动选择程序", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    AddManualCad(executable, release, cadName);
                    _tianzhengBox.SelectedItem = "无天正";
                    RefreshCadOptions(cadName);
                }
                else
                {
                    var tianzheng = Program.CreateTianzhengInstallation(executable);
                    if (tianzheng == null)
                    {
                        MessageBox.Show(this, "所选文件不像可识别的 T20/T30 天正启动程序。", "手动选择程序", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    AddManualTianzheng(tianzheng);
                    if (!_tianzhengBox.Items.Cast<object>().Any(x => string.Equals(x as string, tianzheng.Name, StringComparison.OrdinalIgnoreCase)))
                        _tianzhengBox.Items.Add(tianzheng.Name);
                    _tianzhengBox.SelectedItem = tianzheng.Name;
                }
                _startButton.Enabled = _platforms.Count > 0;
            }
        }

        private void AddManualCad(string executable, string release, string cadName)
        {
            var progId = "AutoCAD.Application." + release;
            var directory = Path.GetDirectoryName(executable);
            var cadOptions = _platforms.Where(x => string.Equals(x.TianzhengName, "无天正", StringComparison.OrdinalIgnoreCase)).ToList();
            if (!cadOptions.Any(x => string.Equals(x.Executable, executable, StringComparison.OrdinalIgnoreCase)))
                _platforms.Add(new PlatformOption(cadName, "acad-" + release, executable, "/nologo /p \"<<Unnamed Profile>>\"", directory, progId, "无天正", cadName, release));
            foreach (var tianzheng in _platforms.Where(x => !string.Equals(x.TianzhengName, "无天正", StringComparison.OrdinalIgnoreCase)).GroupBy(x => x.TianzhengName, StringComparer.OrdinalIgnoreCase).Select(x => x.First()).ToList())
                if (!_platforms.Any(x => string.Equals(x.TianzhengName, tianzheng.TianzhengName, StringComparison.OrdinalIgnoreCase) && string.Equals(x.CadName, cadName, StringComparison.OrdinalIgnoreCase)))
                    _platforms.Add(new PlatformOption(tianzheng.TianzhengName + " + " + cadName, tianzheng.Id + "-acad-" + release, tianzheng.Executable, "", Path.GetDirectoryName(tianzheng.Executable), progId, tianzheng.TianzhengName, cadName, release));
            if (!_tianzhengBox.Items.Cast<object>().Any(x => string.Equals(x as string, "无天正", StringComparison.OrdinalIgnoreCase))) _tianzhengBox.Items.Insert(0, "无天正");
        }

        private void AddManualTianzheng(TianzhengInstallation tianzheng)
        {
            foreach (var cad in _platforms.Where(x => string.Equals(x.TianzhengName, "无天正", StringComparison.OrdinalIgnoreCase)).ToList())
                if (!_platforms.Any(x => string.Equals(x.TianzhengName, tianzheng.Name, StringComparison.OrdinalIgnoreCase) && string.Equals(x.CadName, cad.CadName, StringComparison.OrdinalIgnoreCase)))
                    _platforms.Add(new PlatformOption(tianzheng.Name + " + " + cad.CadName, tianzheng.Id + "-" + cad.Id, tianzheng.Executable, "", Path.GetDirectoryName(tianzheng.Executable), cad.ProgId, tianzheng.Name, cad.CadName, cad.Release));
        }

        private static string AutoCadNameFromRelease(string release)
        {
            var years = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                ["24.0"] = 2021, ["24.1"] = 2022, ["24.2"] = 2023,
                ["24.3"] = 2024, ["25.0"] = 2025, ["25.1"] = 2026
            };
            int year;
            return years.TryGetValue(release, out year) ? "AutoCAD " + year : null;
        }

        private static Label CreateFieldLabel(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                ForeColor = Navy,
                Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold)
            };
        }

        private static ComboBox CreateComboBox()
        {
            return new ThemedComboBox
            {
                Dock = DockStyle.Fill,
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.System,
                Font = new Font("Microsoft YaHei UI", 10F),
                Margin = new Padding(0, 10, 0, 9)
            };
        }

        private static CheckBox CreateOptionCheckBox(string text, bool isChecked, bool enabled)
        {
            return new CheckBox
            {
                Dock = DockStyle.Fill,
                Text = text,
                Checked = isChecked,
                Enabled = enabled,
                AutoSize = true,
                ForeColor = enabled ? Color.FromArgb(47, 63, 78) : Color.FromArgb(145, 154, 163),
                Padding = new Padding(0, 3, 0, 0)
            };
        }

        private static Button CreateButton(string text, int width, Color backColor, Color foreColor)
        {
            var button = new Button
            {
                Width = width,
                Height = 40,
                Text = text,
                BackColor = backColor,
                ForeColor = foreColor,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            button.FlatAppearance.BorderColor = backColor == Color.White ? Color.FromArgb(202, 213, 222) : backColor;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.MouseOverBackColor = backColor == Color.White ? Color.FromArgb(244, 247, 250) : Color.FromArgb(19, 143, 174);
            return button;
        }

        private void RefreshCadOptions(string preferredCad)
        {
            var tianzheng = _tianzhengBox.SelectedItem as string;
            var options = _platforms.Where(x => string.Equals(x.TianzhengName, tianzheng, StringComparison.OrdinalIgnoreCase)).Select(x => x.CadName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            _cadBox.BeginUpdate(); _cadBox.Items.Clear(); foreach (var value in options) _cadBox.Items.Add(value); _cadBox.EndUpdate();
            if (_cadBox.Items.Count > 0) _cadBox.SelectedItem = options.FirstOrDefault(x => string.Equals(x, preferredCad, StringComparison.OrdinalIgnoreCase)) ?? _cadBox.Items[0];
        }

        private static Icon LoadIcon()
        {
            try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { return SystemIcons.Application; }
        }

        private static Image LoadBrandImage()
        {
            try
            {
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BatchPdfPublisherLauncher.BatchPdfPublisherIcon.png"))
                {
                    if (stream == null) return LoadIcon().ToBitmap();
                    using (var source = Image.FromStream(stream)) return new Bitmap(source);
                }
            }
            catch { return LoadIcon().ToBitmap(); }
        }
    }
}
