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
        private readonly Label hint = MakeLabel("选择一个显示位置，再从下方指定它的数据文件和通道。");
        private readonly Label selection = MakeLabel("");
        private readonly Label fileLabel = MakeLabel("数据文件");
        private readonly Label inputLabel = MakeLabel("文件内通道");
        private readonly Label status = MakeLabel("");
        private readonly DataGridView grid = new DataGridView();
        private readonly ComboBox files = MakeSelector("数据文件");
        private readonly ComboBox sourceChannels = MakeSelector("文件内通道");
        private readonly ActionButton addFiles = new ActionButton("添加文件…", Glyph.Folder);
        private readonly ActionButton clearAll = new ActionButton("清空分配", Glyph.None);
        private readonly ActionButton bind = new ActionButton("分配到选中格", Glyph.None);
        private readonly ActionButton clearCell = new ActionButton("清除此格", Glyph.None);
        private readonly ActionButton fill = new ActionButton("顺序填空", Glyph.None);
        private readonly ActionButton exit = new ActionButton("退出自定义", Glyph.None);
        private readonly ActionButton cancel = new ActionButton("取消", Glyph.None);
        private readonly ActionButton apply = new ActionButton("应用", Glyph.None, true);
        private readonly Panel footerDivider = new Panel { BackColor = Theme.Line, TabStop = false };
        private readonly ToolTip tips = new ToolTip();
        private readonly List<ChannelSource> sources = new List<ChannelSource>();
        private readonly ChannelInput[,] draft = new ChannelInput[Recording.MaximumGridSize, Recording.MaximumGridSize];
        private readonly bool canExit;
        private int columns;
        private int rows;
        private int assigned;
        private string busyMessage;

        public ChannelInput[,] Inputs { get; private set; }
        public Recording Result { get; private set; }

        public CustomGridDialog(Recording automatic, ChannelInput[,] previous, bool active)
        {
            canExit = active;
            Text = "自定义模式";
            AccessibleName = Text;
            Font = Theme.Control;
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(760, 548);
            MinimumSize = new Size(660, 460);
            MaximizeBox = false;
            MinimizeBox = false;
            ShowIcon = false;
            ShowInTaskbar = false;
            DoubleBuffered = true;

            SuspendLayout();
            columns = previous == null ? automatic.Columns : previous.GetLength(1);
            rows = previous == null ? automatic.Rows : previous.GetLength(0);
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
            grid.TabIndex = 4;
            files.TabIndex = 5;
            sourceChannels.TabIndex = 6;
            bind.TabIndex = 7;
            clearCell.TabIndex = 8;
            fill.TabIndex = 9;
            exit.TabIndex = 10;
            cancel.TabIndex = 11;
            apply.TabIndex = 12;

            columnCount.ValueChanged += (sender, args) => ResizeGrid();
            rowCount.ValueChanged += (sender, args) => ResizeGrid();
            addFiles.Click += AddFiles;
            bind.Click += (sender, args) => BindCurrent();
            clearCell.Click += (sender, args) => ClearCurrent();
            fill.Click += (sender, args) => FillEmpty();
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
            Controls.AddRange(new Control[] { columnsLabel, columnCount, rowsLabel, rowCount, summary, addFiles,
                clearAll, hint, grid, selection, fileLabel, files, inputLabel, sourceChannels, bind, clearCell,
                fill, footerDivider, status, exit, cancel, apply });
            grid.RowCount = columns * rows;
            grid.CurrentCell = grid[0, 0];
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
            hint.SetBounds(margin, 48, width, 20);
            grid.SetBounds(margin, 75, width, Math.Max(80, editor - 85));
            selection.SetBounds(margin, editor, width, 25);

            int split = margin + width * 3 / 5;
            fileLabel.SetBounds(margin, editor + 28, split - margin - 10, 18);
            files.SetBounds(margin, editor + 48, fileLabel.Width, files.PreferredHeight);
            inputLabel.SetBounds(split, editor + 28, right - split, 18);
            sourceChannels.SetBounds(split, editor + 48, inputLabel.Width, sourceChannels.PreferredHeight);
            bind.SetBounds(margin, editor + 80, 120, 30);
            clearCell.SetBounds(bind.Right + 8, bind.Top, 92, 30);
            fill.SetBounds(clearCell.Right + 8, bind.Top, 92, 30);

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

        private void ResizeGrid()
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

        private void UpdateMapping()
        {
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
            clearAll.Enabled = ready && assigned > 0;
            apply.Enabled = ready;
            exit.Enabled = ready;
            status.Text = busyMessage ?? (assigned == 0 ? "所有通道显示为 0 V。" : "");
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

        private async void Apply(object sender, EventArgs e)
        {
            var inputs = new ChannelInput[rows, columns];
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                    inputs[row, column] = draft[row, column];
            }

            busyMessage = "正在应用网格…";
            UpdateButtons();
            Recording recording;
            try
            {
                recording = await Task.Run(() => Recording.CreateCustom(inputs));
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
