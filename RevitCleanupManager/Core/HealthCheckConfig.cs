using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;
using RevitCleanupManager.Models;

namespace RevitCleanupManager.Core
{
    /// <summary>
    /// A "check set": which checks run, their limits and severities. Stored as XML,
    /// the same idea as the check sets of Autodesk Model Checker, so a BIM manager can
    /// edit it in the Configure tab, export it and share it with the whole team.
    /// </summary>
    [XmlRoot("CheckSet")]
    public class HealthCheckSet
    {
        [XmlAttribute] public string Name { get; set; } = "Default check set";

        [XmlArray("Checks"), XmlArrayItem("Check")]
        public List<CheckSetting> Checks { get; set; } = new();

        public CheckSetting? Find(string key) => Checks.FirstOrDefault(c => c.Key == key);
    }

    public class CheckSetting
    {
        [XmlAttribute] public string Key { get; set; } = "";
        [XmlAttribute] public bool Enabled { get; set; } = true;
        [XmlAttribute] public double Max { get; set; }
        [XmlAttribute] public CheckSeverity Severity { get; set; } = CheckSeverity.Major;
    }

    public static class HealthCheckConfig
    {
        public static string FilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "RevitCleanupManager", "HealthCheckSet.xml");

        public static HealthCheckSet Defaults()
        {
            var set = new HealthCheckSet();
            Merge(set);
            return set;
        }

        public static HealthCheckSet Load()
        {
            try
            {
                if (File.Exists(FilePath)) return Import(FilePath);
            }
            catch { /* corrupt file: fall back to defaults */ }
            return Defaults();
        }

        public static void Save(HealthCheckSet set) => Export(set, FilePath);

        public static HealthCheckSet Import(string path)
        {
            var ser = new XmlSerializer(typeof(HealthCheckSet));
            using var fs = File.OpenRead(path);
            var set = (HealthCheckSet?)ser.Deserialize(fs) ?? new HealthCheckSet();
            Merge(set);
            return set;
        }

        public static void Export(HealthCheckSet set, string path)
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var ser = new XmlSerializer(typeof(HealthCheckSet));
            using var fs = File.Create(path);
            ser.Serialize(fs, set);
        }

        /// <summary>Makes sure every built-in check has a setting (new checks appear after upgrades).</summary>
        private static void Merge(HealthCheckSet set)
        {
            foreach (var d in HealthCheckEngine.Definitions)
            {
                if (set.Find(d.Key) == null)
                    set.Checks.Add(new CheckSetting { Key = d.Key, Enabled = true, Max = d.DefaultMax, Severity = d.DefaultSeverity });
            }
            set.Checks.RemoveAll(c => HealthCheckEngine.Definitions.All(d => d.Key != c.Key));
        }
    }
}
