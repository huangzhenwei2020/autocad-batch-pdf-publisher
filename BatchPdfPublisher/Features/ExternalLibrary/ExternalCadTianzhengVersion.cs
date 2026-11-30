using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace BatchPdfPublisher.Services
{
    internal sealed class ExternalCadTianzhengVersion
    {
        private const string RecordKey = "WL_EXTERNAL_TIANZHENG_VERIFIED";
        private static readonly Regex ProductVersion = new Regex(
            @"(?<![a-z0-9])(?:TARCH|TWT|TELEC|TSTRUCT|THVAC)?(?<family>T20|T30)[\s_-]*(?:(?:天正(?:建筑|结构|给排水|电气|暖通)?|ARCH|PLUGIN)[\s_-]*)?V\s*(?<major>\d{1,2})(?:\.(?<minor>\d{1,2}))?(?![a-z0-9.])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal string Badge { get; }
        internal string Hint { get; }
        internal string VerifiedVersion { get; }

        private ExternalCadTianzhengVersion(IEnumerable<string> declared, string verified, bool hasUndeclaredProxy, bool recorded)
        {
            var versions = string.Join(" / ", declared.OrderBy(value => value, StringComparer.Ordinal));
            VerifiedVersion = verified;
            if (versions.Length != 0)
            {
                Badge = "天正 · " + versions;
                Hint = "DWG 对象声明版本 " + versions + "。";
                if (hasUndeclaredProxy) Hint += " 部分天正代理对象的版本未记录。";
            }
            else if (verified != null)
                Badge = "天正 · " + verified + " 已核验";
            else
            {
                Badge = "天正 · 版本未记录";
                Hint = "DWG 含天正专业对象，未提供可确认的产品版本。";
            }
            if (verified != null)
                Hint = (Hint == null ? "" : Hint + " ") + (recorded ? "收录时" : "当前环境")
                    + "已用 " + verified + " 原生读取天正专业对象。";
        }

        internal static ExternalCadTianzhengVersion Read(Database database, IEnumerable<ObjectId> ids, Transaction transaction)
        {
            var declared = new HashSet<string>(StringComparer.Ordinal);
            var visited = new HashSet<ObjectId>();
            var pending = new Stack<ObjectId>(ids);
            var blockClass = RXObject.GetClass(typeof(BlockReference));
            var detected = false;
            var hasProxy = false;
            var hasUndeclaredProxy = false;
            while (pending.Count > 0)
            {
                var id = pending.Pop();
                if (id.IsErased || !visited.Add(id)) continue;
                var kind = id.ObjectClass;
                if (kind == null) continue;
                var dxf = kind.DxfName ?? "";
                var application = kind.AppName ?? "";
                var isProxy = dxf.Equals("ACAD_PROXY_ENTITY", StringComparison.OrdinalIgnoreCase);
                if (isProxy && transaction.GetObject(id, OpenMode.ForRead) is ProxyEntity proxy)
                {
                    dxf = proxy.OriginalDxfName ?? "";
                    application = proxy.ApplicationDescription ?? "";
                }
                if (IsTianzheng(dxf, application))
                {
                    detected = true;
                    if (isProxy)
                    {
                        // A loaded RXClass identifies its runtime. Only a proxy carries the stored class description.
                        hasProxy = true;
                        var version = ParseProductVersion(application);
                        if (version == null) hasUndeclaredProxy = true;
                        else declared.Add(version);
                    }
                }
                if (kind.IsDerivedFrom(blockClass)
                    && transaction.GetObject(id, OpenMode.ForRead) is BlockReference block && !block.BlockTableRecord.IsNull
                    && visited.Add(block.BlockTableRecord)
                    && transaction.GetObject(block.BlockTableRecord, OpenMode.ForRead) is BlockTableRecord definition)
                    foreach (ObjectId child in definition) pending.Push(child);
            }
            if (!detected) return null;

            var recorded = ReadRecorded(database, transaction);
            var verified = recorded ?? (hasProxy ? null : ReadLoadedVersion());
            return new ExternalCadTianzhengVersion(declared, verified, hasUndeclaredProxy, recorded != null);
        }

        private static bool IsTianzheng(string dxf, string application) =>
            dxf.StartsWith("TCH_", StringComparison.OrdinalIgnoreCase)
            || dxf.StartsWith("TARCH", StringComparison.OrdinalIgnoreCase)
            || dxf.StartsWith("TWT", StringComparison.OrdinalIgnoreCase)
            || application.StartsWith("TCH_KERNAL", StringComparison.OrdinalIgnoreCase)
            || application.Contains("天正") || application.IndexOf("TIANZHENG", StringComparison.OrdinalIgnoreCase) >= 0
            || application.IndexOf("tangent.com.cn", StringComparison.OrdinalIgnoreCase) >= 0;

        internal static string ParseProductVersion(string value)
        {
            var match = ProductVersion.Match(value ?? "");
            if (!match.Success) return null;
            var minor = match.Groups["minor"];
            return match.Groups["family"].Value.ToUpperInvariant() + " V" + match.Groups["major"].Value
                + "." + (minor.Success ? minor.Value : "0");
        }

        internal static string ReadLoadedVersion()
        {
            var module = GetModuleHandle("tch_kernal.arx");
            if (module == IntPtr.Zero) return null;
            var path = new StringBuilder(1024);
            var length = GetModuleFileName(module, path, path.Capacity);
            if (length == 0 || length >= path.Capacity) return null;
            // These modules share internal PE versions across editions. The loaded product's directory uses the public version.
            foreach (var segment in path.ToString().Split('\\').Reverse().Skip(1))
            {
                var version = ParseProductVersion(segment);
                if (version != null) return version;
            }
            return null;
        }

        private static string ReadRecorded(Database database, Transaction transaction)
        {
            var dictionary = (DBDictionary)transaction.GetObject(database.NamedObjectsDictionaryId, OpenMode.ForRead);
            if (!dictionary.Contains(RecordKey) || !(transaction.GetObject(dictionary.GetAt(RecordKey), OpenMode.ForRead) is Xrecord record))
                return null;
            using (var data = record.Data)
                return ParseProductVersion(data?.AsArray().FirstOrDefault().Value as string);
        }

        internal static void Record(Database database, string version)
        {
            if (version == null) return;
            using (var tr = database.TransactionManager.StartTransaction())
            {
                var dictionary = (DBDictionary)tr.GetObject(database.NamedObjectsDictionaryId, OpenMode.ForWrite);
                var record = new Xrecord();
                using (var data = new ResultBuffer(new TypedValue((int)DxfCode.Text, version))) record.Data = data;
                dictionary.SetAt(RecordKey, record);
                tr.AddNewlyCreatedDBObject(record, true);
                tr.Commit();
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string name);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetModuleFileName(IntPtr module, StringBuilder path, int size);
    }
}
