using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace SpaceSignal
{
    internal sealed class DashboardPreferences
    {
        private const string FileName = "visualize-view.ini";
        public static readonly double[] Speeds = { 0.25, 0.5, 1, 2, 4 };
        public string Palette;
        public string HeatPalette = string.Empty;
        public string SurfacePalette = string.Empty;
        public HeatOrientation HeatOrientation = new HeatOrientation(0, false);
        public bool HeatCompactTiles;
        public SurfaceStyle Style;
        public bool Loop;
        public double Speed = 1;
        public VoltageScale Range;
        public bool TopBarCollapsed;
        public bool BottomBarCollapsed;

        public static DashboardPreferences Load(string directory)
        {
            var result = new DashboardPreferences();
            string[] lines;
            try { lines = File.ReadAllLines(Path.Combine(directory, FileName)); }
            catch (IOException) { return result; }
            catch (UnauthorizedAccessException) { return result; }
            int quarterTurns = 0;
            bool mirrored = false;
            foreach (string line in lines)
            {
                int separator = line.IndexOf('=');
                if (separator < 1)
                    continue;
                string value = line.Substring(separator + 1);
                switch (line.Substring(0, separator))
                {
                    case "palette": result.Palette = value; break;
                    case "heat-palette": result.HeatPalette = value; break;
                    case "surface-palette": result.SurfacePalette = value; break;
                    case "heat-rotation":
                        int turns;
                        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out turns) &&
                            turns >= 0 && turns <= 3)
                            quarterTurns = turns;
                        break;
                    case "heat-mirrored":
                        bool flip;
                        if (bool.TryParse(value, out flip))
                            mirrored = flip;
                        break;
                    case "heat-compact-tiles": bool.TryParse(value, out result.HeatCompactTiles); break;
                    case "style":
                        SurfaceStyle style;
                        if (Enum.TryParse(value, out style) && Enum.IsDefined(typeof(SurfaceStyle), style))
                            result.Style = style;
                        break;
                    case "loop": bool.TryParse(value, out result.Loop); break;
                    case "top-bar-collapsed": bool.TryParse(value, out result.TopBarCollapsed); break;
                    case "bottom-bar-collapsed": bool.TryParse(value, out result.BottomBarCollapsed); break;
                    case "speed":
                        double speed;
                        if (TryReadSpeed(value, CultureInfo.InvariantCulture, out speed))
                            result.Speed = speed;
                        break;
                    case "range":
                        string[] limits = value.Split(',');
                        double lower, upper;
                        if (limits.Length == 2 && ReadNumber(limits[0], out lower) &&
                            ReadNumber(limits[1], out upper) && lower < upper)
                            result.Range = new VoltageScale(lower, upper);
                        break;
                }
            }
            result.HeatOrientation = new HeatOrientation(quarterTurns, mirrored);
            return result;
        }

        public bool Save(string directory)
        {
            var lines = new List<string> {
                "palette=" + Palette, "style=" + Style, "loop=" + Loop,
                "speed=" + Speed.ToString("R", CultureInfo.InvariantCulture),
                "top-bar-collapsed=" + TopBarCollapsed, "bottom-bar-collapsed=" + BottomBarCollapsed,
                "heat-palette=" + HeatPalette, "surface-palette=" + SurfacePalette,
                "heat-rotation=" + HeatOrientation.QuarterTurns.ToString(CultureInfo.InvariantCulture),
                "heat-mirrored=" + HeatOrientation.Mirrored, "heat-compact-tiles=" + HeatCompactTiles
            };
            if (Range != null)
                lines.Add("range=" + Range.Minimum.ToString("R", CultureInfo.InvariantCulture) + "," +
                    Range.Maximum.ToString("R", CultureInfo.InvariantCulture));
            return PortableSettingsFile.Save(directory, FileName, lines);
        }

        private static bool ReadNumber(string value, out double number)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) &&
                !double.IsInfinity(number) && !double.IsNaN(number);
        }

        public static bool TryReadSpeed(string text, CultureInfo culture, out double speed)
        {
            return double.TryParse(text, NumberStyles.Float, culture, out speed) && speed > 0 && !double.IsInfinity(speed);
        }
    }
}
