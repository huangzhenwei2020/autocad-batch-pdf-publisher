using System;
using System.Collections.Generic;
using System.Linq;

namespace BatchPdfPublisher.Services
{
    /// <summary>
    /// 全部用户可见功能的唯一登记表。Ribbon、经典菜单和快捷键设置窗口都从这里读取，
    /// 新功能只要登记一次，就会自动出现在三个入口中。
    /// </summary>
    public static class FeatureRegistry
    {
        private static readonly FeatureDefinition[] FixedItems =
        {
            // 参数依次为：id、完整名称、内部命令、默认快捷键、分组、图标字、说明、外置命令、四字简称。
            // 图标字是功能区色块上那个白字；四字简称用于功能区按钮（网格排版要求等宽），
            // 菜单栏、悬停提示和快捷键设置页仍显示完整名称，信息不丢。
            F("publisher", "批量 PDF 面板", "BPP", "BPP", "图纸与发布", "打", "打开工程 DWG 管理、图框扫描和批量 PDF 发布面板。", null, "批量打印"),
            F("project_management", "项目管理", "WLPROJECT", "XMGL", "图纸与发布", "项", "独立管理项目资料、图框类目、子项目及楼层。", null, "项目管理"),
            F("frame", "创建图框", "TKK", "TKK", "图纸与发布", "框", "创建标准图框，或选择已登记图框并按指定比例插入。", null, "创建图框"),
            F("catalog", "插入目录", "ML1", "ML1", "图纸与发布", "目", "根据当前工程图纸顺序生成目录表并插入 CAD。", null, "插入目录"),
            F("attribute_batch", "批量改属性", "BPPATTR", "SBB", "图块与属性", "属", "框选不同类型的属性图块，按坐标排序、批量递增并写入同一属性标记。", null, "批改属性"),
            F("attribute_definition", "属性定义编辑", "BPPATTDEF", "BPA", "图块与属性", "定", "拾取图块后修改图块名称、属性 TAG、默认内容、字体、字高、宽度和对齐方式。", null, "属性定义"),
            F("external_cad_library", "外部 CAD 图库", "WLEXTERNALLIB", "AAA", "图块与属性", "库", "把图块或框选对象收录到自选文件夹，支持单项插入和批量图框排版。", "AAA", "外部图库"),
            F("architecture_spec", "建筑设计说明", "WLJZSM", "JZSM", "建筑工具", "说", "打开万落建筑工具中的建筑设计说明助手。", "JZSM", "建筑说明"),
            F("cad_table_xlsx", "CAD表格编辑/Excel", "WLCAD2XLSX", "CE", "建筑工具", "表", "拾取线框、文字或现有 CAD 表格进行编辑，可导出 Excel 或重新插入 CAD。", "CE", "表格编辑"),
            F("stair_detail", "楼梯大样", "WLLTDY", "LTDY", "建筑工具", "梯", "打开楼梯构件编辑器，按楼层、梯段和构造参数一键生成楼梯大样。", "LTDY", "楼梯大样"),
            F("drafting_standard", "制图标准", "BZS", "BZS", "制图与标注", "标", "检查并补齐万落工具共用的图层、文字样式和标注样式。", null, "制图标准"),
            F("layer_assignment", "归层", "GL", "GL", "图层工具", "层", "把所选对象归到指定图层，可同时把颜色、线型、线宽设为随层，并处理块属性。", null, "对象归层"),
            F("drawing_scale", "比例管理", "BL1", "BL1", "制图与标注", "比", "把所选对象转换到指定图纸比例，并同步普通 CAD 与天正标注。", null, "比例管理"),
            F("line_correction", "线条校正", "WLLINECORRECT", "XTJZ", "制图与标注", "直", "按角度容差将直线和多段线逐段校正为水平或垂直，以线段中点为基点，保持公共顶点连接；可将顶点 Z 归零。", null, "线条校正"),
            F("dimension_edit", "连续尺寸编辑", "WLDIMEDIT", null, "制图与标注", "尺", "进入尺寸编辑模式：原生直线尺寸增补、零段合并和整串移动；支持斜向尺寸。", null, "尺寸编辑"),
            F("door_window", "门窗立面", "MCLM", "MCLM", "建筑工具", "窗", "读取门窗表，校验编号和洞口尺寸，并批量设置门窗立面分格与开启参数。", null, "门窗立面"),
            F("door_window_pick", "框选新建门窗", "WLMCXJ", "MCXJ", "建筑工具", "框", "框选洞口两角确定宽高，编辑分格后在原位生成单樘门窗立面。", null, "框选门窗"),
            F("detail_layout", "大样排版", "WLDYLAYOUT", "DYPB", "建筑工具", "排", "逐个框选大样并自动计算边界，在登记图框中拖拽排序和分页排版。", null, "大样排版"),
            F("line_vision", "图像转 CAD", "LINEVISION", "TXC", "建筑工具", "绘", "识别建筑线稿、扫描图或截图中的线条，预览确认后生成可编辑 CAD 图元。", "TXC", "图像转绘"),
            F("room_rename", "房间改名", "FJGM", "FJGM", "建筑工具", "房", "以一个天正房间为样板，批量修改匹配房间的名称。", null, "房间改名"),
            F("room_statistics", "房间统计", "FJTJ", "FJTJ", "建筑工具", "房", "框选天正房间，按名称及面积统计数量，生成房间统计表。", null, "房间统计"),
            F("room_statistics_summary", "房间统计汇总", "FJHZ", "FJHZ", "建筑工具", "总", "框选已有房间统计表，筛选房间名称并汇总数量和数量占比，不统计面积。", null, "房间汇总"),
            F("shortcut_settings", "快捷键设置", "WLHOTKEYS", "KJJPZ", "系统设置", "键", "统一查看、修改和恢复万落建筑工具的快捷键。", null, "快捷设置"),
            F("menubar", "菜单栏开关", "WLMENUBAR", "CDL", "系统设置", "菜", "显示或隐藏 AutoCAD 经典菜单栏；从隐藏切回显示时会自动把万落建筑工具下拉菜单挂回菜单栏。", null, "菜单开关"),
            F("cloud_sync", "云同步", "WLCLOUDSYNC", "YTB", "系统设置", "云", "同步通用配置、跨项目方案库、图框模板和项目文件，并保留冲突副本与历史版本。", null, "云端同步"),
            // 建筑模型（P0）：模型与投影在独立程序里，CAD 只留"提取图纸 / 落图"两个搬运工。
            // 详见 docs\建筑模型与立面剖面生成-开发计划.md。
            F("building_export", "提取图纸给模型", "TQTZ", "TQTZ", "建筑模型", "提", "把当前图纸的墙线、门窗块与图层信息导出成中间文件，交给万落建筑模型程序去建模。", null, "提取图纸"),
            F("building_place_view", "模型视图落图", "LTTZ", "LTTZ", "建筑模型", "落", "读取万落建筑模型程序生成的视图文件（立面/剖面），按制图标准把线、文字与填充画进当前图纸。", null, "视图落图"),
            F("building_opening_types", "导出门窗类型库", "TQLX", "TQLX", "建筑模型", "型", "把当前项目的门窗参数与立面做法模板导出成类型库文件，供万落建筑模型程序放门窗时直接选用。", null, "导出类型"),
            F("building_open_studio", "打开建模程序", "JZMX", "JZMX", "建筑模型", "模", "启动新版万落建筑模型程序并载入当前项目：在三维视口选择构件、修改墙与门窗参数，保存并生成 CAD 视图，再用 LTTZ 落图。", null, "建筑模型"),
            F("building_component_library", "图库", "WLLIBRARY", "TK", "建筑模型", "库", "按门、窗类别选择 CAD 平面块，填写基点、洞口尺寸及 X/Y 方向并导出原生矢量符号。", null, "图库")
        };

        /// <summary>固定功能。图层命令由 <see cref="All"/> 动态合成，不写在这里。</summary>
        internal static IReadOnlyList<FeatureDefinition> Items { get { return FixedItems; } }

        /// <summary>
        /// 全部用户可见功能 = 固定功能 + **每图层直达归层命令**。
        ///
        /// 图层命令来自 LayerShortcutStore：只有在图层表里填了快捷键的图层才会出现。
        /// 因为是同一个列表，Ribbon、经典菜单与快捷键设置页会自动三处同步——
        /// 这就是"统一界面控制"与"每个图层有自己的命令"同时成立的方式，
        /// 不存在两个界面各维护一份而不同步的可能。
        ///
        /// 注意：图层命令统一使用内部命令 GL，所以发布期校验
        /// （Build-Release.ps1 要求登记表命令必须在 Commands.cs 注册）依然通过。
        /// </summary>
        public static IReadOnlyList<FeatureDefinition> All
        {
            get
            {
                var shortcuts = LayerShortcutStore.Load();
                if (shortcuts.Count == 0) return FixedItems;
                // 图层名来自制图标准，读一次盘给所有图层共用：LayerNameFor 每次调用都会
                // LoadProfile()，逐个调用等于每个图层重读一遍标准文件。
                DraftingStandardProfile profile = null;
                try { profile = DraftingStandardService.LoadProfile(); }
                catch { }
                var items = new List<FeatureDefinition>(FixedItems);
                foreach (var pair in shortcuts)
                {
                    // 逐个图层兜异常：早先是在循环外 catch 整个列表，一个图层读不出名字
                    // 就会把**所有**图层直达命令一起吞掉，用户只看到"快捷键没反应"。
                    try
                    {
                        var role = DraftingLayerRoles.Find(pair.Key);
                        var group = role == null ? "图层工具" : "图层工具-" + role.Group;
                        var name = DraftingStandardService.LayerNameFor(pair.Key, profile);
                        items.Add(new FeatureDefinition(
                            LayerFeatureId(pair.Key),
                            "归层 → " + name,
                            "GL",
                            pair.Value,
                            group,
                            "standard",
                            "把所选对象直接归到“" + name + "”图层。",
                            null,
                            LayerLispInvocation(name)));
                    }
                    catch { }
                }
                return items;
            }
        }

        /// <summary>本会话里已生成的图层直达命令，形如 <c>DOO→WL-门窗-门</c>，供日志与自检使用。</summary>
        public static IList<string> DescribeLayerCommands()
        {
            var result = new List<string>();
            foreach (var feature in All)
            {
                string layerKey;
                if (TryGetLayerKey(feature.Id, out layerKey)) result.Add(feature.DefaultShortcut + "→" + feature.Name.Replace("归层 → ", string.Empty));
            }
            return result;
        }

        public static FeatureDefinition Find(string id)
        {
            return All.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>图层命令的功能 id，与快捷键文件、设置界面共用同一约定。</summary>
        public static string LayerFeatureId(string layerKey)
        {
            return LayerFeatureIds.For(layerKey);
        }

        /// <summary>图层键是否属于动态合成的图层命令。</summary>
        public static bool TryGetLayerKey(string featureId, out string layerKey)
        {
            return LayerFeatureIds.TryParse(featureId, out layerKey);
        }

        /// <summary>
        /// 图层直达命令的 AutoLISP 调用。文本由 <see cref="LayerCommandLisp"/> 生成
        /// （纯逻辑，离线可断言）；GL 拿到目标图层就直接归层、不弹对话框
        /// （见 Commands.AssignSelectedToLayer）。
        /// 这样任意数量的图层共用**一个** [CommandMethod]，无需为每个图层注册命令。
        /// </summary>
        private static string LayerLispInvocation(string layerName)
        {
            return LayerCommandLisp.Build(layerName);
        }

        internal const string LayerEnvironmentVariable = LayerCommandLisp.EnvironmentVariable;

        private static FeatureDefinition F(string id, string name, string command, string shortcut, string group, string icon, string description, string nativeCommand = null, string shortName = null)
        {
            return new FeatureDefinition(id, name, command, shortcut, group, icon, description, nativeCommand, null, shortName);
        }
    }
}
