using System.Drawing;
using System.Text;
using System.Windows.Forms;
using NovaCraft.Services;

namespace NovaCraft;

internal sealed record ModrinthSelectedUpdate(
    ModrinthModUpdatePlan Plan,
    bool IncludeOptionalDependencies);

internal sealed class ModrinthUpdateSelectionDialog : Form
{
    private readonly DataGridView grid = new();
    private readonly TextBox details = new();
    private readonly Label selectionSummary = new();
    private readonly Button confirmButton = new();
    private readonly IReadOnlyList<ModrinthModUpdatePlan> plans;
    private readonly IReadOnlyList<string> blockedUpdates;

    public IReadOnlyList<ModrinthSelectedUpdate> SelectedItems =>
        grid.Rows
            .Cast<DataGridViewRow>()
            .Where(IsSelected)
            .Select(row => new ModrinthSelectedUpdate(
                (ModrinthModUpdatePlan)row.Tag!,
                row.Cells["IncludeOptional"].Value is bool includeOptional && includeOptional))
            .ToArray();

    public ModrinthUpdateSelectionDialog(
        IReadOnlyList<ModrinthModUpdatePlan> plans,
        IReadOnlyList<string>? blockedUpdates = null)
    {
        Load += (_, _) => NovaCraft.Effects.NewYearOverlay.Attach(this);
        this.plans = plans ?? throw new ArgumentNullException(nameof(plans));
        this.blockedUpdates = blockedUpdates ?? Array.Empty<string>();
        if (this.plans.Count == 0)
            throw new ArgumentException("Для выбора требуется хотя бы одно подготовленное обновление.", nameof(plans));

        Text = "Обновления Modrinth · выбор";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(850, 560);
        Size = new Size(1080, 710);
        BackColor = Color.FromArgb(13, 16, 25);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9f);
        AutoScaleMode = AutoScaleMode.Dpi;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 5,
            Padding = new Padding(14),
            BackColor = Color.Transparent
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 54));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 46));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));

        var header = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(27, 38, 60),
            Padding = new Padding(14, 7, 14, 7),
            Margin = new Padding(0, 0, 0, 8)
        };
        header.Controls.Add(new Label
        {
            Dock = DockStyle.Top,
            Height = 25,
            Text = "ОБНОВЛЕНИЯ ГОТОВЫ К ПРОВЕРКЕ",
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 12f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        });
        header.Controls.Add(new Label
        {
            Dock = DockStyle.Fill,
            Text = "Отметь нужные моды. Необязательные зависимости включаются отдельно для каждой строки.",
            ForeColor = Color.FromArgb(178, 194, 219),
            Font = new Font("Segoe UI", 8.5f),
            TextAlign = ContentAlignment.MiddleLeft
        });

        var toolbar = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 6)
        };
        var selectAll = CreateButton("Выбрать все", 110);
        var selectNone = CreateButton("Снять выбор", 112);
        selectAll.Location = new Point(0, 1);
        selectNone.Location = new Point(116, 1);
        selectAll.Click += (_, _) =>
        {
            foreach (DataGridViewRow row in grid.Rows)
                row.Cells["Selected"].Value = true;
            UpdateSelectionSummary();
        };
        selectNone.Click += (_, _) =>
        {
            foreach (DataGridViewRow row in grid.Rows)
                row.Cells["Selected"].Value = false;
            UpdateSelectionSummary();
        };

        selectionSummary.Dock = DockStyle.Right;
        selectionSummary.Width = 560;
        selectionSummary.TextAlign = ContentAlignment.MiddleRight;
        selectionSummary.ForeColor = Color.FromArgb(166, 184, 209);
        selectionSummary.Font = new Font("Segoe UI", 8.5f);
        selectionSummary.AutoEllipsis = true;
        selectionSummary.Text = this.blockedUpdates.Count == 0
            ? "Все найденные обновления прошли проверку зависимостей."
            : "Не подготовлено безопасно: " + this.blockedUpdates.Count +
              ". Причины указаны в описании.";
        toolbar.Controls.Add(selectAll);
        toolbar.Controls.Add(selectNone);
        toolbar.Controls.Add(selectionSummary);

        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = false;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.AllowUserToOrderColumns = false;
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.RowHeadersVisible = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        grid.RowTemplate.Height = 40;
        grid.ColumnHeadersHeight = 38;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.BackgroundColor = Color.FromArgb(16, 22, 35);
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = Color.FromArgb(43, 57, 82);
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(27, 37, 57);
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(220, 229, 243);
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 8.4f, FontStyle.Bold);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(7, 0, 7, 0);
        grid.DefaultCellStyle.BackColor = Color.FromArgb(17, 24, 38);
        grid.DefaultCellStyle.ForeColor = Color.FromArgb(224, 232, 245);
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(51, 57, 84);
        grid.DefaultCellStyle.SelectionForeColor = Color.White;
        grid.DefaultCellStyle.Font = new Font("Segoe UI", 8.8f);
        grid.DefaultCellStyle.Padding = new Padding(7, 4, 7, 4);
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(20, 28, 43);
        grid.EditMode = DataGridViewEditMode.EditOnEnter;

        grid.Columns.Add(new DataGridViewCheckBoxColumn
        {
            Name = "Selected",
            HeaderText = "Обновить",
            FillWeight = 8,
            MinimumWidth = 72,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Project",
            HeaderText = "Установленный мод",
            FillWeight = 21,
            MinimumWidth = 130,
            ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Version",
            HeaderText = "Версия",
            FillWeight = 15,
            MinimumWidth = 125,
            ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "File",
            HeaderText = "Новый файл",
            FillWeight = 25,
            MinimumWidth = 155,
            ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Required",
            HeaderText = "Зависимости",
            FillWeight = 12,
            MinimumWidth = 95,
            ReadOnly = true,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        grid.Columns.Add(new DataGridViewCheckBoxColumn
        {
            Name = "IncludeOptional",
            HeaderText = "Добавить optional",
            FillWeight = 12,
            MinimumWidth = 116,
            SortMode = DataGridViewColumnSortMode.NotSortable
        });
        grid.Columns["IncludeOptional"]!.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;

        foreach (var plan in this.plans)
        {
            var update = plan.Update;
            var requiredCount = plan.Resolution.RequiredFiles.Count(file => file.InstalledAsDependency);
            var readableName = Path.GetFileNameWithoutExtension(update.CurrentFileName);
            if (string.IsNullOrWhiteSpace(readableName))
                readableName = update.ProjectId;
            var rowIndex = grid.Rows.Add(
                true,
                readableName,
                update.CurrentVersionNumber + "  →  " + update.NewVersionNumber,
                update.NewFileName,
                requiredCount,
                false);
            var row = grid.Rows[rowIndex];
            row.Tag = plan;
            if (plan.Resolution.OptionalFiles.Count == 0)
            {
                row.Cells["IncludeOptional"].ReadOnly = true;
                row.Cells["IncludeOptional"].ToolTipText = "У этого обновления нет необязательных зависимостей.";
            }
            else
            {
                row.Cells["IncludeOptional"].ToolTipText =
                    "Добавить " + plan.Resolution.OptionalFiles.Count + " необязательных файлов и их зависимости.";
            }
        }

        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty)
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.CellValueChanged += (_, _) => UpdateSelectionSummary();
        grid.SelectionChanged += (_, _) => UpdateDetails();
        if (grid.Rows.Count > 0)
        {
            grid.Rows[0].Selected = true;
            grid.CurrentCell = grid.Rows[0].Cells["Project"];
        }

        details.Dock = DockStyle.Fill;
        details.Multiline = true;
        details.ReadOnly = true;
        details.WordWrap = true;
        details.ScrollBars = ScrollBars.Vertical;
        details.BorderStyle = BorderStyle.FixedSingle;
        details.BackColor = Color.FromArgb(16, 22, 35);
        details.ForeColor = Color.FromArgb(220, 230, 245);
        details.Font = new Font("Segoe UI", 8.8f);
        details.Margin = new Padding(0, 8, 0, 0);

        var detailSurface = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(20, 28, 43),
            Padding = new Padding(9),
            Margin = new Padding(0, 8, 0, 0)
        };
        detailSurface.Controls.Add(details);

        var footer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 8, 0, 0)
        };
        confirmButton.Text = "Обновить выбранные";
        confirmButton.Size = new Size(166, 38);
        confirmButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        confirmButton.Location = new Point(Width - 365, 4);
        confirmButton.FlatStyle = FlatStyle.Flat;
        confirmButton.FlatAppearance.BorderSize = 0;
        confirmButton.BackColor = Color.FromArgb(111, 83, 224);
        confirmButton.ForeColor = Color.White;
        confirmButton.Font = new Font("Segoe UI Semibold", 8.8f, FontStyle.Bold);
        confirmButton.UseVisualStyleBackColor = false;
        confirmButton.Click += (_, _) =>
        {
            if (SelectedItems.Count == 0)
            {
                MessageBox.Show(this, "Выбери хотя бы одно обновление.", "Нет выбранных модов",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            DialogResult = DialogResult.OK;
            Close();
        };

        var cancel = new Button
        {
            Text = "Отмена",
            Size = new Size(110, 38),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
            Location = new Point(Width - 185, 4),
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(38, 48, 70),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 8.8f, FontStyle.Bold),
            UseVisualStyleBackColor = false,
            DialogResult = DialogResult.Cancel
        };
        cancel.FlatAppearance.BorderSize = 1;
        cancel.FlatAppearance.BorderColor = Color.FromArgb(66, 82, 111);

        footer.Resize += (_, _) =>
        {
            cancel.Location = new Point(footer.ClientSize.Width - cancel.Width, 4);
            confirmButton.Location = new Point(cancel.Left - confirmButton.Width - 10, 4);
        };
        footer.Controls.Add(confirmButton);
        footer.Controls.Add(cancel);

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(toolbar, 0, 1);
        root.Controls.Add(grid, 0, 2);
        root.Controls.Add(detailSurface, 0, 3);
        root.Controls.Add(footer, 0, 4);
        Controls.Add(root);

        UpdateSelectionSummary();
        UpdateDetails();
        AcceptButton = confirmButton;
        CancelButton = cancel;
    }

    private static Button CreateButton(string label, int width)
    {
        var button = new Button
        {
            Text = label,
            Width = width,
            Height = 32,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(34, 45, 68),
            ForeColor = Color.FromArgb(235, 241, 250),
            Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Bold),
            UseVisualStyleBackColor = false,
            Cursor = Cursors.Hand
        };
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = Color.FromArgb(61, 79, 111);
        return button;
    }

    private static bool IsSelected(DataGridViewRow row) =>
        row.Cells["Selected"].Value is bool selected && selected;

    private void UpdateSelectionSummary()
    {
        var selectedCount = grid.Rows.Cast<DataGridViewRow>().Count(IsSelected);
        confirmButton.Enabled = selectedCount > 0;
        selectionSummary.Text = "Выбрано " + selectedCount + " из " + grid.Rows.Count;
    }

    private void UpdateDetails()
    {
        if (grid.CurrentRow?.Tag is not ModrinthModUpdatePlan plan)
        {
            details.Text = "Выбери обновление, чтобы посмотреть changelog и зависимости.";
            return;
        }

        var update = plan.Update;
        var text = new StringBuilder();
        text.AppendLine("Modrinth project ID: " + update.ProjectId);
        text.AppendLine(update.CurrentVersionNumber + "  →  " + update.NewVersionNumber);
        text.AppendLine("Текущий файл: " + update.CurrentFileName);
        text.AppendLine("Новый файл: " + update.NewFileName);
        text.AppendLine();
        text.AppendLine("CHANGELOG");
        text.AppendLine(string.IsNullOrWhiteSpace(update.Changelog)
            ? "Автор не предоставил описание изменений."
            : update.Changelog.Trim());
        text.AppendLine();

        AppendDependencies(
            text,
            "ОБЯЗАТЕЛЬНЫЕ ЗАВИСИМОСТИ",
            plan.Resolution.RequiredFiles.Where(file => file.InstalledAsDependency).ToArray());
        AppendDependencies(
            text,
            "НЕОБЯЗАТЕЛЬНЫЕ ЗАВИСИМОСТИ",
            plan.Resolution.OptionalFiles);

        if (plan.Resolution.UnresolvedOptional.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("НЕРАЗРЕШЁННЫЕ НЕОБЯЗАТЕЛЬНЫЕ ЗАВИСИМОСТИ");
            foreach (var issue in plan.Resolution.UnresolvedOptional)
                text.AppendLine("• " + (issue.FileName ?? issue.ProjectId) + ": " + issue.Reason);
        }

        if (plan.Resolution.IncompatibleDependencies.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("НЕСОВМЕСТИМОСТИ");
            foreach (var issue in plan.Resolution.IncompatibleDependencies)
                text.AppendLine("• " + issue);
        }

        if (blockedUpdates.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("НЕ ПОДГОТОВЛЕНЫ И НЕ БУДУТ ИЗМЕНЕНЫ");
            foreach (var issue in blockedUpdates)
                text.AppendLine("• " + issue);
        }

        text.AppendLine();
        text.AppendLine("Все выбранные файлы проверяются по SHA-512 до замены. Отмена во время загрузки оставляет старую версию.");
        details.Text = text.ToString();
    }

    private static void AppendDependencies(
        StringBuilder text,
        string heading,
        IReadOnlyList<ModrinthInstallableFile> files)
    {
        text.AppendLine(heading + " (" + files.Count + "):");
        foreach (var file in files)
            text.AppendLine("• " + file.FileName + " — " + file.VersionNumber);
        if (files.Count == 0)
            text.AppendLine("Нет.");
        text.AppendLine();
    }
}
