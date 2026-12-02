using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using TaskDialog = Autodesk.Revit.UI.TaskDialog; // .NET 8 WinForms also has a TaskDialog

namespace NwcExporter
{
    [Transaction(TransactionMode.ReadOnly)]
    public class ExportNwcCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            Document doc = commandData.Application.ActiveUIDocument?.Document;
            if (doc == null || doc.IsFamilyDocument)
            {
                TaskDialog.Show("NWC Exporter", "Open a project model first.");
                return Result.Cancelled;
            }

            if (!OptionalFunctionalityUtils.IsNavisworksExporterAvailable())
            {
                TaskDialog.Show("NWC Exporter",
                    "The Navisworks NWC exporter for this Revit version isn't installed.\n\n" +
                    "Install \"Navisworks NWC Export Utility\" from your Autodesk account, then try again.");
                return Result.Cancelled;
            }

            List<View3D> views = new FilteredElementCollector(doc)
                .OfClass(typeof(View3D))
                .Cast<View3D>()
                .Where(v => !v.IsTemplate)
                .OrderBy(v => v.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            if (views.Count == 0)
            {
                TaskDialog.Show("NWC Exporter", "This model has no 3D views to export.");
                return Result.Cancelled;
            }

            ExportSettings settings = ExportSettings.Load(doc);

            using (var form = new ExportForm(views.Select(v => v.Name).ToList(), settings, doc.Title))
            {
                if (form.ShowDialog() != DialogResult.OK)
                    return Result.Cancelled;
                settings = form.Settings;
            }

            settings.Save(doc);

            List<View3D> selected = views.Where(v => settings.ViewNames.Contains(v.Name)).ToList();
            Directory.CreateDirectory(settings.Folder);

            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var exported = new List<string>();
            var failed = new List<string>();

            foreach (View3D view in selected)
            {
                string fileName = FileNames.MakeUnique(FileNames.Sanitize(view.Name), usedNames);

                var options = new NavisworksExportOptions
                {
                    ExportScope = NavisworksExportScope.View,
                    ViewId = view.Id,
                    ExportLinks = settings.IncludeLinks,
                    Coordinates = settings.SharedCoordinates
                        ? NavisworksCoordinates.Shared
                        : NavisworksCoordinates.Internal,
                    ExportElementIds = true,
                    Parameters = NavisworksParameters.All,
                    ExportRoomGeometry = false
                };

                try
                {
                    doc.Export(settings.Folder, fileName, options);
                    exported.Add(fileName + ".nwc");
                }
                catch (Exception ex)
                {
                    failed.Add($"{view.Name}: {ex.Message}");
                }
            }

            ShowReport(settings.Folder, exported, failed);
            return failed.Count == 0 ? Result.Succeeded : Result.Failed;
        }

        private static void ShowReport(string folder, List<string> exported, List<string> failed)
        {
            var text = new StringBuilder();
            text.AppendLine($"Folder: {folder}");
            text.AppendLine();
            foreach (string f in exported) text.AppendLine("✔ " + f);
            foreach (string f in failed) text.AppendLine("✖ " + f);

            var dialog = new TaskDialog("NWC Exporter")
            {
                MainInstruction = failed.Count == 0
                    ? $"Exported {exported.Count} NWC file(s)."
                    : $"Exported {exported.Count}, failed {failed.Count}.",
                MainContent = text.ToString(),
                CommonButtons = TaskDialogCommonButtons.Close
            };
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Open export folder");

            if (dialog.Show() == TaskDialogResult.CommandLink1)
                Process.Start("explorer.exe", "\"" + folder + "\"");
        }
    }

    internal static class FileNames
    {
        private static readonly char[] Invalid = Path.GetInvalidFileNameChars();

        /// <summary>Uses the view name as-is, replacing only characters Windows can't put in a file name.</summary>
        public static string Sanitize(string name)
        {
            var sb = new StringBuilder(name.Length);
            foreach (char c in name)
                sb.Append(Array.IndexOf(Invalid, c) >= 0 ? '_' : c);
            string result = sb.ToString().Trim().TrimEnd('.');
            return result.Length == 0 ? "View" : result;
        }

        /// <summary>Guards against two views that sanitize to the same file name.</summary>
        public static string MakeUnique(string name, HashSet<string> used)
        {
            string candidate = name;
            for (int i = 2; !used.Add(candidate); i++)
                candidate = $"{name} ({i})";
            return candidate;
        }
    }
}
