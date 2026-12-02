using System;
using System.Drawing;
using System.Globalization;
using System.IO;

namespace SpaceSignal
{
    internal static class CustomPaletteStore
    {
        private const string FileName = "visualize-colors.ini";
        private const string Section = "[custom-palette]";

        public static ColorPreset Load(string directory)
        {
            try
            {
                using (StreamReader reader = File.OpenText(Path.Combine(directory, FileName)))
                {
                    if (reader.ReadLine() != Section)
                        return null;
                    string colors = reader.ReadLine();
                    if (colors == null)
                        return null;
                    string[] fields = colors.Split(' ');
                    Color low;
                    Color middle;
                    Color high;
                    if (fields.Length == 3 && ReadColor(fields[0], out low) && ReadColor(fields[1], out middle) &&
                        ReadColor(fields[2], out high))
                        return ColorPreset.CreateCustom(low, middle, high);
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            return null;
        }

        public static bool Save(string directory, ColorPreset palette)
        {
            string values = WriteColor(palette.At(0)) + " " + WriteColor(palette.At(0.5)) + " " +
                WriteColor(palette.At(1));
            return PortableSettingsFile.Save(directory, FileName, new[] { Section, values });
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
