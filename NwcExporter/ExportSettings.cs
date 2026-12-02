using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Autodesk.Revit.DB;

namespace NwcExporter
{
    /// <summary>
    /// Remembers the chosen views, folder and options per project, in
    /// %AppData%\NwcExporter\ (one small text file per model).
    /// </summary>
    internal class ExportSettings
    {
        public string Folder = "";
        public bool IncludeLinks = false;
        public bool SharedCoordinates = true;
        public HashSet<string> ViewNames = new HashSet<string>(StringComparer.Ordinal);

        private static string SettingsDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NwcExporter");

        public static ExportSettings Load(Document doc)
        {
            var s = new ExportSettings
            {
                Folder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "NWC Exports", FileNames.Sanitize(doc.Title))
            };

            string file = FileFor(doc);
            if (!File.Exists(file)) return s;

            try
            {
                foreach (string line in File.ReadAllLines(file, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq);
                    string value = line.Substring(eq + 1);
                    switch (key)
                    {
                        case "folder": s.Folder = value; break;
                        case "links": s.IncludeLinks = value == "true"; break;
                        case "shared": s.SharedCoordinates = value == "true"; break;
                        case "view": s.ViewNames.Add(value); break;
                    }
                }
            }
            catch (IOException) { /* fall back to defaults */ }

            return s;
        }

        public void Save(Document doc)
        {
            try
            {
                Directory.CreateDirectory(SettingsDir);
                var lines = new List<string>
                {
                    "folder=" + Folder,
                    "links=" + (IncludeLinks ? "true" : "false"),
                    "shared=" + (SharedCoordinates ? "true" : "false")
                };
                foreach (string v in ViewNames) lines.Add("view=" + v);
                File.WriteAllLines(FileFor(doc), lines, Encoding.UTF8);
            }
            catch (IOException) { /* settings are a convenience; never block an export */ }
        }

        private static string FileFor(Document doc)
        {
            string id = ModelKey(doc);
            return Path.Combine(SettingsDir, $"{FileNames.Sanitize(doc.Title)}_{Fnv1a(id):x8}.txt");
        }

        /// <summary>Central model path for workshared files (so every local copy shares settings), else the file path.</summary>
        private static string ModelKey(Document doc)
        {
            try
            {
                if (doc.IsWorkshared)
                {
                    ModelPath central = doc.GetWorksharingCentralModelPath();
                    if (central != null)
                        return ModelPathUtils.ConvertModelPathToUserVisiblePath(central);
                }
            }
            catch (Exception) { /* fall through */ }

            return string.IsNullOrEmpty(doc.PathName) ? doc.Title : doc.PathName;
        }

        // Stable across runs (string.GetHashCode is randomized on .NET 8).
        private static uint Fnv1a(string s)
        {
            uint hash = 2166136261;
            foreach (char c in s.ToLowerInvariant())
            {
                hash ^= c;
                hash *= 16777619;
            }
            return hash;
        }
    }
}
