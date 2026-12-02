using BatchPdfPublisher.BuildingModel;

namespace BatchPdfPublisher.Services
{
    public static class StairFloorSourceBridge
    {
        public static string Read(string projectName, string subprojectId)
        {
            var store = new PublishPlanStore();
            var project = store.GetActiveProject();
            if (project != null && !string.Equals(project.Name, projectName, System.StringComparison.OrdinalIgnoreCase))
                throw new System.InvalidOperationException("当前工程已切换，请重新打开楼梯大样。");
            return BuildingModelCatalog.StairFloorSources(store.GetProjectFolder(project), subprojectId);
        }
    }
}
