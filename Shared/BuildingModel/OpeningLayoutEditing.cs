using System;
using System.Collections.Generic;
using System.Linq;
using BatchPdfPublisher.Models;

namespace BatchPdfPublisher.BuildingModel
{
    public sealed class OpeningLayoutEditing
    {
        public List<DoorWindowLayoutCell> Cells { get; private set; }
        public double Width { get; private set; }
        public double Height { get; private set; }
        public double LastDividerCoordinate { get; private set; }
        private readonly Stack<string> _undo=new Stack<string>();
        private readonly Stack<string> _redo=new Stack<string>();
        public OpeningLayoutEditing(double width,double height,IEnumerable<DoorWindowLayoutCell> cells)
        {Width=width;Height=height;Cells=DoorWindowElevationGeometryBuilder.ParseCellLayout(DoorWindowElevationGeometryBuilder.SerializeCellLayout(cells));}
        public bool Edit(Action<List<DoorWindowLayoutCell>> action,out string error)
        {
            error=null;var original=DoorWindowElevationGeometryBuilder.SerializeCellLayout(Cells);
            var candidate=DoorWindowElevationGeometryBuilder.ParseCellLayout(original);
            try {action(candidate);DoorWindowElevationGeometryBuilder.ValidateCellLayout(candidate,Width,Height);
                var tolerance=.05;
                if(!candidate.Any(c=>!c.IsDeleted))throw new InvalidOperationException("至少要保留一个门窗面板。");
                if(candidate.Count==0 || Math.Abs(candidate.Min(c=>c.Left))>tolerance || Math.Abs(candidate.Max(c=>c.Right)-Width)>tolerance
                    || Math.Abs(candidate.Min(c=>c.Bottom))>tolerance || Math.Abs(candidate.Max(c=>c.Top)-Height)>tolerance)
                    throw new InvalidOperationException("分格只能移动内部中梃，门窗外边框尺寸不能改变。");
                if(candidate.Any(c=>new[]{c.Left,c.Right,c.Bottom,c.Top}.Any(v=>double.IsNaN(v)||double.IsInfinity(v))))throw new InvalidOperationException("分格尺寸无效。");
            }catch(Exception ex){error=ex.Message;return false;}
            if(original==DoorWindowElevationGeometryBuilder.SerializeCellLayout(candidate))return true;
            _undo.Push(original);_redo.Clear();Cells=candidate;return true;
        }
        public bool Undo(bool redo=false)
        {
            var source=redo ? _redo : _undo;var target=redo ? _undo : _redo;
            if(source.Count==0)return false;target.Push(DoorWindowElevationGeometryBuilder.SerializeCellLayout(Cells));
            Cells=DoorWindowElevationGeometryBuilder.ParseCellLayout(source.Pop());return true;
        }
        public bool Split(IEnumerable<int> indices,bool vertical,int count,out string error,bool glazeNewWindowCells=false)
        {
            var selected=new HashSet<int>(indices);count=Math.Max(2,Math.Min(20,count));
            return Edit(cells=> {
                var extra=new List<DoorWindowLayoutCell>();
                foreach(var index in selected.OrderByDescending(i=>i)) {
                    var c=cells[index];if(c.IsDeleted)continue;cells.RemoveAt(index);
                    for(var i=0;i<count;i++)extra.Add(new DoorWindowLayoutCell {
                        Left=vertical ? c.Left+(c.Right-c.Left)*i/count : c.Left,
                        Right=vertical ? c.Left+(c.Right-c.Left)*(i+1)/count : c.Right,
                        Bottom=vertical ? c.Bottom : c.Bottom+(c.Top-c.Bottom)*i/count,
                        Top=vertical ? c.Top : c.Bottom+(c.Top-c.Bottom)*(i+1)/count,
                        IsDoor=i==0 && c.IsDoor,
                        Material=glazeNewWindowCells && i>0 && c.IsDoor && (c.Material=="实板" || c.Material=="无") ? "玻璃" : c.Material,
                        Opening=c.Opening });
                }cells.AddRange(extra);
            },out error);
        }
        public bool Merge(IEnumerable<int> indices,out string error)
        {
            var selected=indices.Distinct().ToArray();
            return Edit(cells=> {
                if(selected.Length<2)throw new InvalidOperationException("请选择相邻面板后合并。");
                var group=selected.Select(i=>cells[i]).ToArray();
                var l=group.Min(c=>c.Left);var r=group.Max(c=>c.Right);var b=group.Min(c=>c.Bottom);var t=group.Max(c=>c.Top);
                if(group.Any(c=>c.IsDeleted) || Math.Abs((r-l)*(t-b)-group.Sum(c=>(c.Right-c.Left)*(c.Top-c.Bottom)))>.1)
                    throw new InvalidOperationException("只能合并能够组成完整矩形的相邻面板。");
                var first=group[0];foreach(var i in selected.OrderByDescending(i=>i))cells.RemoveAt(i);
                cells.Add(new DoorWindowLayoutCell {Left=l,Right=r,Bottom=b,Top=t,Opening=string.IsNullOrWhiteSpace(first.Opening) ? group.Select(c=>c.Opening).FirstOrDefault(x=>!string.IsNullOrWhiteSpace(x)) : first.Opening,
                    Material=string.IsNullOrWhiteSpace(first.Material) ? group.Select(c=>c.Material).FirstOrDefault(x=>!string.IsNullOrWhiteSpace(x)) : first.Material,IsDoor=group.Any(c=>c.IsDoor)});
            },out error);
        }
        public bool SetCellSize(int index,double width,double height,out string error)
        {
            error=null;if(index<0 || index>=Cells.Count || !Finite(width) || !Finite(height) || width<1 || height<1){error="请选择一格并输入有效尺寸。";return false;}
            var trial=new OpeningLayoutEditing(Width,Height,Cells);
            if(!trial.ResizeTrailingEdge(index,true,width,out error) || !trial.ResizeTrailingEdge(index,false,height,out error))return false;
            var cell=trial.Cells[index];
            if(Math.Abs(width-(cell.Right-cell.Left))>.001 || Math.Abs(height-(cell.Top-cell.Bottom))>.001)
            {error="输入尺寸超出中梃可调整范围，相邻分格须至少保留 50 mm。";return false;}
            return Edit(cells=>{cells.Clear();cells.AddRange(trial.Cells);},out error);
        }

        private bool ResizeTrailingEdge(int index, bool vertical, double size, out string error)
        {
            error = null;
            var cell = Cells[index];
            var currentSize = vertical ? cell.Right - cell.Left : cell.Top - cell.Bottom;
            if (Math.Abs(size - currentSize) <= .001) return true;

            var coordinate = vertical ? cell.Right : cell.Bottom;
            if (vertical ? coordinate >= Width - .05 : coordinate <= .05)
            {
                error = vertical ? "最右一格的宽度由左侧分格决定，请先调整左侧格宽。"
                    : "最下一格的高度由上侧分格决定，请先调整上侧格高。";
                return false;
            }

            var along = vertical ? (cell.Bottom + cell.Top) / 2 : (cell.Left + cell.Right) / 2;
            if (!TryGetDividerTravel(vertical, coordinate, along, out var start, out var end, out var lower, out var upper,
                out error, joinAtCrossings: false)) return false;

            // A spanning panel can make this edge inseparable from a higher-priority panel.
            if (Cells.Any(other => SharesDivider(other, vertical, coordinate, start, end)
                && (other.Top > cell.Top + .05 || (Math.Abs(other.Top - cell.Top) <= .05 && other.Left < cell.Left - .05))))
            {
                error = "此中梃与左侧或上方分格共用。请先调整靠左或靠上的分格，以保留已定尺寸。";
                return false;
            }
            var target = vertical ? cell.Left + size : cell.Top - size;
            if (target < lower - .001 || target > upper + .001)
            {
                error = "输入尺寸超出中梃可调整范围，相邻分格须至少保留 50 mm。";
                return false;
            }
            return MoveDividerEdges(vertical, coordinate, target, start, end, out error);
        }
        public bool Equalize(IEnumerable<int> indices,bool widths,out string error)
        {
            var selected=indices.Distinct().ToArray();
            return Edit(cells=>{
                if(selected.Length<2)throw new InvalidOperationException("请选择连续的多个面板。");
                var groups=widths ? selected.Select(i=>cells[i]).GroupBy(c=>c.Bottom.ToString("R")+":"+c.Top.ToString("R")) : selected.Select(i=>cells[i]).GroupBy(c=>c.Left.ToString("R")+":"+c.Right.ToString("R"));
                var changed=false;
                foreach(var group in groups.Where(g=>g.Count()>1)){
                    var ordered=(widths ? group.OrderBy(c=>c.Left) : group.OrderBy(c=>c.Bottom)).ToArray();
                    if(ordered.Any(c=>c.IsDeleted) || ordered.Skip(1).Where((c,i)=>Math.Abs((widths ? ordered[i].Right-c.Left : ordered[i].Top-c.Bottom))>.05).Any())continue;
                    var a=widths ? ordered[0].Left : ordered[0].Bottom;var b=widths ? ordered.Last().Right : ordered.Last().Top;
                    for(var i=0;i<ordered.Length;i++)if(widths){ordered[i].Left=a+(b-a)*i/ordered.Length;ordered[i].Right=a+(b-a)*(i+1)/ordered.Length;}
                        else{ordered[i].Bottom=a+(b-a)*i/ordered.Length;ordered[i].Top=a+(b-a)*(i+1)/ordered.Length;}
                    changed=true;
                }
                if(!changed)throw new InvalidOperationException("所选面板须在同一行或列连续排列。");
            },out error);
        }
        public bool Center(IEnumerable<int> indices,out string error)
        {
            var selected=new HashSet<int>(indices??Enumerable.Empty<int>());
            return Edit(cells=>{
                if(selected.Count==0||selected.Any(i=>i<0||i>=cells.Count))throw new InvalidOperationException("请选择需要居中的分格组。");
                var group=selected.Select(i=>cells[i]).ToArray();
                var left=group.Min(c=>c.Left);var right=group.Max(c=>c.Right);
                var bottom=group.Min(c=>c.Bottom);var top=group.Max(c=>c.Top);
                // A tiled rectangle may span several rows; its internal divisions move rigidly.
                if(group.Any(c=>c.IsDeleted)||Math.Abs((right-left)*(top-bottom)-group.Sum(c=>(c.Right-c.Left)*(c.Top-c.Bottom)))>.1)
                    throw new InvalidOperationException("请选择组成完整矩形的连续分格；上下多排可一起选中。");
                var side=(Width-(right-left))/2;
                if(side<50 || left<.05 || right>Width-.05)throw new InvalidOperationException("居中须在两侧保留可调整的邻格，至少 50 mm。");
                var neighbours=cells.Select((c,i)=>new{c,i}).Where(p=>!selected.Contains(p.i)&&p.c.Top>bottom+.05&&p.c.Bottom<top-.05).ToArray();
                if(neighbours.Any(p=>p.c.Bottom<bottom-.05||p.c.Top>top+.05))
                    throw new InvalidOperationException("所选组上下边界须与两侧邻格对齐，请补选相接的分格。");
                var leftSide=neighbours.Where(p=>p.c.Right<=left+.05).ToArray();
                var rightSide=neighbours.Where(p=>p.c.Left>=right-.05).ToArray();
                if(leftSide.Length+rightSide.Length!=neighbours.Length
                    ||Math.Abs(left*(top-bottom)-leftSide.Sum(p=>(p.c.Right-p.c.Left)*(p.c.Top-p.c.Bottom)))>.1
                    ||Math.Abs((Width-right)*(top-bottom)-rightSide.Sum(p=>(p.c.Right-p.c.Left)*(p.c.Top-p.c.Bottom)))>.1)
                    throw new InvalidOperationException("两侧须有完整相接的邻格，不能跨过缺口居中。");
                foreach(var pair in neighbours){
                    var c=pair.c;
                    if(c.Right<=left+.05){c.Left=c.Left/left*side;c.Right=c.Right/left*side;}
                    else if(c.Left>=right-.05){c.Left=side+right-left+(c.Left-right)/(Width-right)*side;c.Right=side+right-left+(c.Right-right)/(Width-right)*side;}
                }
                foreach(var c in group){c.Left+=side-left;c.Right+=side-left;}
            },out error);
        }
        public bool MoveDivider(bool vertical,double coordinate,double target,out string error,double? along=null,double snapStep=0)
        {
            error=null;
            if(!Finite(target)){error="外边框已固定，请调整内部中梃。";return false;}
            if(!TryGetDividerTravel(vertical,coordinate,along,out var start,out var end,out var lower,out var upper,out error))return false;
            if(snapStep>0){var snappedLower=Math.Ceiling(lower/snapStep)*snapStep;var snappedUpper=Math.Floor(upper/snapStep)*snapStep;
                target=Math.Round(target/snapStep,MidpointRounding.AwayFromZero)*snapStep;
                if(snappedLower<=snappedUpper){lower=snappedLower;upper=snappedUpper;}}
            target=Math.Max(lower,Math.Min(upper,target));
            LastDividerCoordinate=target;
            return MoveDividerEdges(vertical, coordinate, target, start, end, out error);
        }

        private bool MoveDividerEdges(bool vertical, double coordinate, double target, double start, double end, out string error)
        {
            return Edit(cells =>
            {
                foreach (var cell in cells.Where(value => SharesDivider(value, vertical, coordinate, start, end)))
                {
                    if (vertical)
                    {
                        if (Math.Abs(cell.Left - coordinate) < .05) cell.Left = target;
                        if (Math.Abs(cell.Right - coordinate) < .05) cell.Right = target;
                    }
                    else
                    {
                        if (Math.Abs(cell.Bottom - coordinate) < .05) cell.Bottom = target;
                        if (Math.Abs(cell.Top - coordinate) < .05) cell.Top = target;
                    }
                }
            }, out error);
        }

        private static bool SharesDivider(DoorWindowLayoutCell cell, bool vertical, double coordinate, double start, double end) =>
            vertical
                ? cell.Top > start + .05 && cell.Bottom < end - .05 && (Math.Abs(cell.Left - coordinate) < .05 || Math.Abs(cell.Right - coordinate) < .05)
                : cell.Right > start + .05 && cell.Left < end - .05 && (Math.Abs(cell.Bottom - coordinate) < .05 || Math.Abs(cell.Top - coordinate) < .05);

        internal bool TryGetDividerTravel(bool vertical, double coordinate, double? along,
            out double start, out double end, out double lower, out double upper, out string error, bool joinAtCrossings = true)
        {
            start = end = lower = upper = 0;
            error = null;
            if(!Finite(coordinate)||coordinate<=.05 || coordinate>=(vertical ? Width : Height)-.05){error="外边框已固定，请调整内部中梃。";return false;}
            var segments=Cells.Where(c=>vertical ? Math.Abs(c.Left-coordinate)<.05 || Math.Abs(c.Right-coordinate)<.05 : Math.Abs(c.Bottom-coordinate)<.05 || Math.Abs(c.Top-coordinate)<.05)
                .Select(c=>Tuple.Create(vertical ? c.Bottom : c.Left,vertical ? c.Top : c.Right)).ToList();
            var seed=segments.FirstOrDefault(s=>!along.HasValue || along.Value>=s.Item1-.05 && along.Value<=s.Item2+.05);
            if(seed==null){error="此处没有可调整的内部中梃。";return false;}
            var spanStart=seed.Item1;var spanEnd=seed.Item2;var changed=true;
            // Exact input stops at a crossing. Dragging still follows the continuous mullion.
            while (changed)
            {
                changed = false;
                foreach (var segment in segments)
                {
                    var connects = joinAtCrossings
                        ? segment.Item2 >= spanStart - .05 && segment.Item1 <= spanEnd + .05
                        : segment.Item2 > spanStart + .05 && segment.Item1 < spanEnd - .05;
                    if (!connects || (segment.Item1 >= spanStart && segment.Item2 <= spanEnd)) continue;
                    spanStart = Math.Min(spanStart, segment.Item1);
                    spanEnd = Math.Max(spanEnd, segment.Item2);
                    changed = true;
                }
            }
            var connected=Cells.Where(c=>vertical ? c.Top>spanStart+.05 && c.Bottom<spanEnd-.05 : c.Right>spanStart+.05 && c.Left<spanEnd-.05).ToArray();
            var before=connected.Where(c=>Math.Abs((vertical ? c.Right : c.Top)-coordinate)<.05).ToArray();
            var after=connected.Where(c=>Math.Abs((vertical ? c.Left : c.Bottom)-coordinate)<.05).ToArray();
            if(before.Length==0 || after.Length==0){error="外边框或开口边缘不能作为内部中梃移动。";return false;}
            start = spanStart;
            end = spanEnd;
            lower=before.Max(c=>vertical ? c.Left : c.Bottom)+50;
            upper=after.Min(c=>vertical ? c.Right : c.Top)-50;
            if(lower>upper){error="相邻分格须至少保留 50 mm。";return false;}
            return true;
        }
        private static bool Finite(double value)=>!double.IsNaN(value)&&!double.IsInfinity(value);
    }
}
