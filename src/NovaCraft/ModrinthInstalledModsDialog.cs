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
        this.modsDirectory = modsDirectory;
        this.minecraftVersion = minecraftVersion;
        this.loader = loader;

        Text = "Установленные моды Modrinth";
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(760, 440);
        Size = new Size(920, 580);
        BackColor = Color.FromArgb(18, 19, 23);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5f);

        var header = new Panel { Dock = DockStyle.Top, Height = 88, BackColor = Color.FromArgb(18, 19, 23) };
        header.Controls.Add(new Label
        {
            Text = "Установленные моды",
            AutoSize = true,
            Location = new Point(16, 10),
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 18, FontStyle.Bold)
        });
        summary.Text = "Манифест текущего экземпляра Minecraft";
        summary.AutoSize = true;
        summary.Location = new Point(19, 48);
        summary.ForeColor = Color.FromArgb(165, 175, 194);
        header.Controls.Add(summary);

        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.RowHeadersVisible = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.BackgroundColor = Color.FromArgb(22, 24, 31);
        grid.BorderStyle = BorderStyle.None;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(31, 34, 45);
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
        grid.DefaultCellStyle.BackColor = Color.FromArgb(22, 24, 31);
        grid.DefaultCellStyle.ForeColor = Color.White;
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(57, 48, 86);
        grid.DefaultCellStyle.SelectionForeColor = Color.White;
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Project ID", FillWeight = 22 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Версия", FillWeight = 13 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Файл", FillWeight = 27 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Состояние", FillWeight = 20 });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Тип", FillWeight = 18 });
        grid.SelectionChanged += (_, _) => removeButton.Enabled = grid.SelectedRows.Count > 0;

        var footer = new Panel { Dock = DockStyle.Bottom, Height = 62, BackColor = Color.FromArgb(24, 26, 34) };
        status.Text = "Загружаю манифест…";
        status.AutoEllipsis = true;
        status.SetBounds(14, 20, 480, 24);
        status.ForeColor = Color.FromArgb(180, 190, 208);

        refreshButton.Text = "Обновить";
        refreshButton.SetBounds(585, 14, 110, 34);
        refreshButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        refreshButton.Click += async (_, _) => await RefreshAsync();

        removeButton.Text = "Удалить выбранный";
        removeButton.SetBounds(703, 14, 190, 34);
        removeButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        removeButton.Enabled = false;
        removeButton.Click += async (_, _) => await RemoveSelectedAsync();

        footer.Controls.Add(status);
        footer.Controls.Add(refreshButton);
        footer.Controls.Add(removeButton);
        Controls.Add(grid);
        Controls.Add(footer);
        Controls.Add(header);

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
