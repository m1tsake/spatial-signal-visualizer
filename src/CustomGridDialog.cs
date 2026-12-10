using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SpaceSignal
{
    internal sealed class CustomGridDialog : Form
    {
        private readonly NumericUpDown columnCount = SizeField("网格列数");
        private readonly NumericUpDown rowCount = SizeField("网格行数");
        private readonly Label columnsLabel = MakeLabel("列");
        private readonly Label rowsLabel = MakeLabel("行");
        private readonly Label summary = MakeLabel("");
        private readonly Label nameLabel = MakeLabel("配置名称");
        private readonly Label presetsLabel = MakeLabel("已保存预设");
        private readonly Label baselineLabel = MakeLabel("");
        private readonly Label selection = MakeLabel("");
        private readonly Label fileLabel = MakeLabel("数据文件");
        private readonly Label inputLabel = MakeLabel("文件内通道");
        private readonly Label status = MakeLabel("");
        private readonly DataGridView grid = new DataGridView();
        private readonly TextBox configurationName = new TextBox
        {
            AccessibleName = "配置名称",
            BackColor = Theme.Card,
            BorderStyle = BorderStyle.FixedSingle,
            MaxLength = 80
        };
        private readonly ComboBox presets = MakeSelector("已保存预设");
        private readonly ComboBox files = MakeSelector("数据文件");
        private readonly ComboBox sourceChannels = MakeSelector("文件内通道");
        private readonly ActionButton addFiles = new ActionButton("添加文件…", Glyph.Folder);
        private readonly ActionButton clearAll = new ActionButton("清空分配", Glyph.None);
        private readonly ActionButton exportPreset = new ActionButton("导出配置", Glyph.None);
        private readonly ActionButton loadPreset = new ActionButton("载入", Glyph.None);
        private readonly ActionButton bind = new ActionButton("分配到选中格", Glyph.None);
        private readonly ActionButton clearCell = new ActionButton("清除此格", Glyph.None);
        private readonly ActionButton fill = new ActionButton("顺序填空", Glyph.None);
        private readonly ActionButton setBaseline = new ActionButton("设为基线", Glyph.None);
        private readonly ActionButton clearBaseline = new ActionButton("清除基线", Glyph.None);
        private readonly ActionButton exit = new ActionButton("退出自定义", Glyph.None);
        private readonly ActionButton cancel = new ActionButton("取消", Glyph.None);
        private readonly ActionButton apply = new ActionButton("应用", Glyph.None, true);
        private readonly Panel footerDivider = new Panel { BackColor = Theme.Line, TabStop = false };
        private readonly ToolTip tips = new ToolTip();
        private readonly List<ChannelSource> sources = new List<ChannelSource>();
        private readonly ChannelInput[,] draft = new ChannelInput[Recording.MaximumGridSize, Recording.MaximumGridSize];
        private readonly CustomGridPresetStore presetStore = new CustomGridPresetStore(Application.StartupPath);
        private readonly bool canExit;
        private int columns;
        private int rows;
        private int assigned;
        private string busyMessage;
        private string feedback;

        public ChannelInput[,] Inputs { get; private set; }
        public ChannelInput Baseline { get; private set; }
        public Recording Result { get; private set; }
        public string ConfigurationName { get { return configurationName.Text.Trim(); } }

        public CustomGridDialog(Recording automatic, ChannelInput[,] previous, bool active, string previousName = null,
            ChannelInput previousBaseline = null)
        {
            canExit = active;
            Text = "自定义模式";
            AccessibleName = Text;
            Font = Theme.Control;
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(760, 584);
            MinimumSize = new Size(660, 496);
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            DoubleBuffered = true;

            SuspendLayout();
            columns = previous == null ? automatic.Columns : previous.GetLength(1);
            rows = previous == null ? automatic.Rows : previous.GetLength(0);
            configurationName.Text = previousName ?? "";
            Baseline = previousBaseline;
            columnCount.Value = columns;
            rowCount.Value = rows;
            if (previous != null)
            {
                for (int row = 0; row < rows; row++)
                {
                    for (int column = 0; column < columns; column++)
                    {
                        ChannelInput input = previous[row, column];
                        draft[row, column] = input;
                        if (input != null && !sources.Contains(input.Source))
                            sources.Add(input.Source);
                    }
                }
            }
            if (!automatic.IsExample && automatic.Source != null)
            {
                if (!sources.Exists(source => SameFile(source, automatic.Source)))
                    sources.Add(automatic.Source);
                if (previous == null)
                {
                    for (int index = 0; index < automatic.InputChannelCount; index++)
                    {
                        SensorPosition position = automatic.Channels[index];
                        draft[position.Row, position.Column] = new ChannelInput(automatic.Source, index);
                    }
                }
            }
            if (Baseline != null && !sources.Contains(Baseline.Source))
                sources.Add(Baseline.Source);

            ConfigureGrid();
            files.DropDownWidth = 580;
            sourceChannels.DropDownWidth = 300;
            files.SelectedIndexChanged += (sender, args) => UpdateSourceChannels();
            sourceChannels.SelectedIndexChanged += (sender, args) => UpdateButtons();
            if (sources.Count > 0)
                UpdateFileSelector(sources[0]);

            columnCount.TabIndex = 0;
            rowCount.TabIndex = 1;
            addFiles.TabIndex = 2;
            clearAll.TabIndex = 3;
            configurationName.TabIndex = 4;
            exportPreset.TabIndex = 5;
            presets.TabIndex = 6;
            loadPreset.TabIndex = 7;
            grid.TabIndex = 8;
            files.TabIndex = 9;
            sourceChannels.TabIndex = 10;
            bind.TabIndex = 11;
            clearCell.TabIndex = 12;
            fill.TabIndex = 13;
            setBaseline.TabIndex = 14;
            clearBaseline.TabIndex = 15;
            exit.TabIndex = 16;
            cancel.TabIndex = 17;
            apply.TabIndex = 18;

            columnCount.ValueChanged += ResizeGrid;
            rowCount.ValueChanged += ResizeGrid;
            configurationName.TextChanged += (sender, args) =>
            {
                feedback = null;
                UpdateButtons();
            };
            presets.SelectedIndexChanged += (sender, args) => UpdateButtons();
            exportPreset.Click += ExportPreset;
            loadPreset.Click += LoadPreset;
            addFiles.Click += AddFiles;
            bind.Click += (sender, args) => BindCurrent();
            clearCell.Click += (sender, args) => ClearCurrent();
            fill.Click += (sender, args) => FillEmpty();
            setBaseline.Click += (sender, args) =>
            {
                Baseline = new ChannelInput((ChannelSource)files.SelectedItem, sourceChannels.SelectedIndex);
                UpdateMapping("已设置基线");
            };
            clearBaseline.Click += (sender, args) =>
            {
                Baseline = null;
                UpdateMapping("已恢复 0 V 基线");
            };
            clearAll.Click += (sender, args) =>
            {
                Array.Clear(draft, 0, draft.Length);
                UpdateMapping();
            };
            exit.Visible = canExit;
            exit.Click += (sender, args) => DialogResult = DialogResult.Ignore;
            cancel.DialogResult = DialogResult.Cancel;
            apply.Click += Apply;
            CancelButton = cancel;
            AcceptButton = apply;

            selection.Font = Theme.Heading;
            status.ForeColor = Theme.Accent;
            tips.SetToolTip(fill, "从文件的第 1 路开始，按从左到右、从上到下的顺序填入空格。");
            tips.SetToolTip(exportPreset, "将当前网格、通道分配和基线导出到 " + presetStore.DirectoryPath);
            tips.SetToolTip(loadPreset, "载入到当前编辑区，点击“应用”后切换显示。");
            tips.SetToolTip(setBaseline, "用选中的文件内通道计算热力图和三维图的相对电压。");
            Controls.AddRange(new Control[] { columnsLabel, columnCount, rowsLabel, rowCount, summary, addFiles,
                clearAll, nameLabel, configurationName, exportPreset, presetsLabel, presets, loadPreset, baselineLabel,
                grid, selection, fileLabel, files, inputLabel, sourceChannels, bind, clearCell, fill, setBaseline, clearBaseline,
                footerDivider, status, exit, cancel, apply });
            grid.RowCount = columns * rows;
            grid.CurrentCell = grid[0, 0];
            RefreshPresets();
            UpdateMapping();
            ShowCurrentBinding();
            ResumeLayout(true);
            ActiveControl = addFiles;
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (!Controls.Contains(grid))
                return;

            const int margin = 18;
            int right = ClientSize.Width - margin;
            int width = right - margin;
            int editor = ClientSize.Height - 181;
            columnsLabel.SetBounds(margin, 13, 21, 29);
            columnCount.SetBounds(42, 16, 54, columnCount.PreferredHeight);
            rowsLabel.SetBounds(113, 13, 21, 29);
            rowCount.SetBounds(137, 16, 54, rowCount.PreferredHeight);
            summary.SetBounds(209, 13, right - 232 - 209, 29);
            addFiles.SetBounds(right - 118, 12, 118, 31);
            clearAll.SetBounds(addFiles.Left - 101, 12, 93, 31);
            int presetSplit = margin + width / 2;
            nameLabel.SetBounds(margin, 48, 58, 29);
            exportPreset.SetBounds(presetSplit - 98, 48, 82, 29);
            configurationName.SetBounds(nameLabel.Right, 51, exportPreset.Left - nameLabel.Right - 8,
                configurationName.PreferredHeight);
            presetsLabel.SetBounds(presetSplit, 48, 72, 29);
            loadPreset.SetBounds(right - 60, 48, 60, 29);
            presets.SetBounds(presetsLabel.Right, 51, loadPreset.Left - presetsLabel.Right - 8, presets.PreferredHeight);
            presets.DropDownWidth = Math.Max(presets.Width, 300);
            baselineLabel.SetBounds(margin, 84, width, 20);
            grid.SetBounds(margin, 111, width, Math.Max(80, editor - 121));
            selection.SetBounds(margin, editor, width, 25);

            int split = margin + width * 3 / 5;
            fileLabel.SetBounds(margin, editor + 28, split - margin - 10, 18);
            files.SetBounds(margin, editor + 48, fileLabel.Width, files.PreferredHeight);
            inputLabel.SetBounds(split, editor + 28, right - split, 18);
            sourceChannels.SetBounds(split, editor + 48, inputLabel.Width, sourceChannels.PreferredHeight);
            bind.SetBounds(margin, editor + 80, 120, 30);
            clearCell.SetBounds(bind.Right + 8, bind.Top, 92, 30);
            fill.SetBounds(clearCell.Right + 8, bind.Top, 92, 30);
            setBaseline.SetBounds(fill.Right + 20, bind.Top, 92, 30);
            clearBaseline.SetBounds(setBaseline.Right + 8, bind.Top, 92, 30);

            int footer = ClientSize.Height - 51;
            footerDivider.SetBounds(margin, footer - 8, width, 1);
            exit.SetBounds(margin, footer + 3, 106, 33);
            apply.SetBounds(right - 86, exit.Top, 86, 33);
            cancel.SetBounds(apply.Left - 85, exit.Top, 77, 33);
            int statusLeft = canExit ? exit.Right + 12 : margin;
            status.SetBounds(statusLeft, exit.Top, Math.Max(0, cancel.Left - statusLeft - 8), 33);
        }

        private void ConfigureGrid()
        {
            grid.AccessibleName = "显示通道分配";
            grid.BackgroundColor = Theme.Card;
            grid.BorderStyle = BorderStyle.FixedSingle;
            grid.GridColor = Theme.Line;
            grid.ReadOnly = true;
            grid.VirtualMode = true;
            grid.RowHeadersVisible = false;
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AllowUserToAddRows = false;
            grid.AllowUserToDeleteRows = false;
            grid.AllowUserToResizeRows = false;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersHeight = 30;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.RowTemplate.Height = 28;
            grid.DefaultCellStyle.BackColor = Theme.Card;
            grid.DefaultCellStyle.ForeColor = Theme.Text;
            grid.DefaultCellStyle.SelectionBackColor = Theme.Selected;
            grid.DefaultCellStyle.SelectionForeColor = Theme.AccentDark;
            grid.AlternatingRowsDefaultCellStyle.BackColor = Theme.Background;
            grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Plot;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.Text;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Plot;

            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = "显示通道",
                Width = 150,
                Resizable = DataGridViewTriState.False,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = "数据文件",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                FillWeight = 58,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            grid.Columns.Add(new DataGridViewTextBoxColumn
            {
                HeaderText = "文件内通道",
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                FillWeight = 42,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            grid.CellValueNeeded += PopulateGridCell;
            grid.CellToolTipTextNeeded += (sender, args) =>
            {
                if (args.RowIndex >= 0 && args.ColumnIndex > 0)
                {
                    ChannelInput input = InputAt(args.RowIndex);
                    if (input != null)
                        args.ToolTipText = args.ColumnIndex == 1 ? input.Source.Path : input.Description;
                }
            };
            grid.CurrentCellChanged += (sender, args) => ShowCurrentBinding();
        }

        private void PopulateGridCell(object sender, DataGridViewCellValueEventArgs e)
        {
            if (e.ColumnIndex == 0)
            {
                int row = e.RowIndex / columns;
                int column = e.RowIndex % columns;
                e.Value = ChannelInput.DisplayChannel(row, column, columns) + " · " + ChannelInput.Coordinates(row, column);
                return;
            }

            ChannelInput input = InputAt(e.RowIndex);
            if (e.ColumnIndex == 1)
                e.Value = input == null ? "未分配 · 0 V" : input.Source.Name;
            else if (input != null)
                e.Value = input.Source.DescribeChannel(input.Index);
        }

        private int CurrentIndex
        {
            get { return grid.CurrentCell == null ? -1 : grid.CurrentCell.RowIndex; }
        }

        private ChannelInput InputAt(int index)
        {
            return index < 0 || index >= rows * columns ? null : draft[index / columns, index % columns];
        }

        private void ResizeGrid(object sender, EventArgs e)
        {
            int index = Math.Max(CurrentIndex, 0);
            int row = index / columns;
            int column = index % columns;
            columns = (int)columnCount.Value;
            rows = (int)rowCount.Value;
            grid.RowCount = columns * rows;
            grid.CurrentCell = grid[0, Math.Min(rows - 1, row) * columns + Math.Min(columns - 1, column)];
            UpdateMapping();
            ShowCurrentBinding();
        }

        private void ShowCurrentBinding()
        {
            int index = CurrentIndex;
            if (index < 0 || index >= columns * rows)
            {
                selection.Text = "";
                UpdateButtons();
                return;
            }

            selection.Text = "编辑 " + ChannelInput.DisplayChannel(index / columns, index % columns, columns) +
                " · " + ChannelInput.Coordinates(index / columns, index % columns);
            ChannelInput bound = InputAt(index);
            if (bound != null)
            {
                files.SelectedItem = bound.Source;
                sourceChannels.SelectedIndex = bound.Index;
            }
            UpdateButtons();
        }

        private void UpdateFileSelector(ChannelSource selected)
        {
            files.BeginUpdate();
            files.Items.Clear();
            files.Items.AddRange(sources.ToArray());
            files.SelectedItem = selected;
            files.EndUpdate();
        }

        private void UpdateSourceChannels()
        {
            ChannelSource source = files.SelectedItem as ChannelSource;
            sourceChannels.BeginUpdate();
            sourceChannels.Items.Clear();
            if (source != null)
            {
                var labels = new object[source.ChannelNames.Length];
                for (int index = 0; index < labels.Length; index++)
                    labels[index] = source.DescribeChannel(index);
                sourceChannels.Items.AddRange(labels);
                sourceChannels.SelectedIndex = 0;
            }
            sourceChannels.EndUpdate();
            tips.SetToolTip(files, source == null ? "先添加一个数据文件。" : source.Path);
            UpdateButtons();
        }

        private void BindCurrent()
        {
            int index = CurrentIndex;
            var source = (ChannelSource)files.SelectedItem;
            draft[index / columns, index % columns] = new ChannelInput(source, sourceChannels.SelectedIndex);
            UpdateMapping();
        }

        private void ClearCurrent()
        {
            int index = CurrentIndex;
            draft[index / columns, index % columns] = null;
            UpdateMapping();
        }

        private void FillEmpty()
        {
            var source = (ChannelSource)files.SelectedItem;
            int index = 0;
            for (int row = 0; row < rows && index < source.ChannelNames.Length; row++)
            {
                for (int column = 0; column < columns && index < source.ChannelNames.Length; column++)
                {
                    if (draft[row, column] == null)
                        draft[row, column] = new ChannelInput(source, index++);
                }
            }
            UpdateMapping();
            ShowCurrentBinding();
        }

        private void UpdateMapping(string message = null)
        {
            feedback = message;
            assigned = 0;
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    if (draft[row, column] != null)
                        assigned++;
                }
            }
            summary.Text = "共 " + (columns * rows) + " 格 · 已分配 " + assigned;
            baselineLabel.Text = "基线   " + (Baseline == null ? "0 V" : Baseline.Description);
            tips.SetToolTip(baselineLabel, Baseline == null ? "" : Baseline.Description);
            grid.Invalidate();
            UpdateButtons();
        }

        private void UpdateButtons()
        {
            bool ready = busyMessage == null;
            bool hasSource = files.SelectedIndex >= 0;
            bool hasCell = CurrentIndex >= 0 && CurrentIndex < rows * columns;
            columnCount.Enabled = rowCount.Enabled = grid.Enabled = addFiles.Enabled = ready;
            files.Enabled = ready && files.Items.Count > 0;
            sourceChannels.Enabled = ready && hasSource;
            bind.Enabled = ready && hasCell && hasSource && sourceChannels.SelectedIndex >= 0;
            clearCell.Enabled = ready && InputAt(CurrentIndex) != null;
            fill.Enabled = ready && hasSource && assigned < rows * columns;
            setBaseline.Enabled = ready && hasSource && sourceChannels.SelectedIndex >= 0;
            clearBaseline.Enabled = ready && Baseline != null;
            clearAll.Enabled = ready && assigned > 0;
            configurationName.Enabled = ready;
            exportPreset.Enabled = ready && ConfigurationName.Length > 0;
            presets.Enabled = ready;
            loadPreset.Enabled = ready && presets.SelectedItem is CustomGridPreset;
            apply.Enabled = ready;
            exit.Enabled = ready;
            status.Text = busyMessage ?? feedback ?? (assigned == 0 ? "所有通道显示为 0 V。" : "");
        }

        private void RefreshPresets(CustomGridPreset selection = null)
        {
            List<CustomGridPreset> saved;
            try { saved = presetStore.List(); }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }

            presets.BeginUpdate();
            try
            {
                presets.Items.Clear();
                if (saved.Count == 0)
                    presets.Items.Add("暂无预设");
                else
                    presets.Items.AddRange(saved.ToArray());
                int index = saved.FindIndex(preset => selection != null &&
                    string.Equals(preset.Path, selection.Path, StringComparison.OrdinalIgnoreCase));
                presets.SelectedIndex = Math.Max(0, index);
            }
            finally { presets.EndUpdate(); }
        }

        private void ExportPreset(object sender, EventArgs e)
        {
            string name = ConfigurationName;
            try
            {
                CustomGridPreset replacement = presetStore.List().Find(preset =>
                    string.Equals(preset.Name, name, StringComparison.OrdinalIgnoreCase));
                if (replacement != null &&
                    MessageBox.Show(this, "已保存同名预设“" + replacement.Name + "”。是否覆盖？", "导出配置",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                    return;

                CustomGridPreset exported = presetStore.Save(name, CopyInputs(), replacement, Baseline);
                RefreshPresets(exported);
                feedback = "已导出 “" + name + "”";
                UpdateButtons();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "无法导出配置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private async void LoadPreset(object sender, EventArgs e)
        {
            var preset = (CustomGridPreset)presets.SelectedItem;
            busyMessage = "正在载入预设和数据文件…";
            UpdateButtons();
            CustomGridMapping mapping;
            try { mapping = await Task.Run(() => presetStore.Load(preset)); }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing)
                    return;
                busyMessage = null;
                UpdateButtons();
                MessageBox.Show(this, ex.Message, "无法载入预设", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (IsDisposed || Disposing)
                return;

            ChannelInput[,] inputs = mapping.Inputs;
            Baseline = mapping.Baseline;
            var loaded = new Dictionary<string, ChannelSource>(StringComparer.OrdinalIgnoreCase);
            foreach (ChannelInput input in inputs)
            {
                if (input != null)
                    loaded[input.Source.Path] = input.Source;
            }
            if (Baseline != null)
                loaded[Baseline.Source.Path] = Baseline.Source;
            sources.RemoveAll(source => loaded.ContainsKey(source.Path));
            sources.AddRange(loaded.Values);
            UpdateFileSelector(sources.Count > 0 ? sources[0] : null);

            Array.Clear(draft, 0, draft.Length);
            columns = inputs.GetLength(1);
            rows = inputs.GetLength(0);
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                    draft[row, column] = inputs[row, column];
            }
            columnCount.ValueChanged -= ResizeGrid;
            rowCount.ValueChanged -= ResizeGrid;
            columnCount.Value = columns;
            rowCount.Value = rows;
            columnCount.ValueChanged += ResizeGrid;
            rowCount.ValueChanged += ResizeGrid;
            grid.RowCount = columns * rows;
            grid.CurrentCell = grid[0, 0];
            configurationName.Text = preset.Name;
            busyMessage = null;
            UpdateMapping("已载入 “" + preset.Name + "”");
            ShowCurrentBinding();
        }

        private async void AddFiles(object sender, EventArgs e)
        {
            string[] paths;
            using (OpenFileDialog dialog = Dashboard.CreateSignalFileDialog("添加输入数据", true))
            {
                ChannelSource selected = files.SelectedItem as ChannelSource;
                if (selected != null && selected.Path != null)
                    dialog.InitialDirectory = Path.GetDirectoryName(selected.Path);
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                paths = dialog.FileNames;
            }

            busyMessage = "正在读取输入文件…";
            UpdateButtons();
            var loaded = new List<ChannelSource>();
            var errors = new List<string>();
            await Task.Run(() =>
            {
                foreach (string path in paths)
                {
                    try { loaded.Add(Recording.LoadChannelSource(path)); }
                    catch (Exception ex) { errors.Add(Path.GetFileName(path) + "  " + ex.Message); }
                }
            });
            if (IsDisposed || Disposing)
                return;

            foreach (ChannelSource source in loaded)
                AddOrReplaceSource(source);
            if (loaded.Count > 0)
                UpdateFileSelector(loaded[0]);

            busyMessage = null;
            UpdateMapping();
            if (errors.Count > 0)
                MessageBox.Show(this, string.Join(Environment.NewLine, errors), loaded.Count == 0 ? "无法读取输入" : "部分输入读取失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void AddOrReplaceSource(ChannelSource source)
        {
            int index = sources.FindIndex(old => SameFile(old, source));
            if (index < 0)
            {
                sources.Add(source);
                return;
            }

            ChannelSource prior = sources[index];
            sources[index] = source;
            if (Baseline != null && Baseline.Source == prior)
                Baseline = Baseline.Index < source.ChannelNames.Length ? new ChannelInput(source, Baseline.Index) : null;
            for (int row = 0; row < draft.GetLength(0); row++)
            {
                for (int column = 0; column < draft.GetLength(1); column++)
                {
                    ChannelInput input = draft[row, column];
                    if (input != null && input.Source == prior)
                        draft[row, column] = input.Index < source.ChannelNames.Length ? new ChannelInput(source, input.Index) : null;
                }
            }
        }

        private ChannelInput[,] CopyInputs()
        {
            var inputs = new ChannelInput[rows, columns];
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                    inputs[row, column] = draft[row, column];
            }
            return inputs;
        }

        private async void Apply(object sender, EventArgs e)
        {
            ChannelInput[,] inputs = CopyInputs();
            ChannelInput baseline = Baseline;
            busyMessage = "正在应用网格…";
            UpdateButtons();
            Recording recording;
            try
            {
                recording = await Task.Run(() => Recording.CreateCustom(inputs, baseline));
            }
            catch (Exception ex)
            {
                if (IsDisposed || Disposing)
                    return;
                busyMessage = null;
                UpdateButtons();
                MessageBox.Show(this, ex.Message, "无法应用自定义网格", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (IsDisposed || Disposing)
                return;

            Inputs = inputs;
            Result = recording;
            DialogResult = DialogResult.OK;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                tips.Dispose();
            base.Dispose(disposing);
        }

        private static bool SameFile(ChannelSource first, ChannelSource second)
        {
            return string.Equals(first.Path, second.Path, StringComparison.OrdinalIgnoreCase);
        }

        private static NumericUpDown SizeField(string description)
        {
            return new NumericUpDown
            {
                AccessibleName = description,
                Minimum = 1,
                Maximum = Recording.MaximumGridSize,
                Font = Theme.Control,
                TextAlign = HorizontalAlignment.Center
            };
        }

        private static Label MakeLabel(string text)
        {
            return new Label
            {
                Text = text,
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Theme.Muted,
                AutoEllipsis = true,
                UseMnemonic = false
            };
        }

        private static ComboBox MakeSelector(string description)
        {
            return new ComboBox
            {
                AccessibleName = description,
                DropDownStyle = ComboBoxStyle.DropDownList,
                FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Card,
                MaxDropDownItems = 12
            };
        }
    }
}
