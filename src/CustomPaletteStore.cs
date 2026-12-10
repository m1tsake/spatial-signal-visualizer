using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;

namespace SpaceSignal
{
    internal enum PaletteScope { Shared, Heat, Surface }

    internal static class CustomPaletteStore
    {
        private const string FileName = "visualize-colors.ini";
        private const string SharedSection = "[custom-palette]";
        private const string HeatSection = "[custom-palette-heat]";
        private const string SurfaceSection = "[custom-palette-surface]";
        private const string SaveMutexName = @"Local\SpaceSignal.CustomPaletteStore";

        public static ColorPreset Load(string directory, PaletteScope scope = PaletteScope.Shared)
        {
            string section = SectionFor(scope);
            if (section == null)
                return null;

            try { return FindPalette(File.ReadAllLines(Path.Combine(directory, FileName)), section); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        public static bool Save(string directory, ColorPreset palette, PaletteScope scope = PaletteScope.Shared)
        {
            string section = SectionFor(scope);
            if (palette == null || section == null)
                return false;

            try
            {
                // Serialize the read and replacement when two copies share one portable folder.
                using (var mutex = new Mutex(false, SaveMutexName))
                {
                    bool acquired;
                    try { acquired = mutex.WaitOne(3000); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired)
                        return false;

                    try { return SavePalette(directory, palette, section); }
                    finally { mutex.ReleaseMutex(); }
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static string SectionFor(PaletteScope scope)
        {
            switch (scope)
            {
                case PaletteScope.Shared: return SharedSection;
                case PaletteScope.Heat: return HeatSection;
                case PaletteScope.Surface: return SurfaceSection;
                default: return null;
            }
        }

        private static ColorPreset FindPalette(IEnumerable<string> lines, string section)
        {
            bool inSection = false;
            foreach (string line in lines)
            {
                string entry = line.Trim();
                if (StartsSection(entry))
                {
                    inSection = IsSection(entry, section);
                    continue;
                }
                if (!inSection || entry.Length == 0 || entry[0] == '#' || entry[0] == ';')
                    continue;

                string[] fields = entry.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                Color low, middle, high;
                if (fields.Length == 3 && ReadColor(fields[0], out low) && ReadColor(fields[1], out middle) &&
                    ReadColor(fields[2], out high))
                    return ColorPreset.CreateCustom(low, middle, high);
                inSection = false;
            }
            return null;
        }

        private static bool SavePalette(string directory, ColorPreset palette, string section)
        {
            string[] original;
            try
            {
                original = File.ReadAllLines(Path.Combine(directory, FileName));
            }
            catch (FileNotFoundException) { original = new string[0]; }

            var lines = new List<string>();
            ColorPreset shared = section == SharedSection ? palette : FindPalette(original, SharedSection);
            // Older builds read only the first two lines.
            if (shared != null)
                AddPalette(lines, SharedSection, shared);

            bool replace = false;
            foreach (string line in original)
            {
                string entry = line.Trim();
                if (StartsSection(entry))
                    replace = IsSection(entry, section) || (shared != null && IsSection(entry, SharedSection));
                if (!replace)
                    lines.Add(line);
            }
            if (section != SharedSection)
                AddPalette(lines, section, palette);
            return PortableSettingsFile.Save(directory, FileName, lines);
        }

        private static bool StartsSection(string line)
        {
            return line.Length != 0 && line[0] == '[';
        }

        private static bool IsSection(string line, string section)
        {
            return string.Equals(line, section, StringComparison.OrdinalIgnoreCase);
        }

        private static void AddPalette(List<string> lines, string section, ColorPreset palette)
        {
            lines.Add(section);
            lines.Add(WriteColor(palette.At(0)) + " " + WriteColor(palette.At(0.5)) + " " + WriteColor(palette.At(1)));
        }

        private static bool ReadColor(string value, out Color color)
        {
            int hex;
            if (value.Length == 6 && int.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out hex))
            {
                color = Theme.Hex(hex);
                return true;
            }
            color = Color.Empty;
            return false;
        }

        private static string WriteColor(Color color)
        {
            return (color.ToArgb() & 0xFFFFFF).ToString("X6", CultureInfo.InvariantCulture);
        }
    }
}
