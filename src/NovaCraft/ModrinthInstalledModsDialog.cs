using NovaCraft.Services;

namespace NovaCraft;

internal sealed class ModrinthInstalledModsDialog : Form
{
    private readonly string modsDirectory;
    private readonly string minecraftVersion;
    private readonly string loader;
    private readonly DataGridView grid = new();
    private readonly Label summary = new();
    private readonly Label status = new();
    private readonly Button removeButton = new();
    private readonly Button refreshButton = new();
    private IReadOnlyList<ModrinthManagedModInfo> currentItems =
        Array.Empty<ModrinthManagedModInfo>();

    public ModrinthInstalledModsDialog(
        string modsDirectory,
        string minecraftVersion,
        string loader)
    {
        Load += (_, _) => NovaCraft.Effects.NewYearOverlay.Attach(this);
        this.modsDirectory = modsDirectory;
        this.minecraftVersion = minecraftVersion;
        this.loader = loader;

        Text = "Установленные моды Modrinth";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(760, 440);
        Size = new Size(920, 580);
        BackColor = Color.FromArgb(13, 16, 25);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5f);
        AutoScaleMode = AutoScaleMode.Dpi;

        grid.Dock = DockStyle.Fill;
        grid.Margin = Padding.Empty;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.AllowUserToOrderColumns = true;
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.RowHeadersVisible = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        grid.RowTemplate.Height = 38;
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
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 8.5f, FontStyle.Bold);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(8, 0, 8, 0);
        grid.DefaultCellStyle.BackColor = Color.FromArgb(17, 24, 38);
        grid.DefaultCellStyle.ForeColor = Color.FromArgb(224, 232, 245);
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(51, 57, 84);
        grid.DefaultCellStyle.SelectionForeColor = Color.White;
        grid.DefaultCellStyle.Font = new Font("Segoe UI", 9f);
        grid.DefaultCellStyle.Padding = new Padding(8, 4, 8, 4);
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(20, 28, 43);
        grid.SelectionChanged += (_, _) => removeButton.Enabled = grid.SelectedRows.Count > 0;
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Project ID", FillWeight = 22, MinimumWidth = 110 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Версия", FillWeight = 13, MinimumWidth = 82 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Файл", FillWeight = 27, MinimumWidth = 150 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Состояние", FillWeight = 20, MinimumWidth = 126 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Тип", FillWeight = 18, MinimumWidth = 92 });

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(14),
            Margin = Padding.Empty,
            BackColor = Color.Transparent
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 88));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));

        var header = new PremiumSurfacePanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(23, 30, 47),
            TopColor = Color.FromArgb(31, 42, 64),
            BottomColor = Color.FromArgb(20, 27, 43),
            OutlineColor = Color.FromArgb(52, 68, 97),
            CornerRadius = 16,
            Padding = new Padding(18, 12, 18, 10),
            Margin = new Padding(0, 0, 0, 10)
        };
        var headerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        headerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        headerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        headerLayout.Controls.Add(new Label
        {
            Text = "УСТАНОВЛЕННЫЕ МОДЫ",
            Dock = DockStyle.Fill,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 16, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        }, 0, 0);
        summary.Text = "Манифест текущего экземпляра Minecraft";
        summary.Dock = DockStyle.Fill;
        summary.ForeColor = Color.FromArgb(165, 181, 205);
        summary.Font = new Font("Segoe UI", 8.8f);
        summary.TextAlign = ContentAlignment.MiddleLeft;
        summary.Margin = Padding.Empty;
        headerLayout.Controls.Add(summary, 0, 1);
        header.Controls.Add(headerLayout);

        var gridSurface = new PremiumSurfacePanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(18, 25, 40),
            TopColor = Color.FromArgb(24, 33, 51),
            BottomColor = Color.FromArgb(16, 23, 37),
            OutlineColor = Color.FromArgb(49, 64, 92),
            CornerRadius = 16,
            Padding = new Padding(7),
            Margin = new Padding(0, 0, 0, 10)
        };
        gridSurface.Controls.Add(grid);

        var footer = new PremiumSurfacePanel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(22, 29, 45),
            TopColor = Color.FromArgb(29, 39, 59),
            BottomColor = Color.FromArgb(18, 25, 40),
            OutlineColor = Color.FromArgb(49, 64, 92),
            CornerRadius = 14,
            Padding = new Padding(10, 6, 10, 6),
            Margin = Padding.Empty
        };
        var footerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        footerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 310));
        status.Text = "Загружаю манифест…";
        status.Dock = DockStyle.Fill;
        status.AutoEllipsis = true;
        status.ForeColor = Color.FromArgb(177, 191, 213);
        status.Font = new Font("Segoe UI", 8.5f);
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Margin = new Padding(3, 0, 8, 0);

        void StyleButton(Button button, string iconKey, bool danger = false)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = danger
                ? Color.FromArgb(95, 65, 75)
                : Color.FromArgb(61, 79, 111);
            button.FlatAppearance.MouseOverBackColor = danger
                ? Color.FromArgb(70, 46, 57)
                : Color.FromArgb(48, 60, 86);
            button.BackColor = danger
                ? Color.FromArgb(43, 33, 43)
                : Color.FromArgb(34, 45, 68);
            button.ForeColor = Color.FromArgb(239, 244, 252);
            button.Font = new Font("Segoe UI Semibold", 8.4f, FontStyle.Bold);
            button.Cursor = Cursors.Hand;
            button.UseVisualStyleBackColor = false;
            button.TextImageRelation = TextImageRelation.ImageBeforeText;
            button.ImageAlign = ContentAlignment.MiddleLeft;
            button.Padding = new Padding(8, 0, 7, 0);
            button.Image = MainForm.CreateShellIconBitmap(
                iconKey, Color.FromArgb(203, 216, 237), 16);
            button.Disposed += (_, _) =>
            {
                button.Image?.Dispose();
                button.Image = null;
            };
        }

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };

        refreshButton.Text = "Обновить";
        refreshButton.Size = new Size(112, 38);
        refreshButton.Margin = new Padding(6, 1, 0, 1);
        StyleButton(refreshButton, "refresh");

        removeButton.Text = "Удалить выбранный";
        removeButton.Size = new Size(184, 38);
        removeButton.Margin = new Padding(6, 1, 0, 1);
        removeButton.Enabled = false;
        StyleButton(removeButton, "trash", danger: true);
        refreshButton.Click += async (_, _) => await RefreshAsync();
        removeButton.Click += async (_, _) => await RemoveSelectedAsync();

        actions.Controls.Add(removeButton);
        actions.Controls.Add(refreshButton);
        footerLayout.Controls.Add(status, 0, 0);
        footerLayout.Controls.Add(actions, 1, 0);
        footer.Controls.Add(footerLayout);

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(gridSurface, 0, 1);
        root.Controls.Add(footer, 0, 2);
        Controls.Add(root);

        Shown += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        SetControlsBusy(true);
        status.Text = "Проверяю манифест и SHA-512 файлов…";
        try
        {
            currentItems = await ModrinthModManagementService.InspectAsync(
                modsDirectory, minecraftVersion, loader);
            grid.Rows.Clear();

            foreach (var item in currentItems)
            {
                var row = grid.Rows[grid.Rows.Add(
                    item.Mod.ProjectId,
                    item.Mod.VersionNumber,
                    item.Mod.FileName,
                    StateText(item.State),
                    item.Mod.InstalledAsDependency ? "Зависимость" : "Основной мод")];
                row.Tag = item;
                row.Cells[3].ToolTipText = item.Detail;
            }

            var verified = currentItems.Count(item => item.State == ModrinthManagedFileState.Verified);
            var missing = currentItems.Count(item => item.State == ModrinthManagedFileState.Missing);
            var modified = currentItems.Count(item => item.State == ModrinthManagedFileState.Modified);
            summary.Text = $"{minecraftVersion} · {loader} · {currentItems.Count} записей";
            status.Text = $"Проверено: {verified} · отсутствует: {missing} · изменено/сомнительно: {modified}";
        }
        catch (Exception ex)
        {
            status.Text = "Не удалось прочитать манифест: " + ex.Message;
            MessageBox.Show(this, ex.Message, "Проверка установленных модов", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            SetControlsBusy(false);
        }
    }

    private async Task RemoveSelectedAsync()
    {
        if (grid.SelectedRows.Count == 0 ||
            grid.SelectedRows[0].Tag is not ModrinthManagedModInfo selected)
            return;

        var deleteFile = false;
        string message;

        switch (selected.State)
        {
            case ModrinthManagedFileState.Verified:
                deleteFile = true;
                message =
                    "JAR совпадает с SHA-512 в манифесте." + Environment.NewLine +
                    "Удалить его с диска и убрать запись из списка?" + Environment.NewLine + Environment.NewLine +
                    selected.Mod.FileName;
                break;
            case ModrinthManagedFileState.Missing:
                message =
                    "Файл уже отсутствует." + Environment.NewLine +
                    "Убрать устаревшую запись из манифеста?";
                break;
            default:
                message =
                    "Файл изменён или его путь выглядит подозрительно." + Environment.NewLine +
                    "NovaCraft не будет удалять такой файл." + Environment.NewLine +
                    "Убрать только запись из манифеста, оставив файл на диске?";
                break;
        }

        if (MessageBox.Show(this, message, "Подтверждение", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;

        SetControlsBusy(true);
        try
        {
            var result = await ModrinthModManagementService.RemoveAsync(
                modsDirectory,
                minecraftVersion,
                loader,
                selected.Mod.ProjectId,
                deleteFile);

            if (result is null)
                throw new InvalidOperationException("Запись уже отсутствует в манифесте.");
            if (!string.IsNullOrWhiteSpace(result.CleanupWarning))
                status.Text = result.CleanupWarning;
            else if (result.FileDeleted)
                status.Text = "Мод и запись манифеста удалены.";
            else
                status.Text = "Запись удалена; JAR на диске не изменялся.";

            await RefreshAsync();
        }
        catch (Exception ex)
        {
            status.Text = "Удаление остановлено: " + ex.Message;
            MessageBox.Show(this, ex.Message, "Удаление мода", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            SetControlsBusy(false);
        }
    }

    private void SetControlsBusy(bool busy)
    {
        refreshButton.Enabled = !busy;
        removeButton.Enabled = !busy && grid.SelectedRows.Count > 0;
        grid.Enabled = !busy;
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
    }

    private static string StateText(ModrinthManagedFileState state) => state switch
    {
        ModrinthManagedFileState.Verified => "Проверен SHA-512",
        ModrinthManagedFileState.Missing => "Файл отсутствует",
        _ => "Изменён / проверить вручную"
    };
}
