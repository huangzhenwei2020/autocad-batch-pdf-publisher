using BatchPdfPublisher.Services;

namespace BatchPdfPublisher.Models
{
    public sealed class FrameDefinition
    {
        public string RegistrationId { get; set; }
        public string BlockName { get; set; }
        public System.Collections.Generic.List<string> PreviousBlockNames { get; set; }

        internal bool MatchesBlockName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            if (string.Equals(BlockName, name, System.StringComparison.OrdinalIgnoreCase)) return true;
            return PreviousBlockNames?.Exists(previous => string.Equals(previous, name, System.StringComparison.OrdinalIgnoreCase)) == true;
        }
        /// <summary>相对于“用户配置文件”的便携图框模板路径。</summary>
        public string TemplateRelativePath { get; set; }
        public string TemplateSourceDrawingPath { get; set; }
        public string AttributeTagSignature { get; set; }
        public string DefinitionSignature { get; set; }
        public double ReferenceAspectRatio { get; set; }
        public string PaperSize { get; set; }
        public string Extension { get; set; }
        public string PaperOrientation { get; set; }
        public string Note { get; set; }
        public string BuildingAttributeTag { get; set; }
        public string SheetNumberAttributeTag { get; set; }
        public string PageNumberAttributeTag { get; set; }
        public string SheetNameAttributeTag { get; set; }
        public string PrintScaleAttributeTag { get; set; }
        public string DefaultBuilding { get; set; }
        public string DefaultSheetNumber { get; set; }
        public string DefaultPageNumber { get; set; }
        public string DefaultSheetName { get; set; }
        public string DefaultPrintScale { get; set; }
        public bool HasLayoutRange { get; set; }
        public double LayoutLeftMargin { get; set; }
        public double LayoutRightMargin { get; set; }
        public double LayoutTopMargin { get; set; }
        public double LayoutBottomMargin { get; set; }

        internal bool IsCompanyFrame { get; set; }
        internal string CompanyName { get; set; }

        public string SelectionName => IsCompanyFrame ? (CompanyName + " · " + DisplayName) : DisplayName;
        public string FrameListName => IsCompanyFrame ? CompanyName + " · " + BlockName : BlockName;

        internal FrameDefinition Copy() => (FrameDefinition)MemberwiseClone();

        public string PaperDisplay => string.IsNullOrWhiteSpace(Extension) ? PaperSize : PaperSize + "+" + PaperSizeCatalog.NormalizeExtension(Extension);
        public string DisplayName
        {
            get
            {
                var paper = PaperDisplay ?? string.Empty;
                var block = BlockName ?? string.Empty;
                if (string.IsNullOrWhiteSpace(paper)) return block;
                if (string.IsNullOrWhiteSpace(block)) return paper;
                return paper + "（" + block + "）";
            }
        }
    }

    public static class FramePageNumber
    {
        public static readonly string[] Tags = { "序号", "页码", "图纸序号", "图纸页码", "PAGE", "PAGENO", "PAGE_NO", "PAGENUMBER", "PAGE_NUMBER", "SHEETINDEX", "SHEET_INDEX", "INDEX", "NO" };

        public static string FindTag(System.Collections.Generic.IEnumerable<string> tags)
        {
            var available = new System.Collections.Generic.List<string>(tags);
            foreach (var alias in Tags)
                foreach (var tag in available)
                    if (string.Equals(Normalize(tag), Normalize(alias), System.StringComparison.OrdinalIgnoreCase)) return tag;
            return null;
        }

        private static string Normalize(string value)
        {
            return new string(System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(value ?? string.Empty, char.IsLetterOrDigit)));
        }
    }
}
