using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;

namespace BatchPdfPublisher.BuildingModel
{
    public enum ProjectDrawingSource { Manual, Project, Subproject, Building, Floor }

    [DataContract]
    public sealed class ProjectDrawingGroup
    {
        [DataMember] public string Id { get; set; } = Guid.NewGuid().ToString("N");
        [DataMember] public string Name { get; set; }
    }

    [DataContract]
    public sealed class ProjectDrawingFloor
    {
        [DataMember] public string Id { get; set; } = Guid.NewGuid().ToString("N");
        [DataMember] public string Name { get; set; }
    }

    [DataContract]
    public sealed class ProjectDrawingField
    {
        public const string ProjectNameId = "project-name";
        public const string OwnerId = "owner";
        public const string SubprojectNameId = "subproject-name";

        [DataMember] public string Id { get; set; } = Guid.NewGuid().ToString("N");
        [DataMember] public string Name { get; set; }
        [DataMember] public ProjectDrawingSource Source { get; set; }
        [DataMember(EmitDefaultValue = false)] public string Text { get; set; }
        [DataMember(EmitDefaultValue = false)] public Dictionary<string, string> Overrides { get; set; }

        public ProjectDrawingField Copy() => new ProjectDrawingField
        {
            Id = Id, Name = Name, Source = Source, Text = Text,
            Overrides = Overrides == null ? null : new Dictionary<string, string>(Overrides, StringComparer.OrdinalIgnoreCase)
        };

        public string Read(string projectName, ProjectDrawingScope scope)
        {
            var key = scope?.Key(Source);
            if (key != null && Overrides != null && Overrides.TryGetValue(key, out var chosen))
                return chosen;
            return (key == null ? Text ?? scope?.Default(Source) : scope.Default(Source) ?? Text)
                ?? (Source == ProjectDrawingSource.Project ? projectName : string.Empty);
        }

        public void Write(ProjectDrawingScope scope, string value)
        {
            var key = scope?.Key(Source);
            if (key == null) { Text = string.IsNullOrEmpty(value) ? null : value; return; }
            if (string.IsNullOrEmpty(value)) { Overrides?.Remove(key); return; }
            if (Overrides == null) Overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Overrides[key] = value;
        }
    }

    public sealed class ProjectDrawingScope
    {
        public string Caption { get; set; }
        public ProjectDrawingGroup Group { get; set; }
        public BuildingSubproject Building { get; set; }
        public string FloorId { get; set; }
        public string FloorName { get; set; }
        public string EndFloorId { get; set; }
        public string Identity => Key(ProjectDrawingSource.Floor) ?? Key(ProjectDrawingSource.Building)
            ?? Key(ProjectDrawingSource.Subproject) ?? "";

        internal string Key(ProjectDrawingSource source)
        {
            switch (source)
            {
                case ProjectDrawingSource.Subproject: return Group == null ? null : "s/" + Group.Id;
                case ProjectDrawingSource.Building: return Building == null ? null : "b/" + Building.Id;
                case ProjectDrawingSource.Floor:
                    return FloorId == null || Building == null ? null :
                        "f/" + Building.Id + "/" + (Building.ModelId ?? "") + "/" + FloorId
                        + (EndFloorId == null ? "" : "/to/" + EndFloorId);
                default: return null;
            }
        }

        internal string Default(ProjectDrawingSource source)
        {
            switch (source)
            {
                case ProjectDrawingSource.Subproject: return Group?.Name;
                case ProjectDrawingSource.Building: return Building?.DisplayName;
                case ProjectDrawingSource.Floor: return FloorName;
                default: return null;
            }
        }
    }

    public sealed class ProjectDrawingWorkspace
    {
        public int Revision { get; set; }
        public List<ProjectDrawingGroup> Groups { get; set; }
        public List<BuildingSubproject> Buildings { get; set; }
        public List<ProjectDrawingField> Fields { get; set; }
    }

    public static partial class BuildingModelCatalog
    {
        public static List<ProjectDrawingScope> BuildDrawingScopes(ProjectDrawingWorkspace workspace,
            Func<BuildingSubproject, IReadOnlyList<StoreyModel>> loadFloors)
        {
            var entries = new List<ProjectDrawingScope> { new ProjectDrawingScope { Caption = "工程总图" } };
            foreach (var group in workspace.Groups)
            {
                entries.Add(new ProjectDrawingScope { Caption = group.Name, Group = group });
                foreach (var building in workspace.Buildings.Where(item => SameId(item.GroupId, group.Id)))
                {
                    var caption = group.Name + " / " + building.DisplayName;
                    entries.Add(new ProjectDrawingScope { Caption = caption, Group = group, Building = building });
                    entries.AddRange(loadFloors(building).Select(floor => new ProjectDrawingScope
                    {
                        Caption = caption + " / " + floor.Name, Group = group, Building = building,
                        FloorId = floor.Id, FloorName = floor.Name
                    }));
                }
            }
            return entries;
        }

        public static Dictionary<string, string> ReadDrawingFrameMappings(string folder, string key)
        {
            var index = Read(folder);
            return index.DrawingFrameMappings != null && index.DrawingFrameMappings.TryGetValue(key, out var mapping)
                ? new Dictionary<string, string>(mapping, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public static void SaveDrawingFrameMappings(string folder, string key, int revision,
            IDictionary<string, string> original, IDictionary<string, string> mapping)
        {
            Update(folder, index =>
            {
                if (index.SubprojectRevision != revision)
                    throw new System.IO.IOException("项目资料已修改，请重新打开插框设置。");
                if (index.DrawingFrameMappings == null)
                    index.DrawingFrameMappings = new Dictionary<string, Dictionary<string, string>>();
                index.DrawingFrameMappings.TryGetValue(key, out var current);
                if ((current?.Count ?? 0) != original.Count || original.Any(pair =>
                    !current.TryGetValue(pair.Key, out var tag) || tag != pair.Value))
                    throw new System.IO.IOException("图框属性对应已修改，请重新打开插框设置。");
                if (mapping.Count == 0) index.DrawingFrameMappings.Remove(key);
                else index.DrawingFrameMappings[key] = new Dictionary<string, string>(mapping);
            });
        }

        public static ProjectDrawingWorkspace ReadProjectWorkspace(string folder)
        {
            var index = Read(folder);
            var groups = index.DrawingGroups ?? new List<ProjectDrawingGroup>();
            var buildings = index.Subprojects ?? new List<BuildingSubproject>();
            foreach (var building in buildings)
            {
                if (groups.Any(group => SameId(group.Id, building.GroupId))) continue;
                building.GroupId = building.Id;
                if (!groups.Any(group => SameId(group.Id, building.Id)))
                    groups.Add(new ProjectDrawingGroup { Id = building.Id, Name = building.Name });
            }
            return new ProjectDrawingWorkspace
            {
                Revision = index.SubprojectRevision, Groups = groups, Buildings = buildings,
                Fields = index.DrawingFields ?? new List<ProjectDrawingField>
                {
                    new ProjectDrawingField { Id = ProjectDrawingField.ProjectNameId, Name = "工程名称", Source = ProjectDrawingSource.Project },
                    new ProjectDrawingField { Id = ProjectDrawingField.OwnerId, Name = "建设单位" },
                    new ProjectDrawingField { Id = ProjectDrawingField.SubprojectNameId, Name = "子项目名称", Source = ProjectDrawingSource.Subproject }
                }
            };
        }

        public static void SaveProjectWorkspace(string folder, ProjectDrawingWorkspace workspace)
        {
            if (workspace.Groups.Any(group => string.IsNullOrWhiteSpace(group.Name) || !Guid.TryParseExact(group.Id, "N", out _))
                || HasDuplicates(workspace.Groups.Select(group => group.Id))
                || workspace.Buildings.Any(building => !workspace.Groups.Any(group => SameId(group.Id, building.GroupId))))
                throw new ArgumentException("请填写子项目名称并确认每栋楼的所属子项目。");
            foreach (var building in workspace.Buildings)
            {
                if (building.DrawingFloors != null && (building.DrawingFloors.Any(floor =>
                    string.IsNullOrWhiteSpace(floor.Name) || !Guid.TryParseExact(floor.Id, "N", out _))
                    || HasDuplicates(building.DrawingFloors.Select(floor => floor.Id))))
                    throw new ArgumentException("请填写「" + building.DisplayName + "」的楼层名称。");
            }
            if (workspace.Fields.Any(field => string.IsNullOrWhiteSpace(field.Name) || string.IsNullOrWhiteSpace(field.Id)
                || !Enum.IsDefined(typeof(ProjectDrawingSource), field.Source))
                || HasDuplicates(workspace.Fields.Select(field => field.Id))
                || HasDuplicates(workspace.Fields.Select(field => field.Name.Trim())))
                throw new ArgumentException("图框类目名称不能为空或重复。");

            foreach (var group in workspace.Groups) group.Name = group.Name.Trim();
            foreach (var field in workspace.Fields) field.Name = field.Name.Trim();
            SaveProjectStructure(folder, workspace.Revision, workspace.Buildings, workspace);
            workspace.Revision++;
        }
    }
}
