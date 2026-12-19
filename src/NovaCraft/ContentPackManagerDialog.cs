using System.Diagnostics;
using NovaCraft.Services;

namespace NovaCraft;

internal sealed class ContentPackManagerDialog : Form
{
    private readonly string gameDirectory;
    private readonly string packDirectory;
    private readonly InstalledContentPackKind kind;
    private readonly DataGridView grid = new();
    private readonly TextBox searchBox = new();
    private readonly Label summary = new();
    private readonly Label status = new();
    private readonly Button refreshButton = new();
    private readonly Button openFolderButton = new();
    private readonly Button openSelectedButton = new();
    private readonly Button toggleButton = new();

    private IReadOnlyList<InstalledContentPack> packs = Array.Empty<InstalledContentPack>();
    private bool isBusy;

    public ContentPackManagerDialog(
        string gameDirectory,
        InstalledContentPackKind kind)
    {
        Load += (_, _) => NovaCraft.Effects.NewYearOverlay.Attach(this);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDirectory);
        this.gameDirectory = Path.GetFullPath(gameDirectory);
        this.kind = kind;
        packDirectory = Path.Combine(
            this.gameDirectory,
            InstalledContentPackService.GetDirectoryName(kind));

        var title = kind == InstalledContentPackKind.ResourcePack
            ? "Менеджер ресурс-паков"
            : "Менеджер шейдеров";

        Text = title + " · Nova Craft";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(850, 500);
        Size = new Size(1120, 680);
        BackColor = Color.FromArgb(12, 16, 26);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.2f);
        AutoScaleMode = AutoScaleMode.Dpi;

        BuildInterface(title);
        Shown += async (_, _) => await RefreshAsync();
    }

    private void BuildInterface(string title)
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(16),
            BackColor = Color.Transparent
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 90));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));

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

        header.Controls.Add(new Label
        {
            Text = title.ToUpperInvariant(),
            Dock = DockStyle.Top,
            Height = 36,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 16, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        });

        summary.Dock = DockStyle.Fill;
        summary.ForeColor = Color.FromArgb(177, 191, 215);
        summary.Font = new Font("Segoe UI", 8.6f);
        summary.TextAlign = ContentAlignment.MiddleLeft;
        summary.AutoEllipsis = true;
        summary.Text = packDirectory;
        header.Controls.Add(summary);

        var searchPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 8)
        };
        var caption = new Label
        {
            Text = "ПОИСК",
            Dock = DockStyle.Left,
            Width = 70,
            ForeColor = Color.FromArgb(153, 170, 197),
            Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        };

        searchBox.Dock = DockStyle.Fill;
        searchBox.BorderStyle = BorderStyle.FixedSingle;
        searchBox.BackColor = Color.FromArgb(22, 30, 47);
        searchBox.ForeColor = Color.White;
        searchBox.Font = new Font("Segoe UI", 9.2f);
        searchBox.TextChanged += (_, _) => ApplyFilter();
        searchPanel.Controls.Add(searchBox);
        searchPanel.Controls.Add(caption);

        var gridSurface = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(17, 24, 38),
            Padding = new Padding(8),
            Margin = new Padding(0, 0, 0, 10)
        };
        gridSurface.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(51, 66, 94), 1);
            e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, gridSurface.Width - 1), Math.Max(0, gridSurface.Height - 1));
        };

        grid.Dock = DockStyle.Fill;
        grid.ReadOnly = true;
        grid.AllowUserToAddRows = false;
        grid.AllowUserToDeleteRows = false;
        grid.AllowUserToResizeRows = false;
        grid.AllowUserToOrderColumns = true;
        grid.MultiSelect = false;
        grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
        grid.RowHeadersVisible = false;
        grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        grid.RowTemplate.Height = 39;
        grid.ColumnHeadersHeight = 38;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.BackgroundColor = Color.FromArgb(15, 21, 34);
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = Color.FromArgb(42, 56, 80);
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(27, 37, 57);
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(220, 229, 243);
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 8.2f, FontStyle.Bold);
        grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(8, 0, 8, 0);
        grid.DefaultCellStyle.BackColor = Color.FromArgb(17, 24, 38);
        grid.DefaultCellStyle.ForeColor = Color.FromArgb(224, 232, 245);
        grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(47, 58, 84);
        grid.DefaultCellStyle.SelectionForeColor = Color.White;
        grid.DefaultCellStyle.Font = new Font("Segoe UI", 8.7f);
        grid.DefaultCellStyle.Padding = new Padding(7, 4, 7, 4);
        grid.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(20, 28, 43);
        grid.SelectionChanged += (_, _) => UpdateButtons();

        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "ПАКЕТ",
            FillWeight = 30,
            MinimumWidth = 180
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "ТИП",
            FillWeight = 12,
            MinimumWidth = 88
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "РАЗМЕР",
            FillWeight = 13,
            MinimumWidth = 92
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "ФАЙЛЫ",
            FillWeight = 10,
            MinimumWidth = 68
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "ПАПКА",
            FillWeight = 11,
            MinimumWidth = 90
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "ПРОВЕРКА",
            FillWeight = 24,
            MinimumWidth = 150
        });

        gridSurface.Controls.Add(grid);

        var footer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(20, 28, 44),
            Padding = new Padding(10, 7, 10, 7)
        };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(51, 66, 94), 1);
            e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, footer.Width - 1), Math.Max(0, footer.Height - 1));
        };

        var footerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };
        footerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 485));

        status.Dock = DockStyle.Fill;
        status.ForeColor = Color.FromArgb(177, 191, 213);
        status.Font = new Font("Segoe UI", 8.3f);
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.AutoEllipsis = true;
        status.Margin = new Padding(3, 0, 8, 0);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };

        StyleButton(refreshButton, "Обновить", 92);
        StyleButton(openFolderButton, "Открыть папку", 118);
        StyleButton(openSelectedButton, "Расположение", 118);
        StyleButton(toggleButton, "Отключить", 130, accent: true);

        refreshButton.Click += async (_, _) => await RefreshAsync();
        openFolderButton.Click += (_, _) => OpenFolder(packDirectory);
        openSelectedButton.Click += (_, _) => OpenSelected();
        toggleButton.Click += async (_, _) => await ToggleSelectedAsync();

        actions.Controls.Add(toggleButton);
        actions.Controls.Add(openSelectedButton);
        actions.Controls.Add(openFolderButton);
        actions.Controls.Add(refreshButton);
        footerLayout.Controls.Add(status, 0, 0);
        footerLayout.Controls.Add(actions, 1, 0);
        footer.Controls.Add(footerLayout);

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(searchPanel, 0, 1);
        root.Controls.Add(gridSurface, 0, 2);
        root.Controls.Add(footer, 0, 3);

        Controls.Add(root);
        UpdateButtons();
    }

    private static void StyleButton(Button button, string text, int width, bool accent = false)
    {
        button.Text = text;
        button.Width = width;
        button.Height = 35;
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 1;
        button.FlatAppearance.BorderColor = accent
            ? Color.FromArgb(91, 77, 146)
            : Color.FromArgb(61, 79, 111);
        button.FlatAppearance.MouseOverBackColor = accent
            ? Color.FromArgb(62, 53, 94)
            : Color.FromArgb(47, 60, 87);
        button.BackColor = accent
            ? Color.FromArgb(43, 36, 67)
            : Color.FromArgb(31, 43, 65);
        button.ForeColor = Color.FromArgb(239, 244, 252);
        button.Font = new Font("Segoe UI Semibold", 8.1f, FontStyle.Bold);
        button.UseVisualStyleBackColor = false;
        button.Cursor = Cursors.Hand;
        button.Margin = new Padding(5, 1, 0, 1);
    }

    private async Task RefreshAsync(bool allowWhileBusy = false)
    {
        if (isBusy && !allowWhileBusy)
            return;

        var selectedName = GetSelectedPack()?.Name;
        SetBusy(true, "Сканирую установленные пакеты и отключённые копии…");

        try
        {
            packs = await InstalledContentPackService.ListAsync(packDirectory, kind);
            grid.Rows.Clear();

            foreach (var pack in packs)
            {
                var row = grid.Rows[grid.Rows.Add(
                    pack.Name,
                    pack.IsDirectory ? "Папка" : "ZIP",
                    FormatBytes(pack.SizeBytes),
                    pack.FileCount.ToString("N0"),
                    pack.Storage == InstalledContentPackStorage.Enabled ? "Активная папка" : "Отключён",
                    ValidationText(pack.Validation))];
                row.Tag = pack;
                row.Cells[5].ToolTipText = pack.ValidationMessage;
            }

            var enabled = packs.Count(item => item.Storage == InstalledContentPackStorage.Enabled);
            var disabled = packs.Count(item => item.Storage == InstalledContentPackStorage.Disabled);
            var invalid = packs.Count(item =>
                item.Validation is InstalledContentPackValidation.InvalidArchive
                    or InstalledContentPackValidation.Unsafe);

            summary.Text =
                $"{Path.GetFileName(gameDirectory)} · {packDirectory} · {enabled} доступно · {disabled} отключено";
            status.Text =
                $"Доступно: {enabled} · отключено с сохранением файлов: {disabled} · повреждено/небезопасно: {invalid}.";

            if (!string.IsNullOrWhiteSpace(selectedName))
                SelectPack(selectedName);
            ApplyFilter();
        }
        catch (Exception ex)
        {
            packs = Array.Empty<InstalledContentPack>();
            grid.Rows.Clear();
            status.Text = "Не удалось прочитать пакеты: " + ex.Message;
            MessageBox.Show(this, ex.Message, "Менеджер пакетов",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void ApplyFilter()
    {
        var query = searchBox.Text.Trim();
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (row.Tag is InstalledContentPack pack)
                row.Visible = query.Length == 0 ||
                    pack.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase);
        }

        UpdateButtons();
    }

    private InstalledContentPack? GetSelectedPack() =>
        grid.SelectedRows.Count > 0
        && grid.SelectedRows[0].Tag is InstalledContentPack pack
            ? pack
            : null;

    private void SelectPack(string name)
    {
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (row.Tag is InstalledContentPack pack
                && string.Equals(pack.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                row.Selected = true;
                grid.CurrentCell = row.Cells[0];
                break;
            }
        }

        UpdateButtons();
    }

    private async Task ToggleSelectedAsync()
    {
        var selected = GetSelectedPack();
        if (selected is null || isBusy)
            return;

        var restoring = selected.Storage == InstalledContentPackStorage.Disabled;
        var action = restoring ? "восстановить" : "отключить";
        var message = restoring
            ? "Пакет будет возвращён в рабочую папку. Ни один файл не будет перезаписан."
            : "Пакет будет перемещён в .novacraft-disabled. Он не удаляется, его можно восстановить позже." +
              Environment.NewLine + Environment.NewLine +
              "Если пакет сейчас выбран в Minecraft, сначала отключи его в самой игре, чтобы не оставить активную ссылку на отсутствующий файл.";

        if (MessageBox.Show(
            this,
            $"{action.ToUpperInvariant()} пакет «{selected.Name}»?" +
            Environment.NewLine + Environment.NewLine + message,
            "Подтверждение",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        SetBusy(true, restoring ? "Восстанавливаю пакет…" : "Отключаю пакет без удаления…");
        try
        {
            var result = restoring
                ? await InstalledContentPackService.RestoreAsync(
                    packDirectory, selected.Name, kind)
                : await InstalledContentPackService.DisableAsync(
                    packDirectory, selected.Name, kind);

            await RefreshAsync(allowWhileBusy: true);
            SelectPack(result.Name);
            status.Text = restoring
                ? "Пакет восстановлен. Включение в Minecraft выполняется в самой игре."
                : "Пакет отключён перемещением. Исходные данные сохранены и доступны для восстановления.";
        }
        catch (Exception ex)
        {
            status.Text = "Операция остановлена: " + ex.Message;
            MessageBox.Show(this, ex.Message, "Пакет не изменён",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OpenSelected()
    {
        var selected = GetSelectedPack();
        if (selected is null)
            return;

        if (selected.IsDirectory)
        {
            OpenFolder(selected.FullPath);
            return;
        }

        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                UseShellExecute = true
            };
            startInfo.ArgumentList.Add("/select," + selected.FullPath);
            Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Не удалось открыть пакет",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            var startInfo = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                UseShellExecute = true
            };
            startInfo.ArgumentList.Add(Path.GetFullPath(path));
            Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Не удалось открыть папку",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void SetBusy(bool busy, string? message = null)
    {
        isBusy = busy;
        if (message is not null)
            status.Text = message;

        grid.Enabled = !busy;
        searchBox.Enabled = !busy;
        refreshButton.Enabled = !busy;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        var selected = GetSelectedPack();
        openFolderButton.Enabled = !isBusy;
        openSelectedButton.Enabled = !isBusy && selected is not null;
        toggleButton.Enabled = !isBusy && selected is not null &&
            selected.Validation != InstalledContentPackValidation.Unsafe;
        toggleButton.Text = selected?.Storage == InstalledContentPackStorage.Disabled
            ? "Восстановить"
            : "Отключить";
        refreshButton.Enabled = !isBusy;
    }

    private static string ValidationText(InstalledContentPackValidation validation) => validation switch
    {
        InstalledContentPackValidation.Valid => "Структура подтверждена",
        InstalledContentPackValidation.UnknownStructure => "Формат не подтверждён",
        InstalledContentPackValidation.InvalidArchive => "Архив повреждён",
        _ => "Небезопасный путь"
    };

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
}
