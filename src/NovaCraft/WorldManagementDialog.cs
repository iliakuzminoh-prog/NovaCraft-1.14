using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using NovaCraft.Services;

namespace NovaCraft;

internal sealed class WorldManagementDialog : Form
{
    private readonly string buildName;
    private readonly string minecraftVersion;
    private readonly string gameDirectory;
    private readonly string savesDirectory;

    private readonly DataGridView worldsGrid = new();
    private readonly TextBox searchBox = new();
    private readonly Label summaryLabel = new();
    private readonly Label detailsLabel = new();
    private readonly Label statusLabel = new();
    private readonly ProgressBar progressBar = new();

    private readonly Button refreshButton = new();
    private readonly Button openWorldButton = new();
    private readonly Button openSavesButton = new();
    private readonly Button backupButton = new();
    private readonly Button restoreButton = new();
    private readonly Button cancelButton = new();

    private IReadOnlyList<MinecraftWorldInfo> worlds = Array.Empty<MinecraftWorldInfo>();
    private CancellationTokenSource? activeOperation;
    private bool isBusy;
    private bool isClosing;

    public WorldManagementDialog(
        string gameDirectory,
        string buildName,
        string minecraftVersion)
    {
        Load += (_, _) => NovaCraft.Effects.NewYearOverlay.Attach(this);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(buildName);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);

        this.gameDirectory = Path.GetFullPath(gameDirectory);
        this.buildName = buildName;
        this.minecraftVersion = minecraftVersion;
        savesDirectory = Path.Combine(this.gameDirectory, "saves");

        Text = "Миры · " + buildName + " · NovaCraft";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(900, 560);
        Size = new Size(1160, 720);
        BackColor = Color.FromArgb(12, 16, 26);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.2f);
        AutoScaleMode = AutoScaleMode.Dpi;

        BuildInterface();

        Shown += async (_, _) => await RefreshWorldsAsync();
        FormClosing += (_, e) =>
        {
            if (activeOperation is not null)
            {
                e.Cancel = true;
                statusLabel.Text = "Отменяю текущую операцию перед закрытием окна…";
                activeOperation.Cancel();
                isClosing = true;
            }
        };
    }

    private void BuildInterface()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(16),
            BackColor = Color.Transparent
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));

        var header = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(22, 30, 48),
            Padding = new Padding(18, 12, 18, 10),
            Margin = new Padding(0, 0, 0, 10)
        };
        header.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(65, 82, 119), 1);
            e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, header.Width - 1), Math.Max(0, header.Height - 1));
        };

        var headerTitle = new Label
        {
            Text = "МИРЫ АКТИВНОЙ СБОРКИ",
            Dock = DockStyle.Top,
            Height = 34,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 16, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        };
        summaryLabel.Dock = DockStyle.Fill;
        summaryLabel.ForeColor = Color.FromArgb(177, 191, 215);
        summaryLabel.Font = new Font("Segoe UI", 8.8f);
        summaryLabel.TextAlign = ContentAlignment.MiddleLeft;
        summaryLabel.AutoEllipsis = true;
        header.Controls.Add(summaryLabel);
        header.Controls.Add(headerTitle);

        var searchPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 8)
        };
        var searchCaption = new Label
        {
            Text = "ПОИСК",
            Dock = DockStyle.Left,
            Width = 72,
            ForeColor = Color.FromArgb(153, 170, 197),
            Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        };
        searchBox.Dock = DockStyle.Fill;
        searchBox.BorderStyle = BorderStyle.FixedSingle;
        searchBox.BackColor = Color.FromArgb(22, 30, 47);
        searchBox.ForeColor = Color.White;
        searchBox.Font = new Font("Segoe UI", 9.2f);
        searchBox.Margin = Padding.Empty;
        searchBox.TextChanged += (_, _) => ApplyWorldFilter();
        searchPanel.Controls.Add(searchBox);
        searchPanel.Controls.Add(searchCaption);

        var listSurface = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(17, 24, 38),
            Padding = new Padding(8),
            Margin = new Padding(0, 0, 0, 10)
        };
        listSurface.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(51, 66, 94), 1);
            e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, listSurface.Width - 1), Math.Max(0, listSurface.Height - 1));
        };

        worldsGrid.Dock = DockStyle.Fill;
        worldsGrid.ReadOnly = true;
        worldsGrid.AllowUserToAddRows = false;
        worldsGrid.AllowUserToDeleteRows = false;
        worldsGrid.AllowUserToResizeRows = false;
        worldsGrid.AllowUserToOrderColumns = true;
        worldsGrid.MultiSelect = false;
        worldsGrid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        worldsGrid.RowHeadersVisible = false;
        worldsGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        worldsGrid.RowTemplate.Height = 40;
        worldsGrid.ColumnHeadersHeight = 40;
        worldsGrid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        worldsGrid.BackgroundColor = Color.FromArgb(15, 21, 34);
        worldsGrid.BorderStyle = BorderStyle.None;
        worldsGrid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        worldsGrid.GridColor = Color.FromArgb(42, 56, 80);
        worldsGrid.EnableHeadersVisualStyles = false;
        worldsGrid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        worldsGrid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(27, 37, 57);
        worldsGrid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(220, 229, 243);
        worldsGrid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 8.3f, FontStyle.Bold);
        worldsGrid.ColumnHeadersDefaultCellStyle.Padding = new Padding(8, 0, 8, 0);
        worldsGrid.DefaultCellStyle.BackColor = Color.FromArgb(17, 24, 38);
        worldsGrid.DefaultCellStyle.ForeColor = Color.FromArgb(224, 232, 245);
        worldsGrid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(47, 58, 84);
        worldsGrid.DefaultCellStyle.SelectionForeColor = Color.White;
        worldsGrid.DefaultCellStyle.Font = new Font("Segoe UI", 9f);
        worldsGrid.DefaultCellStyle.Padding = new Padding(8, 4, 8, 4);
        worldsGrid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(20, 28, 43);
        worldsGrid.SelectionChanged += (_, _) => UpdateButtons();

        worldsGrid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "МИР",
            FillWeight = 30,
            MinimumWidth = 160
        });
        worldsGrid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "РАЗМЕР",
            FillWeight = 15,
            MinimumWidth = 100
        });
        worldsGrid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "ФАЙЛЫ",
            FillWeight = 12,
            MinimumWidth = 72
        });
        worldsGrid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "ИЗМЕНЁН",
            FillWeight = 20,
            MinimumWidth = 145
        });
        worldsGrid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "СОСТОЯНИЕ СКАНА",
            FillWeight = 23,
            MinimumWidth = 155
        });

        listSurface.Controls.Add(worldsGrid);

        var footer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(20, 28, 44),
            Padding = new Padding(10, 8, 10, 8),
            Margin = Padding.Empty
        };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(51, 66, 94), 1);
            e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, footer.Width - 1), Math.Max(0, footer.Height - 1));
        };

        var actionRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 40,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };

        StyleButton(refreshButton, "Обновить список", 132);
        StyleButton(openWorldButton, "Папка мира", 112);
        StyleButton(openSavesButton, "Папка saves", 112);
        StyleButton(backupButton, "Создать ZIP", 122, accent: true);
        StyleButton(restoreButton, "Восстановить ZIP", 142, accent: true);
        StyleButton(cancelButton, "Отмена операции", 128, danger: true);

        refreshButton.Click += async (_, _) => await RefreshWorldsAsync();
        openWorldButton.Click += (_, _) => OpenSelectedWorld();
        openSavesButton.Click += (_, _) => OpenSavesDirectory();
        backupButton.Click += async (_, _) => await BackupSelectedWorldAsync();
        restoreButton.Click += async (_, _) => await RestoreWorldAsync();
        cancelButton.Click += (_, _) => activeOperation?.Cancel();

        actionRow.Controls.Add(cancelButton);
        actionRow.Controls.Add(restoreButton);
        actionRow.Controls.Add(backupButton);
        actionRow.Controls.Add(openSavesButton);
        actionRow.Controls.Add(openWorldButton);
        actionRow.Controls.Add(refreshButton);

        progressBar.Dock = DockStyle.Bottom;
        progressBar.Height = 7;
        progressBar.Style = ProgressBarStyle.Blocks;
        progressBar.Minimum = 0;
        progressBar.Maximum = 100;
        progressBar.Value = 0;
        progressBar.Margin = new Padding(0, 5, 0, 0);

        statusLabel.Dock = DockStyle.Fill;
        statusLabel.ForeColor = Color.FromArgb(174, 190, 214);
        statusLabel.Font = new Font("Segoe UI", 8.3f);
        statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        statusLabel.AutoEllipsis = true;

        footer.Controls.Add(statusLabel);
        footer.Controls.Add(progressBar);
        footer.Controls.Add(actionRow);

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(searchPanel, 0, 1);
        root.Controls.Add(listSurface, 0, 2);
        root.Controls.Add(footer, 0, 3);
        Controls.Add(root);

        UpdateButtons();
    }

    private static void StyleButton(
        Button button,
        string text,
        int width,
        bool accent = false,
        bool danger = false)
    {
        button.Text = text;
        button.Width = width;
        button.Height = 34;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = danger
            ? Color.FromArgb(105, 66, 76)
            : accent
                ? Color.FromArgb(91, 77, 146)
                : Color.FromArgb(61, 79, 111);
        button.FlatAppearance.MouseOverBackColor = danger
            ? Color.FromArgb(70, 43, 53)
            : accent
                ? Color.FromArgb(62, 53, 94)
                : Color.FromArgb(47, 60, 87);
        button.BackColor = danger
            ? Color.FromArgb(43, 31, 40)
            : accent
                ? Color.FromArgb(43, 36, 67)
                : Color.FromArgb(31, 43, 65);
        button.ForeColor = Color.FromArgb(239, 244, 252);
        button.Font = new Font("Segoe UI Semibold", 8.1f, FontStyle.Bold);
        button.UseVisualStyleBackColor = false;
        button.Cursor = Cursors.Hand;
        button.Margin = new Padding(5, 1, 0, 1);
    }

    private async Task RefreshWorldsAsync()
    {
        if (isBusy)
            return;

        SetBusy(true, "Сканирую миры активной сборки…");
        try
        {
            worlds = await WorldBackupService.ListWorldsAsync(savesDirectory);
            PopulateWorldGrid();

            var totalBytes = worlds.Sum(item => item.SizeBytes);
            var partial = worlds.Count(item => !item.ScanComplete);
            summaryLabel.Text =
                $"{buildName} · Minecraft {minecraftVersion} · {worlds.Count} миров · " +
                $"{FormatBytes(totalBytes)} · {savesDirectory}";

            statusLabel.Text = partial == 0
                ? "Сканирование завершено. Для резервного копирования закрой Minecraft."
                : $"Найдено {worlds.Count} миров; частично просканировано: {partial}. " +
                  "Недоступные папки и ссылки не обходились.";
        }
        catch (OperationCanceledException)
        {
            statusLabel.Text = "Сканирование отменено.";
        }
        catch (Exception ex)
        {
            worlds = Array.Empty<MinecraftWorldInfo>();
            PopulateWorldGrid();
            summaryLabel.Text = buildName + " · Minecraft " + minecraftVersion;
            statusLabel.Text = "Не удалось прочитать saves: " + ex.Message;
            MessageBox.Show(this, ex.Message, "Менеджер миров",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void PopulateWorldGrid()
    {
        var selectedName = GetSelectedWorld()?.FolderName;
        worldsGrid.Rows.Clear();

        foreach (var world in worlds)
        {
            var row = worldsGrid.Rows[worldsGrid.Rows.Add(
                world.FolderName,
                FormatBytes(world.SizeBytes),
                world.FilesScanned.ToString("N0"),
                world.LastWriteTimeUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm"),
                world.ScanComplete ? "Полный скан" : "Есть недоступные файлы")];
            row.Tag = world;
            row.Cells[0].ToolTipText = world.DirectoryPath;
            row.Cells[4].ToolTipText = world.ScanComplete
                ? "Все доступные файлы просканированы."
                : "Размер является нижней оценкой: часть папок или файлов недоступна.";
        }

        ApplyWorldFilter(selectedName);
    }

    private void ApplyWorldFilter(string? preferredSelection = null)
    {
        var query = searchBox.Text.Trim();
        foreach (DataGridViewRow row in worldsGrid.Rows)
        {
            if (row.Tag is not MinecraftWorldInfo world)
                continue;

            row.Visible = query.Length == 0 ||
                world.FolderName.Contains(query, StringComparison.CurrentCultureIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(preferredSelection))
        {
            foreach (DataGridViewRow row in worldsGrid.Rows)
            {
                if (row.Visible
                    && row.Tag is MinecraftWorldInfo world
                    && string.Equals(world.FolderName, preferredSelection, StringComparison.OrdinalIgnoreCase))
                {
                    row.Selected = true;
                    worldsGrid.CurrentCell = row.Cells[0];
                    break;
                }
            }
        }

        UpdateButtons();
    }

    private MinecraftWorldInfo? GetSelectedWorld() =>
        worldsGrid.SelectedRows.Count > 0
        && worldsGrid.SelectedRows[0].Tag is MinecraftWorldInfo world
            ? world
            : null;

    private void UpdateButtons()
    {
        var hasSelection = !isBusy && GetSelectedWorld() is not null;
        refreshButton.Enabled = !isBusy;
        openSavesButton.Enabled = !isBusy;
        openWorldButton.Enabled = hasSelection;
        backupButton.Enabled = hasSelection;
        restoreButton.Enabled = !isBusy;
        cancelButton.Enabled = isBusy && activeOperation is not null;
        searchBox.Enabled = !isBusy;
        worldsGrid.Enabled = !isBusy;
    }

    private void SetBusy(bool busy, string? message = null)
    {
        isBusy = busy;
        if (message is not null)
            statusLabel.Text = message;

        if (busy)
        {
            progressBar.Style = ProgressBarStyle.Marquee;
            progressBar.MarqueeAnimationSpeed = 24;
        }
        else
        {
            progressBar.Style = ProgressBarStyle.Blocks;
            progressBar.MarqueeAnimationSpeed = 0;
            progressBar.Value = 0;
        }

        UpdateButtons();
    }

    private void OpenSelectedWorld()
    {
        var world = GetSelectedWorld();
        if (world is null)
            return;

        OpenInExplorer(world.DirectoryPath);
    }

    private void OpenSavesDirectory()
    {
        try
        {
            Directory.CreateDirectory(savesDirectory);
            OpenInExplorer(savesDirectory);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Не удалось открыть папку saves",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OpenInExplorer(string path)
    {
        try
        {
            var info = new ProcessStartInfo("explorer.exe")
            {
                UseShellExecute = true
            };
            info.ArgumentList.Add(Path.GetFullPath(path));
            Process.Start(info);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Не удалось открыть папку",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async Task BackupSelectedWorldAsync()
    {
        var world = GetSelectedWorld();
        if (world is null || isBusy)
            return;

        var answer = MessageBox.Show(
            this,
            "Перед резервированием закрой Minecraft, чтобы мир не менялся во время чтения." +
            Environment.NewLine + Environment.NewLine +
            "Мир: " + world.FolderName +
            Environment.NewLine +
            "Оценка размера: " + FormatBytes(world.SizeBytes) +
            Environment.NewLine +
            "Файлов: " + world.FilesScanned.ToString("N0") +
            Environment.NewLine + Environment.NewLine +
            "Исходное сохранение останется на месте. Будет создан отдельный ZIP с SHA-256 для каждого файла.",
            "Создание резервной копии мира",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);

        if (answer != DialogResult.Yes)
            return;

        using var saveDialog = new SaveFileDialog
        {
            Title = "Сохранить резервную копию мира",
            Filter = "Архив мира NovaCraft (*.zip)|*.zip",
            DefaultExt = "zip",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = SanitizeFileName(world.FolderName) + "_" +
                       DateTime.Now.ToString("yyyyMMdd-HHmm") + ".zip"
        };

        if (saveDialog.ShowDialog(this) != DialogResult.OK)
            return;

        await RunOperationAsync(
            "Создаю резервную копию мира " + world.FolderName + "…",
            async (progress, token) =>
            {
                var result = await WorldBackupService.CreateBackupAsync(
                    savesDirectory,
                    world.FolderName,
                    minecraftVersion,
                    saveDialog.FileName,
                    progress,
                    token);

                var inspection = await WorldBackupService.InspectAsync(
                    result.BackupPath,
                    token);

                statusLabel.Text =
                    $"Архив создан и проверен: {inspection.FileCount} файлов, " +
                    $"{FormatBytes(inspection.UncompressedBytes)}, ZIP {FormatBytes(result.ArchiveBytes)}.";

                MessageBox.Show(
                    this,
                    "Резервная копия мира создана." +
                    Environment.NewLine + Environment.NewLine +
                    "Мир: " + result.WorldFolderName +
                    Environment.NewLine +
                    "Файлов: " + result.FileCount +
                    Environment.NewLine +
                    "Данные: " + FormatBytes(result.UncompressedBytes) +
                    Environment.NewLine +
                    "Размер ZIP: " + FormatBytes(result.ArchiveBytes) +
                    Environment.NewLine + Environment.NewLine +
                    result.BackupPath,
                    "NovaCraft · мир сохранён",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            });
    }

    private async Task RestoreWorldAsync()
    {
        if (isBusy)
            return;

        using var openDialog = new OpenFileDialog
        {
            Title = "Выбери ZIP резервной копии мира",
            Filter = "Архив мира NovaCraft (*.zip)|*.zip",
            CheckFileExists = true,
            Multiselect = false
        };

        if (openDialog.ShowDialog(this) != DialogResult.OK)
            return;

        WorldBackupInspection inspection;
        try
        {
            SetBusy(true, "Проверяю структуру ZIP и манифест резервной копии…");
            inspection = await WorldBackupService.InspectAsync(openDialog.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Архив не прошёл проверку",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            statusLabel.Text = "Архив отклонён: " + ex.Message;
            SetBusy(false);
            return;
        }
        finally
        {
            if (isBusy)
                SetBusy(false);
        }

        var initialName = GetAvailableRestoredName(inspection.WorldFolderName);
        var newName = PromptForWorldName(initialName);
        if (newName is null)
            return;

        try
        {
            WorldBackupService.ValidateWorldFolderName(newName);
        }
        catch (ArgumentException nameError)
        {
            MessageBox.Show(this, nameError.Message, "Недопустимое имя мира",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        var confirmation = MessageBox.Show(
            this,
            "Восстановить архив как отдельный мир?" +
            Environment.NewLine + Environment.NewLine +
            "Имя в архиве: " + inspection.WorldFolderName +
            Environment.NewLine +
            "Новое имя: " + newName +
            Environment.NewLine +
            "Minecraft в манифесте: " + inspection.MinecraftVersion +
            Environment.NewLine +
            "Архив создан: " + inspection.CreatedUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm") +
            Environment.NewLine +
            "Файлов: " + inspection.FileCount +
            Environment.NewLine +
            "Данные: " + FormatBytes(inspection.UncompressedBytes) +
            Environment.NewLine + Environment.NewLine +
            "Существующие миры не будут удалены или перезаписаны. Каждый файл будет проверен по SHA-256 перед публикацией новой папки.",
            "Подтверждение восстановления",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning);

        if (confirmation != DialogResult.Yes)
            return;

        string? restoredWorldName = null;
        long restoredBytes = 0;
        var restoredFileCount = 0;
        string? restoredDirectory = null;

        await RunOperationAsync(
            "Восстанавливаю мир " + newName + "…",
            async (progress, token) =>
            {
                var result = await WorldBackupService.RestoreAsNewWorldAsync(
                    openDialog.FileName,
                    savesDirectory,
                    newName,
                    progress,
                    token);

                restoredWorldName = result.WorldFolderName;
                restoredBytes = result.RestoredBytes;
                restoredFileCount = result.FileCount;
                restoredDirectory = result.WorldDirectory;
            });

        if (!string.IsNullOrWhiteSpace(restoredWorldName) && !IsDisposed)
        {
            // RunOperationAsync has released the busy state; now the list refresh
            // can execute instead of returning early because the window is busy.
            await RefreshWorldsAsync();
            searchBox.Clear();
            SelectWorld(restoredWorldName);

            statusLabel.Text =
                $"Мир восстановлен как «{restoredWorldName}»: " +
                $"{restoredFileCount} файлов, {FormatBytes(restoredBytes)}.";

            MessageBox.Show(
                this,
                "Мир восстановлен как отдельное сохранение." +
                Environment.NewLine + Environment.NewLine +
                "Имя: " + restoredWorldName +
                Environment.NewLine +
                "Файлов: " + restoredFileCount +
                Environment.NewLine +
                "Размер данных: " + FormatBytes(restoredBytes) +
                Environment.NewLine + Environment.NewLine +
                restoredDirectory,
                "NovaCraft · восстановление завершено",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
    }

    private async Task RunOperationAsync(
        string initialStatus,
        Func<IProgress<(int Completed, int Total, string CurrentFile)>, CancellationToken, Task> operation)
    {
        if (isBusy)
            return;

        using var cancellation = new CancellationTokenSource();
        activeOperation = cancellation;
        SetBusy(true, initialStatus);

        var progress = new Progress<(int Completed, int Total, string CurrentFile)>(value =>
        {
            if (IsDisposed || !isBusy || cancellation.IsCancellationRequested)
                return;

            if (value.Total > 0)
            {
                progressBar.Style = ProgressBarStyle.Blocks;
                progressBar.Maximum = Math.Max(1, value.Total);
                progressBar.Value = Math.Clamp(value.Completed, 0, progressBar.Maximum);
            }

            statusLabel.Text =
                $"{value.Completed}/{value.Total} · {value.CurrentFile}";
        });

        try
        {
            await operation(progress, cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            statusLabel.Text = "Операция отменена. Исходный мир не изменён.";
        }
        catch (Exception ex)
        {
            statusLabel.Text = "Операция остановлена: " + ex.Message;
            MessageBox.Show(this, ex.Message, "Операция с миром не завершена",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            if (ReferenceEquals(activeOperation, cancellation))
                activeOperation = null;

            SetBusy(false);
            if (isClosing && !IsDisposed)
            {
                isClosing = false;
                BeginInvoke(Close);
            }
        }
    }

    private void SelectWorld(string name)
    {
        foreach (DataGridViewRow row in worldsGrid.Rows)
        {
            if (row.Tag is MinecraftWorldInfo world
                && string.Equals(world.FolderName, name, StringComparison.OrdinalIgnoreCase))
            {
                row.Selected = true;
                worldsGrid.CurrentCell = row.Cells[0];
                break;
            }
        }

        UpdateButtons();
    }

    private string? PromptForWorldName(string initialName)
    {
        using var prompt = new Form
        {
            Text = "Имя восстановленного мира",
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            Width = 500,
            Height = 205,
            BackColor = Color.FromArgb(17, 21, 34),
            ForeColor = Color.White,
            Font = new Font("Segoe UI", 9f)
        };

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(16),
            BackColor = Color.Transparent
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        root.Controls.Add(new Label
        {
            Text = "Архив будет восстановлен в новой папке worlds.",
            Dock = DockStyle.Fill,
            ForeColor = Color.FromArgb(205, 214, 231),
            TextAlign = ContentAlignment.MiddleLeft
        }, 0, 0);

        var nameInput = new TextBox
        {
            Dock = DockStyle.Fill,
            Text = initialName,
            MaxLength = 96,
            BackColor = Color.FromArgb(25, 32, 49),
            ForeColor = Color.White,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 3, 0, 7)
        };
        root.Controls.Add(nameInput, 0, 1);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };

        var restore = new Button
        {
            Text = "Восстановить",
            Width = 122,
            Height = 34,
            DialogResult = DialogResult.OK,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(61, 51, 101),
            ForeColor = Color.White,
            UseVisualStyleBackColor = false
        };
        restore.FlatAppearance.BorderSize = 0;

        var cancel = new Button
        {
            Text = "Отмена",
            Width = 94,
            Height = 34,
            DialogResult = DialogResult.Cancel,
            FlatStyle = FlatStyle.Flat,
            BackColor = Color.FromArgb(38, 48, 70),
            ForeColor = Color.White,
            UseVisualStyleBackColor = false
        };

        buttons.Controls.Add(cancel);
        buttons.Controls.Add(restore);
        root.Controls.Add(buttons, 0, 2);

        prompt.Controls.Add(root);
        prompt.AcceptButton = restore;
        prompt.CancelButton = cancel;

        return prompt.ShowDialog(this) == DialogResult.OK
            ? nameInput.Text.Trim()
            : null;
    }

    private string GetAvailableRestoredName(string sourceName)
    {
        const string suffix = " (восстановлено)";
        var prefix = sourceName.Length > 96 - suffix.Length
            ? sourceName[..(96 - suffix.Length)].TrimEnd()
            : sourceName;

        var candidate = prefix + suffix;
        for (var number = 2; EntryExists(Path.Combine(savesDirectory, candidate)); number++)
        {
            var numberSuffix = " (" + number.ToString(
                System.Globalization.CultureInfo.InvariantCulture) + ")";
            var maxPrefix = 96 - numberSuffix.Length;
            candidate = prefix[..Math.Min(prefix.Length, maxPrefix)].TrimEnd() + numberSuffix;
        }

        return candidate;
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        var value = (double)Math.Max(0, bytes);
        var unit = 0;

        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return value.ToString(
            unit == 0 ? "0" : "0.##",
            System.Globalization.CultureInfo.CurrentCulture) + " " + units[unit];
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var safe = new string(value.Select(character =>
            invalid.Contains(character) || char.IsControl(character) ? '_' : character).ToArray()).Trim();

        return string.IsNullOrWhiteSpace(safe) ? "MinecraftWorld" : safe;
    }

    private static bool EntryExists(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }
}
