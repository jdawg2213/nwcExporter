using System.Reflection;
using Autodesk.Revit.UI;

namespace NwcExporter
{
    /// <summary>Adds a "BIM Tools" ribbon tab with the Export NWC button.</summary>
    public class App : IExternalApplication
    {
        private const string TabName = "BIM Tools";

        public Result OnStartup(UIControlledApplication application)
        {
            try { application.CreateRibbonTab(TabName); }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { /* tab already exists */ }

            RibbonPanel panel = application.CreateRibbonPanel(TabName, "Coordination");

            var button = new PushButtonData(
                "NwcExport",
                "Export\nNWC",
                Assembly.GetExecutingAssembly().Location,
                typeof(ExportNwcCommand).FullName)
            {
                ToolTip = "Export selected 3D views to NWC files named after each view.",
                LongDescription = "Pick 3D views and a folder. Each view is exported as <View Name>.nwc. " +
                                  "Your selection and folder are remembered per project."
            };

            panel.AddItem(button);
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application) => Result.Succeeded;
    }
}
