using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using Autodesk.AutoCAD.DatabaseServices;
using BatchPdfPublisher.BuildingModel;
using BatchPdfPublisher.Models;

namespace BatchPdfPublisher.Services
{
    internal sealed class FrameTitleAttribute
    {
        internal string Tag { get; set; }
        internal string Original { get; set; }
        internal bool Multiline { get; set; }

        internal static IReadOnlyList<FrameTitleAttribute> Read(BlockTableRecord definition, Transaction tr)
        {
            return definition.Cast<ObjectId>().Select(id => tr.GetObject(id, OpenMode.ForRead) as AttributeDefinition)
                .Where(value => value != null && !value.Constant && !string.IsNullOrWhiteSpace(value.Tag))
                .Select(value => new FrameTitleAttribute { Tag = value.Tag.Trim(), Original = value.TextString, Multiline = value.IsMTextAttributeDefinition })
                .GroupBy(value => value.Tag, StringComparer.OrdinalIgnoreCase).Select(group => group.First()).ToList();
        }
    }

    internal sealed class FrameProjectTitle
    {
        internal const string RecordKey = "WL_FRAME_PROJECT";
        internal ProjectProfile Project { get; }
        internal string Folder { get; }
        internal ProjectDrawingWorkspace Workspace { get; }
        internal List<ProjectDrawingScope> Scopes { get; }
        internal string MappingKey { get; }
        internal ProjectDrawingScope Scope { get; set; }
        internal Dictionary<string, string> ConfirmedTags { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, string> Values { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, string> Mappings { get; }

        internal FrameProjectTitle(FrameDefinition frame)
        {
            var store = new PublishPlanStore();
            Project = store.GetActiveProject();
            Folder = store.GetProjectFolder(Project);
            Workspace = BuildingModelCatalog.ReadProjectWorkspace(Folder);
            Scopes = ReadScopes(Folder, Workspace);
            MappingKey = ProjectSyncProjectionStore.ProjectId(Project) + "/" +
                (frame.IsCompanyFrame ? "company/" + frame.CompanyName + "/" : "project/") +
                (string.IsNullOrWhiteSpace(frame.RegistrationId) ? frame.BlockName.ToUpperInvariant() : frame.RegistrationId);
            Mappings = BuildingModelCatalog.ReadDrawingFrameMappings(Folder, MappingKey);
        }

        private static List<ProjectDrawingScope> ReadScopes(string folder, ProjectDrawingWorkspace workspace)
        {
            var models = workspace.Buildings.Any(building => building.ModelId != null)
                ? BuildingModelCatalog.List(folder) : new List<BuildingModelCatalogEntry>();
            return BuildingModelCatalog.BuildDrawingScopes(workspace, building =>
            {
                if (building.ModelId == null)
                    return (building.DrawingFloors ?? new List<ProjectDrawingFloor>())
                        .Select(floor => new StoreyModel { Id = floor.Id, Name = floor.Name }).ToList();
                var model = models.FirstOrDefault(item => item.Available && string.Equals(item.Id, building.ModelId, StringComparison.OrdinalIgnoreCase));
                if (model == null) return Array.Empty<StoreyModel>();
                try { return BuildingModelJson.LoadModel(model.ModelPath).Storeys.OrderBy(floor => floor.Elevation).ToList(); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is SerializationException)
                { return Array.Empty<StoreyModel>(); }
            });
        }

        internal void VerifyCurrent()
        {
            var store = new PublishPlanStore();
            var active = store.GetActiveProject();
            var currentFolder = store.GetProjectFolder(active);
            if (ProjectSyncProjectionStore.ProjectId(active) != ProjectSyncProjectionStore.ProjectId(Project)
                || !string.Equals(active.Name, Project.Name, StringComparison.Ordinal)
                || !string.Equals(currentFolder, Folder, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("当前工程已切换，请重新确认插框资料。");
            var current = BuildingModelCatalog.ReadProjectWorkspace(Folder);
            if (current.Revision != Workspace.Revision)
                throw new InvalidOperationException("项目资料已修改，请重新确认插框资料。");
            if (Scope.FloorId == null) return;
            var scopes = ReadScopes(Folder, current).Where(item => item.Building?.Id == Scope.Building.Id).ToList();
            if (!scopes.Any(item => item.FloorId == Scope.FloorId) ||
                (Scope.EndFloorId != null && !scopes.Any(item => item.FloorId == Scope.EndFloorId)))
                throw new InvalidOperationException("所选楼层已变化，请重新选择出图范围。");
        }

        internal void SaveMappings(Dictionary<string, string> draft)
        {
            VerifyCurrent();
            if (draft.Count == Mappings.Count && draft.All(pair =>
                Mappings.TryGetValue(pair.Key, out var value) && value == pair.Value)) return;
            BuildingModelCatalog.SaveDrawingFrameMappings(Folder, MappingKey, Workspace.Revision, Mappings, draft);
            Mappings.Clear();
            foreach (var pair in draft) Mappings.Add(pair.Key, pair.Value);
        }

        internal string TagFor(ProjectDrawingField field, FrameDefinition frame, IReadOnlyList<FrameTitleAttribute> attributes)
        {
            return Mappings.TryGetValue(field.Id, out var tag) ? tag : AutoTag(field, frame, attributes);
        }

        internal bool Apply(AttributeReference attribute, string tag)
        {
            if (!Values.TryGetValue(tag, out var text)) return false;
            if ((attribute.IsMTextAttribute ? "multiline" : "single") != ConfirmedTags[tag])
                throw new InvalidOperationException("图框模板属性已变化，请刷新图框预览。");
            if (attribute.IsMTextAttribute)
            {
                using (var multiline = attribute.MTextAttribute)
                {
                    multiline.Contents = text.Replace("\\", "\\\\").Replace("{", "\\{").Replace("}", "\\}")
                        .Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\\P");
                    attribute.MTextAttribute = multiline;
                }
            }
            else attribute.TextString = text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
            return true;
        }

        internal void VerifyAttributes(BlockTableRecord definition, Transaction transaction)
        {
            if (ConfirmedTags.Count == 0) return;
            var attributes = FrameTitleAttribute.Read(definition, transaction)
                .ToDictionary(item => item.Tag, StringComparer.OrdinalIgnoreCase);
            if (ConfirmedTags.Any(pair => !attributes.TryGetValue(pair.Key, out var item)
                || (item.Multiline ? "multiline" : "single") != pair.Value))
                throw new InvalidOperationException("图框模板属性已变化，请刷新图框预览。");
        }

        internal void Write(BlockReference reference, Transaction tr)
        {
            reference.CreateExtensionDictionary();
            var dictionary = (DBDictionary)tr.GetObject(reference.ExtensionDictionary, OpenMode.ForWrite);
            var record = new Xrecord();
            dictionary.SetAt(RecordKey, record);
            tr.AddNewlyCreatedDBObject(record, true);
            using (var stream = new MemoryStream())
            {
                var value = new FrameProjectPlacement
                {
                    ProjectId = ProjectSyncProjectionStore.ProjectId(Project), SubprojectId = Scope.Group?.Id,
                    BuildingId = Scope.Building?.Id, ModelId = Scope.Building?.ModelId,
                    FloorId = Scope.FloorId, EndFloorId = Scope.EndFloorId
                };
                new DataContractJsonSerializer(typeof(FrameProjectPlacement)).WriteObject(stream, value);
                var bytes = stream.ToArray();
                var chunks = Enumerable.Range(0, (bytes.Length + 126) / 127)
                    .Select(index => new TypedValue((int)DxfCode.BinaryChunk, bytes.Skip(index * 127).Take(127).ToArray())).ToArray();
                using (var data = new ResultBuffer(chunks)) record.Data = data;
            }
        }

        internal static string AutoTag(ProjectDrawingField field, FrameDefinition frame, IEnumerable<FrameTitleAttribute> choices)
        {
            string[] aliases;
            switch (field.Id)
            {
                case ProjectDrawingField.ProjectNameId:
                    aliases = new[] { "工程名称", "项目名称", "PROJECTNAME", "PROJECT_NAME", "工程名" }; break;
                case ProjectDrawingField.OwnerId:
                    aliases = new[] { "建设单位", "业主", "建设方", "业主单位", "OWNER", "CLIENT" }; break;
                case ProjectDrawingField.SubprojectNameId:
                    var configured = choices.FirstOrDefault(item => string.Equals(item.Tag, frame.BuildingAttributeTag, StringComparison.OrdinalIgnoreCase));
                    if (configured != null) return configured.Tag;
                    aliases = new[] { "子项目名称", "子项目", "SUBPROJECT", "SUBPROJECTNAME", "SUBPROJECT_NAME" }; break;
                default: aliases = new[] { field.Name }; break;
            }
            var candidates = choices.Where(choice => aliases.Contains(choice.Tag, StringComparer.OrdinalIgnoreCase)).Take(2).ToList();
            return candidates.Count == 1 ? candidates[0].Tag : null;
        }

        [DataContract]
        private sealed class FrameProjectPlacement
        {
            [DataMember] public string ProjectId { get; set; }
            [DataMember(EmitDefaultValue = false)] public string SubprojectId { get; set; }
            [DataMember(EmitDefaultValue = false)] public string BuildingId { get; set; }
            [DataMember(EmitDefaultValue = false)] public string ModelId { get; set; }
            [DataMember(EmitDefaultValue = false)] public string FloorId { get; set; }
            [DataMember(EmitDefaultValue = false)] public string EndFloorId { get; set; }
        }
    }
}
