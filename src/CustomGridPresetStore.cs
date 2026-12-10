using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace SpaceSignal
{
    internal sealed class CustomGridPreset
    {
        public readonly string Name;
        public readonly string Path;
        public readonly int Rows;
        public readonly int Columns;

        public CustomGridPreset(string name, string path, int rows, int columns)
        {
            Name = name;
            Path = path;
            Rows = rows;
            Columns = columns;
        }

        public override string ToString()
        {
            return Name + "  ·  " + Rows + " 行 × " + Columns + " 列";
        }
    }

    internal sealed class CustomGridMapping
    {
        public readonly ChannelInput[,] Inputs;
        public readonly ChannelInput Baseline;

        public CustomGridMapping(ChannelInput[,] inputs, ChannelInput baseline)
        {
            Inputs = inputs;
            Baseline = baseline;
        }
    }

    internal sealed class CustomGridPresetStore
    {
        private const string Extension = ".grid.xml";
        private const string Element = "grid-preset";
        private readonly string applicationDirectory;
        public readonly string DirectoryPath;

        public CustomGridPresetStore(string applicationDirectory)
        {
            this.applicationDirectory = Path.GetFullPath(applicationDirectory).TrimEnd(Path.DirectorySeparatorChar) +
                Path.DirectorySeparatorChar;
            DirectoryPath = Path.Combine(this.applicationDirectory, "visualize-presets");
        }

        public List<CustomGridPreset> List()
        {
            var presets = new List<CustomGridPreset>();
            if (!Directory.Exists(DirectoryPath))
                return presets;

            foreach (string path in Directory.EnumerateFiles(DirectoryPath, "*" + Extension))
            {
                try
                {
                    using (XmlReader reader = Open(path))
                        presets.Add(ReadHeader(reader, path));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (XmlException) { }
                catch (FormatException) { }
            }
            presets.Sort((left, right) => StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name));
            return presets;
        }

        public CustomGridPreset Save(string name, ChannelInput[,] inputs, CustomGridPreset replacement, ChannelInput baseline)
        {
            Directory.CreateDirectory(DirectoryPath);
            string path = replacement == null ? NewPathFor(name) : replacement.Path;
            int rows = inputs.GetLength(0);
            int columns = inputs.GetLength(1);
            var root = new XElement(Element, new XAttribute("version", baseline == null ? "1" : "2"), new XAttribute("name", name),
                new XAttribute("rows", rows), new XAttribute("columns", columns));
            if (baseline != null)
                root.Add(WriteReference("baseline", baseline));

            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    ChannelInput input = inputs[row, column];
                    if (input == null)
                        continue;
                    XElement entry = WriteReference("input", input);
                    entry.SetAttributeValue("row", row + 1);
                    entry.SetAttributeValue("column", column + 1);
                    root.Add(entry);
                }
            }

            string temporary = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                root.Save(temporary);
                if (replacement != null && File.Exists(path))
                    File.Replace(temporary, path, null, true);
                else
                    File.Move(temporary, path);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return new CustomGridPreset(name, path, rows, columns);
        }

        private XElement WriteReference(string element, ChannelInput input)
        {
            string source = input.Source.Path;
            if (source.StartsWith(applicationDirectory, StringComparison.OrdinalIgnoreCase))
                source = @"..\" + source.Substring(applicationDirectory.Length);
            return new XElement(element, new XAttribute("file", source), new XAttribute("channel", input.Index + 1));
        }

        public CustomGridMapping Load(CustomGridPreset preset)
        {
            using (XmlReader reader = Open(preset.Path))
            {
                CustomGridPreset current = ReadHeader(reader, preset.Path);
                XElement root = XElement.Load(reader);
                var inputs = new ChannelInput[current.Rows, current.Columns];
                var sources = new Dictionary<string, ChannelSource>(StringComparer.OrdinalIgnoreCase);
                ChannelInput baseline = null;
                foreach (XElement entry in root.Elements())
                {
                    if (entry.Name == "baseline" && (string)root.Attribute("version") == "2" && baseline == null)
                    {
                        baseline = ReadReference(entry, preset.Path, sources);
                        continue;
                    }
                    if (entry.Name != "input")
                        throw new FormatException("预设包含无法识别的配置项。");
                    int row = ReadIndex((string)entry.Attribute("row"), current.Rows) - 1;
                    int column = ReadIndex((string)entry.Attribute("column"), current.Columns) - 1;
                    if (inputs[row, column] != null)
                        throw new FormatException("预设重复分配了 " + ChannelInput.Coordinates(row, column) + "。");

                    inputs[row, column] = ReadReference(entry, preset.Path, sources);
                }
                return new CustomGridMapping(inputs, baseline);
            }
        }

        private static ChannelInput ReadReference(XElement entry, string presetPath, Dictionary<string, ChannelSource> sources)
        {
            string sourcePath = (string)entry.Attribute("file");
            if (string.IsNullOrWhiteSpace(sourcePath))
                throw new FormatException("预设中缺少数据文件路径。");
            sourcePath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(presetPath), sourcePath));
            ChannelSource source;
            if (!sources.TryGetValue(sourcePath, out source))
            {
                try { source = Recording.LoadChannelSource(sourcePath); }
                catch (Exception ex)
                {
                    throw new FormatException("无法读取预设中的数据文件：" + sourcePath + Environment.NewLine + ex.Message, ex);
                }
                sources.Add(sourcePath, source);
            }
            int channel = ReadIndex((string)entry.Attribute("channel"), source.ChannelNames.Length) - 1;
            return new ChannelInput(source, channel);
        }

        private static XmlReader Open(string path)
        {
            return XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        }

        private static CustomGridPreset ReadHeader(XmlReader reader, string path)
        {
            if (reader.MoveToContent() != XmlNodeType.Element || reader.Name != Element || reader.NamespaceURI.Length != 0)
                throw new FormatException("无法识别此配置预设的格式。");
            string version = reader.GetAttribute("version");
            if (version != "1" && version != "2")
                throw new FormatException("无法识别此配置预设的格式。");
            string name = reader.GetAttribute("name");
            if (string.IsNullOrWhiteSpace(name))
                throw new FormatException("预设缺少配置名称。");
            int rows = ReadIndex(reader.GetAttribute("rows"), Recording.MaximumGridSize);
            int columns = ReadIndex(reader.GetAttribute("columns"), Recording.MaximumGridSize);
            return new CustomGridPreset(name, path, rows, columns);
        }

        private static int ReadIndex(string value, int maximum)
        {
            int number;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) ||
                number < 1 || number > maximum)
                throw new FormatException("预设中的位置或通道编号超出了有效范围。");
            return number;
        }

        private string NewPathFor(string name)
        {
            // A fixed prefix also allows names such as CON that Windows reserves for devices.
            string fileName = "布局-" + string.Join("_", name.Split(Path.GetInvalidFileNameChars())).TrimEnd(' ', '.');
            string path = Path.Combine(DirectoryPath, fileName + Extension);
            for (int suffix = 2; File.Exists(path); suffix++)
                path = Path.Combine(DirectoryPath, fileName + "-" + suffix + Extension);
            return path;
        }
    }
}
