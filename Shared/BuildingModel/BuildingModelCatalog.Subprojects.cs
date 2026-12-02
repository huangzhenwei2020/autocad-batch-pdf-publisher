using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace BatchPdfPublisher.BuildingModel
{
    [DataContract]
    public sealed class BuildingSubproject
    {
        [DataMember] public string Id { get; set; } = Guid.NewGuid().ToString("N");
        [DataMember] public string Name { get; set; }
        [DataMember(EmitDefaultValue = false)] public string Number { get; set; }
        [DataMember(EmitDefaultValue = false)] public string ModelId { get; set; }
        [DataMember(EmitDefaultValue = false)] public string GroupId { get; set; }
        [DataMember(EmitDefaultValue = false)] public List<ProjectDrawingFloor> DrawingFloors { get; set; }

        public string DisplayName => string.IsNullOrWhiteSpace(Number) || SameNameAndNumber
            ? Name
            : Number + " · " + Name;

        private bool SameNameAndNumber => string.Equals(Name, Number, StringComparison.OrdinalIgnoreCase);

        public override string ToString() => DisplayName;
    }

    public static partial class BuildingModelCatalog
    {
        public static List<BuildingSubproject> Subprojects(string project, out int revision)
        {
            var index = Read(project);
            revision = index.SubprojectRevision;
            return index.Subprojects ?? new List<BuildingSubproject>();
        }

        public static string StairFloorSources(string project, string subprojectId)
        {
            var result = new List<StairSource>();
            if (!string.IsNullOrWhiteSpace(project))
            {
                var index = Read(project);
                foreach (var building in index.Subprojects ?? new List<BuildingSubproject>())
                {
                    if (building.ModelId == null || (subprojectId != null && !SameId(subprojectId, building.Id)))
                        continue;
                    var source = new StairSource { SubprojectId = building.Id, Name = building.Name,
                        Number = building.Number, ModelId = building.ModelId };
                    result.Add(source);
                    var entry = index.Models.FirstOrDefault(record => SameId(record.Id, building.ModelId));
                    if (entry == null) continue;
                    try
                    {
                        var model = BuildingModelJson.LoadModel(Resolve(project, entry.Path));
                        source.ModelName = model.Name;
                        source.Floors = model.Storeys.Select(floor => new StairSourceFloor
                        {
                            Id = floor.Id, Name = floor.Name, Elevation = floor.Elevation
                        }).OrderBy(floor => floor.Elevation).ToList();
                    }
                    catch (Exception error) when (error is IOException || error is SerializationException ||
                        error is InvalidOperationException || error is UnauthorizedAccessException)
                    {
                        source.Error = error.Message;
                    }
                }
            }
            using (var stream = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(List<StairSource>)).WriteObject(stream, result);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        [DataContract]
        private sealed class StairSource
        {
            [DataMember] public string SubprojectId { get; set; }
            [DataMember] public string Name { get; set; }
            [DataMember] public string Number { get; set; }
            [DataMember] public string ModelId { get; set; }
            [DataMember] public string ModelName { get; set; }
            [DataMember] public string Error { get; set; }
            [DataMember] public List<StairSourceFloor> Floors { get; set; }
        }

        [DataContract]
        private sealed class StairSourceFloor
        {
            [DataMember] public string Id { get; set; }
            [DataMember] public string Name { get; set; }
            [DataMember] public double Elevation { get; set; }
        }

        public static void SaveSubprojects(string project, int expectedRevision, IEnumerable<BuildingSubproject> subprojects)
        {
            SaveProjectStructure(project, expectedRevision, subprojects, null);
        }

        private static void SaveProjectStructure(string project, int expectedRevision, IEnumerable<BuildingSubproject> subprojects,
            ProjectDrawingWorkspace details)
        {
            var rows = subprojects.Select(row => new BuildingSubproject
            {
                Id = row.Id,
                Name = row.Name?.Trim(),
                Number = CleanOptional(row.Number),
                ModelId = CleanOptional(row.ModelId),
                GroupId = CleanOptional(row.GroupId),
                DrawingFloors = row.DrawingFloors?.Select(floor => new ProjectDrawingFloor { Id = floor.Id, Name = floor.Name.Trim() }).ToList()
            }).ToList();
            if (rows.Any(row => string.IsNullOrWhiteSpace(row.Name)))
                throw new ArgumentException("请填写子项目名称。");
            if (HasDuplicates(rows.Where(row => row.Number != null).Select(row => row.Number)))
                throw new ArgumentException("栋号重复，请为每栋楼填写不同的栋号。");
            if (HasDuplicates(rows.Where(row => row.ModelId != null).Select(row => row.ModelId)))
                throw new ArgumentException("同一个正式建筑模型只能绑定一个子项目。");
            if (InvalidSubprojects(rows))
                throw new ArgumentException("子项目标识或名称重复。使用相同名称时请填写不同栋号。");

            project = Path.GetFullPath(project);
            Update(project, index =>
            {
                if (index.SubprojectRevision != expectedRevision)
                    throw new IOException("子项目已在其他窗口修改，请关闭并重新打开后再编辑。");

                var changedBindings = rows.Where(row => row.ModelId != null &&
                    !(index.Subprojects?.Any(saved => SameId(saved.Id, row.Id) &&
                        SameId(saved.ModelId, row.ModelId)) ?? false)).ToList();
                if (changedBindings.Count > 0)
                {
                    var discovered = List(project, null, index);
                    foreach (var row in changedBindings)
                    {
                        var model = discovered.FirstOrDefault(entry => entry.Available && SameId(entry.Id, row.ModelId));
                        if (model == null)
                            throw new IOException("找不到「" + row.DisplayName + "」选择的正式模型，请重新选择。");
                        if (index.Models.Any(registered => SameId(registered.Id, model.Id)))
                            continue;
                        index.Models.Add(new BuildingModelCatalogRecord
                        {
                            Id = model.Id, Path = Store(project, model.ModelPath), Drawings = model.Drawings
                        });
                    }
                }
                index.Subprojects = rows;
                if (details != null)
                {
                    index.DrawingGroups = details.Groups;
                    index.DrawingFields = details.Fields;
                }
                index.SubprojectRevision++;
            });
        }

        private static bool SameId(string a, string b) =>
            string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static bool InvalidSubprojects(List<BuildingSubproject> rows)
        {
            return rows.Any(row => row == null || !Guid.TryParseExact(row.Id, "N", out _) ||
                       string.IsNullOrWhiteSpace(row.Name)) ||
                HasDuplicates(rows.Select(row => row.Id)) ||
                HasDuplicates(rows.Where(row => !string.IsNullOrWhiteSpace(row.Number)).Select(row => row.Number)) ||
                HasDuplicates(rows.Where(row => string.IsNullOrWhiteSpace(row.Number)).Select(row => row.Name)) ||
                HasDuplicates(rows.Where(row => !string.IsNullOrWhiteSpace(row.ModelId)).Select(row => row.ModelId));
        }

        private static bool HasDuplicates(IEnumerable<string> identifiers)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return identifiers.Any(value => !used.Add(value));
        }

        private static string CleanOptional(string value) =>
            string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
