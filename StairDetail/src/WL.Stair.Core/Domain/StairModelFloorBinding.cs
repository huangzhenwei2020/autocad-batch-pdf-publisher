using System;
using System.Collections.Generic;
using System.Linq;

namespace WL.Stair.Core.Domain
{
    public sealed class StairBuildingFloorSource
    {
        public string SubprojectId { get; set; }
        public string Name { get; set; }
        public string Number { get; set; }
        public string ModelId { get; set; }
        public string ModelName { get; set; }
        public string Error { get; set; }
        public List<StairModelFloor> Floors { get; set; }
        public string DisplayName => (string.IsNullOrWhiteSpace(Number) || Number == Name ? Name : Number + " · " + Name)
            + (string.IsNullOrWhiteSpace(ModelName) ? "" : " / " + ModelName);
    }

    public sealed class StairModelFloor
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public double Elevation { get; set; }
        public string DisplayName => Name + "  ·  " + Elevation.ToString("0.##") + " mm";
    }

    public sealed class StairModelFloorLink
    {
        public string StairFloorId { get; set; }
        public string ModelFloorId { get; set; }
        public string Name { get; set; }
        public double Elevation { get; set; }
    }

    public sealed class StairModelFloorBinding
    {
        public string SubprojectId { get; set; }
        public string BuildingName { get; set; }
        public string BuildingNumber { get; set; }
        public string ModelId { get; set; }
        public string ModelName { get; set; }
        public List<StairModelFloorLink> Floors { get; set; }

        public static List<StairFloorDefinition> ConnectedFloors(StairProjectDefinition project)
        {
            if (project.Storeys == null || project.Storeys.Count == 0)
                throw new InvalidOperationException("请先创建至少一个楼梯层段。");
            var ids = new List<string> { project.Storeys[0].LowerFloorId };
            foreach (var segment in project.Storeys)
            {
                if (!Same(ids[ids.Count - 1], segment.LowerFloorId))
                    throw new InvalidOperationException("楼梯层段的上下楼板必须依次连通。");
                ids.Add(segment.UpperFloorId);
            }
            if (ids.Distinct(StringComparer.OrdinalIgnoreCase).Count() != ids.Count)
                throw new InvalidOperationException("楼梯层段引用了重复楼板。");
            return ids.Select(id => project.Floors.FirstOrDefault(floor => Same(floor.Id, id))
                ?? throw new InvalidOperationException("找不到楼梯楼板 " + id + "。")).ToList();
        }

        public static StairModelFloorBinding Create(StairProjectDefinition project, StairBuildingFloorSource source,
            IReadOnlyList<StairModelFloor> chosen)
        {
            var slabs = ConnectedFloors(project);
            if (source?.Floors == null || chosen.Count != slabs.Count || chosen.Any(floor => floor == null))
                throw new InvalidOperationException("请为每块楼梯楼板选择正式模型楼层。");
            var checkedFloors = chosen.Select(floor => source.Floors.FirstOrDefault(value => Same(value.Id, floor.Id))
                ?? throw new InvalidOperationException("模型楼层已改变，请重新选择。")).ToList();
            var binding = new StairModelFloorBinding
            {
                SubprojectId = source.SubprojectId,
                ModelId = source.ModelId,
                ModelName = source.ModelName,
                BuildingName = source.Name,
                BuildingNumber = source.Number,
                Floors = checkedFloors.Select((floor, index) => new StairModelFloorLink
                {
                    StairFloorId = slabs[index].Id, ModelFloorId = floor.Id, Name = floor.Name, Elevation = floor.Elevation
                }).ToList()
            };
            binding.Validate(slabs);
            return binding;
        }

        public void Apply(StairProjectDefinition project)
        {
            var slabs = ConnectedFloors(project);
            var ordered = Validate(slabs);
            project.BaseElevation = ordered[0].Elevation;
            project.BasementStoreyCount = ordered.Take(ordered.Count - 1).TakeWhile(floor => floor.Elevation < -0.0001).Count();
            project.SubprojectName = BuildingName;
            project.BuildingNumber = BuildingNumber;
            for (var index = 0; index < slabs.Count; index++)
            {
                slabs[index].Name = ordered[index].Name;
                slabs[index].PlanFloorLabel = ordered[index].Name;
            }
            for (var index = 0; index < project.Storeys.Count; index++)
            {
                project.Storeys[index].Height = ordered[index + 1].Elevation - ordered[index].Elevation;
                project.Storeys[index].Name = ordered[index].Name + " 至 " + ordered[index + 1].Name;
            }
        }

        public void EnsureCurrent(StairBuildingFloorSource source)
        {
            if (source?.Floors == null || !Same(ModelId, source.ModelId) || !Same(SubprojectId, source.SubprojectId))
                throw new InvalidOperationException("正式模型已替换或不可用，请在「模型楼层」中重新确认绑定。");
            if (Floors.Any(link => !source.Floors.Any(floor => Same(floor.Id, link.ModelFloorId) &&
                floor.Name == link.Name && Math.Abs(floor.Elevation - link.Elevation) < 0.0001)) ||
                source.Name != BuildingName || source.Number != BuildingNumber || source.ModelName != ModelName)
                throw new InvalidOperationException("模型楼层的名称或标高已变化，请在「模型楼层」中刷新并校核。");
        }

        private List<StairModelFloorLink> Validate(IReadOnlyList<StairFloorDefinition> slabs)
        {
            if (Floors == null || Floors.Count != slabs.Count)
                throw new InvalidOperationException("楼梯楼板已调整，请重新对应模型楼层。");
            var ordered = slabs.Select(slab => Floors.SingleOrDefault(floor => Same(floor.StairFloorId, slab.Id))).ToList();
            if (ordered.Any(floor => floor == null || string.IsNullOrWhiteSpace(floor.ModelFloorId) ||
                double.IsNaN(floor.Elevation) || double.IsInfinity(floor.Elevation)) ||
                ordered.Select(floor => floor.ModelFloorId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != ordered.Count)
                throw new InvalidOperationException("模型楼层对应不完整，请重新选择。");
            for (var index = 1; index < ordered.Count; index++)
                if (ordered[index].Elevation - ordered[index - 1].Elevation <= 0.0001)
                    throw new InvalidOperationException("楼梯楼板的模型标高必须从下到上依次升高。");
            return ordered;
        }

        private static bool Same(string left, string right) =>
            !string.IsNullOrWhiteSpace(left) && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }
}
