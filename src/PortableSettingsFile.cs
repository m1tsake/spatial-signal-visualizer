using System;
using System.Collections.Generic;
using System.IO;

namespace SpaceSignal
{
    internal static class PortableSettingsFile
    {
        public static bool Save(string directory, string fileName, IEnumerable<string> lines)
        {
            string path = Path.Combine(directory, fileName);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllLines(temporary, lines);
                if (File.Exists(path))
                    File.Replace(temporary, path, null, true);
                else
                    File.Move(temporary, path);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
