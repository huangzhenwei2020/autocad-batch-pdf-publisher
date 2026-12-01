using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using BatchPdfPublisher.Services;

namespace Wanluo.StandaloneWorkbench
{
    internal static partial class CadNative
    {
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr wl_line_correction_selection(IntPtr session);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        private static extern int wl_line_correction_apply(IntPtr session, ulong document, ulong revision, ulong selectionVersion,
            [In] CadCorrectionEdit[] edits, int editCount, [In] CadCorrectionVertex[] points, int pointCount);

        internal static CadCorrectionSelection CorrectionSelection(IntPtr session)
        {
            var data = wl_line_correction_selection(session);
            if (data == IntPtr.Zero) Check(0);
            return JsonSerializer.Deserialize<CadCorrectionSelection>(Text(data),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true, IncludeFields = true });
        }

        internal static void ApplyCorrection(IntPtr session, CadCorrectionSelection selection, IReadOnlyList<CadCorrectionRow> rows)
        {
            var edits = new List<CadCorrectionEdit>();
            var points = new List<CadCorrectionVertex>();
            foreach (var row in rows.Where(item => item.Result?.Changed == true))
            {
                edits.Add(new CadCorrectionEdit { Id = row.Item.Id, Start = points.Count, Count = row.Result.Points.Count });
                points.AddRange(row.Result.Points.Select(point => new CadCorrectionVertex { X = point.X, Y = point.Y, Z = point.Z }));
            }
            Check(wl_line_correction_apply(session, selection.Document, selection.Revision, selection.SelectionVersion,
                edits.ToArray(), edits.Count, points.ToArray(), points.Count));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CadCorrectionEdit
    {
        public ulong Id;
        public int Start, Count;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CadCorrectionVertex
    {
        public double X, Y, Z;
        internal CorrectionPoint Point => new CorrectionPoint(X, Y, Z);
    }

    internal sealed class CadCorrectionSelection
    {
        public ulong Document { get; set; }
        public ulong Revision { get; set; }
        public ulong SelectionVersion { get; set; }
        public CadCorrectionItem[] Items { get; set; } = Array.Empty<CadCorrectionItem>();
    }

    internal sealed class CadCorrectionItem
    {
        public ulong Id { get; set; }
        public bool Closed { get; set; }
        public string Type { get; set; }
        public string Skip { get; set; }
        public CadCorrectionVertex[] Points { get; set; }
        public CadCorrectionVertex[] ArcPreview { get; set; }
    }

    internal sealed record CadCorrectionRow(CadCorrectionItem Item, LineCorrectionResult Result, string Note)
    {
        internal static CadCorrectionRow Analyze(CadCorrectionItem item, LineCorrectionOptions options)
        {
            if (item.Skip != null) return new CadCorrectionRow(item, null, item.Skip);
            try
            {
                var before = item.Points.Select(point => point.Point).ToArray();
                var result = LineCorrectionGeometry.Calculate(before, item.Closed, item.ArcPreview != null, options);
                var segments = item.Closed ? before.Length : before.Length - 1;
                for (var index = 0; result.Changed && index < segments; index++)
                {
                    var next = (index + 1) % before.Length;
                    if (Coincide(result.Points[index], result.Points[next]) && !Coincide(before[index], before[next]))
                        return new CadCorrectionRow(item, null, "校正会使线段长度归零");
                }
                return new CadCorrectionRow(item, result, result.Warning);
            }
            catch (ArgumentException error) { return new CadCorrectionRow(item, null, error.Message); }
        }

        private static bool Coincide(CorrectionPoint a, CorrectionPoint b) =>
            Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9 && Math.Abs(a.Z - b.Z) < 1e-9;
    }
}
