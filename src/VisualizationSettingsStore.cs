using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal static class VisualizationSettingsStore
    {
        private const string FileName = "visualize-settings.ini";
        private const string Section = "[visualization]";
        private const string RefreshLimit = "refresh-limit";
        private const string ShowGrid = "show-grid";
        private const string ShowVertices = "show-vertices";
        private const string MarkMissingVertices = "mark-missing-vertices";
        private const string ShowContours = "show-contours";
        private const string SmoothPlayback = "smooth-playback";
        private const string PulseHold = "pulse-hold";
        private static readonly ShortcutAction[] Actions = (ShortcutAction[])Enum.GetValues(typeof(ShortcutAction));

        public static VisualizationSettings Load(string directory)
        {
            var defaults = VisualizationSettings.Default;
            var savedShortcuts = new Dictionary<ShortcutAction, Keys>();
            int refreshLimit = defaults.RefreshLimit;
            bool showGrid = defaults.ShowGrid;
            bool showVertices = defaults.ShowVertices;
            bool markMissingVertices = defaults.MarkMissingVertices;
            bool showContours = defaults.ShowContours;
            bool smoothPlayback = defaults.SmoothPlayback;
            bool pulseHold = defaults.PulseHold;
            try
            {
                using (StreamReader reader = File.OpenText(Path.Combine(directory, FileName)))
                {
                    if (reader.ReadLine() != Section)
                        return defaults;
                    string line;
                    while ((line = reader.ReadLine()) != null)
                    {
                        int separator = line.IndexOf('=');
                        if (separator < 1)
                            continue;
                        string name = line.Substring(0, separator).Trim();
                        int value;
                        if (!int.TryParse(line.Substring(separator + 1), NumberStyles.Integer,
                            CultureInfo.InvariantCulture, out value))
                            continue;

                        ShortcutAction action;
                        if (name == RefreshLimit && value > 0)
                            refreshLimit = value;
                        else if (name == ShowGrid && (value == 0 || value == 1))
                            showGrid = value == 1;
                        else if (name == ShowVertices && (value == 0 || value == 1))
                            showVertices = value == 1;
                        else if (name == MarkMissingVertices && (value == 0 || value == 1))
                            markMissingVertices = value == 1;
                        else if (name == ShowContours && (value == 0 || value == 1))
                            showContours = value == 1;
                        else if (name == SmoothPlayback && (value == 0 || value == 1))
                            smoothPlayback = value == 1;
                        else if (name == PulseHold && (value == 0 || value == 1))
                            pulseHold = value == 1;
                        else if (Enum.TryParse(name, out action) && Enum.IsDefined(typeof(ShortcutAction), action) &&
                            VisualizationSettings.IsValidShortcut((Keys)value))
                            savedShortcuts[action] = (Keys)value;
                    }
                }
            }
            catch (IOException) { return defaults; }
            catch (UnauthorizedAccessException) { return defaults; }

            var used = new HashSet<Keys>();
            var shortcuts = new Dictionary<ShortcutAction, Keys>();
            foreach (ShortcutAction action in Actions)
            {
                Keys key;
                if (savedShortcuts.TryGetValue(action, out key))
                    shortcuts[action] = used.Add(key) ? key : Keys.None;
            }
            foreach (ShortcutAction action in Actions)
            {
                if (!shortcuts.ContainsKey(action))
                {
                    Keys key = defaults.ShortcutFor(action);
                    shortcuts[action] = used.Add(key) ? key : Keys.None;
                }
            }
            return new VisualizationSettings(refreshLimit, shortcuts, showGrid, showVertices, markMissingVertices,
                showContours, smoothPlayback, pulseHold);
        }

        public static bool Save(string directory, VisualizationSettings settings)
        {
            var lines = new List<string>
            {
                Section,
                RefreshLimit + "=" + settings.RefreshLimit.ToString(CultureInfo.InvariantCulture),
                ShowGrid + "=" + (settings.ShowGrid ? "1" : "0"),
                ShowVertices + "=" + (settings.ShowVertices ? "1" : "0"),
                MarkMissingVertices + "=" + (settings.MarkMissingVertices ? "1" : "0"),
                ShowContours + "=" + (settings.ShowContours ? "1" : "0"),
                SmoothPlayback + "=" + (settings.SmoothPlayback ? "1" : "0"),
                PulseHold + "=" + (settings.PulseHold ? "1" : "0")
            };
            foreach (ShortcutAction action in Actions)
                lines.Add(action + "=" + ((int)settings.ShortcutFor(action)).ToString(CultureInfo.InvariantCulture));
            return PortableSettingsFile.Save(directory, FileName, lines);
        }
    }
}
