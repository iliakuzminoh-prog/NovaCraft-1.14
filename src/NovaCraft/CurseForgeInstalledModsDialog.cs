using NovaCraft.Services;

namespace NovaCraft;

internal sealed class CurseForgeInstalledModsDialog : Form
{
    private readonly string modsDirectory;
    private readonly string minecraftVersion;
    private readonly string loader;
    private readonly DataGridView grid = new();
    private readonly Label summary = new();
    private readonly Label status = new();
    private readonly Button removeButton = new();
    private readonly Button refreshButton = new();
    private readonly Button checkUpdatesButton = new();
    private readonly Button updateSelectedButton = new();
    private readonly CurseForgeApiClient api;
    private readonly HttpClient downloadHttp;
    private readonly Func<string?> apiKeyProvider;

    private IReadOnlyList<CurseForgeManagedModInfo> currentItems =
        Array.Empty<CurseForgeManagedModInfo>();
    private Dictionary<int, CurseForgeModUpdatePlan> updatePlans = new();
    private readonly bool hasApiKey;
    private bool isBusy;

    public CurseForgeInstalledModsDialog(
        string modsDirectory,
        string minecraftVersion,
        string loader,
        CurseForgeApiClient api,
        HttpClient downloadHttp,
        Func<string?> apiKeyProvider)
    {
        Load += (_, _) => NovaCraft.Effects.NewYearOverlay.Attach(this);
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(minecraftVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(loader);

        this.modsDirectory = modsDirectory;
        this.minecraftVersion = minecraftVersion;
        this.loader = loader;
        this.api = api ?? throw new ArgumentNullException(nameof(api));
        this.downloadHttp = downloadHttp ?? throw new ArgumentNullException(nameof(downloadHttp));
        this.apiKeyProvider = apiKeyProvider ?? throw new ArgumentNullException(nameof(apiKeyProvider));
        hasApiKey = CanReadApiKey();

        Text = "Установленные моды CurseForge";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(800, 470);
        Size = new Size(1040, 620);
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
        grid.SelectionChanged += (_, _) => UpdateActionButtons();
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Mod ID",
            FillWeight = 11,
            MinimumWidth = 72
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Имя мода",
            FillWeight = 24,
            MinimumWidth = 150
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Версия / File ID",
            FillWeight = 18,
            MinimumWidth = 128
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "JAR",
            FillWeight = 27,
            MinimumWidth = 170
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Проверка файла",
            FillWeight = 17,
            MinimumWidth = 140
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "Обновление",
            FillWeight = 14,
            MinimumWidth = 118
        });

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
            TopColor = Color.FromArgb(44, 37, 33),
            BottomColor = Color.FromArgb(27, 27, 39),
            OutlineColor = Color.FromArgb(94, 70, 53),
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
            Text = "УСТАНОВЛЕННЫЕ МОДЫ CURSEFORGE",
            Dock = DockStyle.Fill,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 15.5f, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty
        }, 0, 0);
        summary.Text = "Манифест активного экземпляра Minecraft";
        summary.Dock = DockStyle.Fill;
        summary.ForeColor = Color.FromArgb(180, 184, 197);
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
        footerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 570));
        status.Text = "Манифест загружается…";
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
            button.Font = new Font("Segoe UI Semibold", 8.3f, FontStyle.Bold);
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

        refreshButton.Text = "Проверить файлы";
        refreshButton.Size = new Size(122, 38);
        refreshButton.Margin = new Padding(6, 1, 0, 1);
        StyleButton(refreshButton, "refresh");

        checkUpdatesButton.Text = "Проверить обновления";
        checkUpdatesButton.Size = new Size(133, 38);
        checkUpdatesButton.Margin = new Padding(6, 1, 0, 1);
        StyleButton(checkUpdatesButton, "search");
        checkUpdatesButton.Enabled = hasApiKey;

        updateSelectedButton.Text = "Обновить выбранный";
        updateSelectedButton.Size = new Size(136, 38);
        updateSelectedButton.Margin = new Padding(6, 1, 0, 1);
        StyleButton(updateSelectedButton, "download");
        updateSelectedButton.Enabled = false;

        removeButton.Text = "Удалить выбранный";
        removeButton.Size = new Size(148, 38);
        removeButton.Margin = new Padding(6, 1, 0, 1);
        removeButton.Enabled = false;
        StyleButton(removeButton, "trash", danger: true);

        refreshButton.Click += async (_, _) => await RefreshAsync();
        checkUpdatesButton.Click += async (_, _) => await CheckUpdatesAsync();
        updateSelectedButton.Click += async (_, _) => await ApplySelectedUpdateAsync();
        removeButton.Click += async (_, _) => await RemoveSelectedAsync();

        actions.Controls.Add(removeButton);
        actions.Controls.Add(updateSelectedButton);
        actions.Controls.Add(checkUpdatesButton);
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

    private bool CanReadApiKey()
    {
        try
        {
            return !string.IsNullOrWhiteSpace(apiKeyProvider());
        }
        catch
        {
            return false;
        }
    }

    private string ReadApiKey()
    {
        var key = apiKeyProvider();
        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException(
                "Для проверки обновлений нужен собственный одобренный API-ключ CurseForge. " +
                "Добавь его в настройках лаунчера.");

        return key;
    }

    private string BuildPlanDetails(CurseForgeModUpdatePlan plan)
    {
        var lines = new List<string>
        {
            "Доступная версия: " + plan.Candidate.VersionLabel,
            "File ID: " + plan.Candidate.FileId,
            "Файл: " + plan.Candidate.FileName
        };

        if (plan.MissingRequiredDependencies.Count > 0)
        {
            lines.Add(
                "Не найдены обязательные зависимости: " +
                string.Join(", ", plan.MissingRequiredDependencies));
        }

        if (plan.InstalledIncompatibilities.Count > 0)
        {
            lines.Add(
                "Конфликтует с установленными CurseForge-модами: " +
                string.Join(", ", plan.InstalledIncompatibilities));
        }

        lines.Add(plan.CanApply
            ? "Обновление прошло проверку зависимостей."
            : "Обновление заблокировано до устранения конфликтов.");

        return string.Join(Environment.NewLine, lines);
    }

    private async Task CheckUpdatesAsync()
    {
        if (!hasApiKey)
        {
            MessageBox.Show(
                this,
                "Для проверки обновлений нужен собственный одобренный API-ключ CurseForge. " +
                "Сохрани его в настройках лаунчера.",
                "CurseForge API",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        SetBusy(true);
        status.Text = "Проверяю стабильные обновления CurseForge для активной версии…";

        try
        {
            var plans = await CurseForgeModUpdateService.CheckAsync(
                api,
                ReadApiKey(),
                modsDirectory,
                minecraftVersion,
                loader);

            updatePlans = plans.ToDictionary(item => item.Current.ModId);

            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.Tag is not CurseForgeManagedModInfo item)
                    continue;

                if (!updatePlans.TryGetValue(item.Mod.ModId, out var plan))
                {
                    row.Cells[5].Value = "Актуально";
                    row.Cells[5].ToolTipText =
                        "Новая стабильная совместимая версия не найдена.";
                    continue;
                }

                row.Cells[5].Value = plan.CanApply ? "Доступно" : "Заблокировано";
                row.Cells[5].ToolTipText = BuildPlanDetails(plan);
            }

            var available = plans.Count(item => item.CanApply);
            var blocked = plans.Count(item => !item.CanApply);

            status.Text =
                "Доступно обновлений: " + available +
                "; заблокировано зависимостями/конфликтами: " + blocked +
                "; проверены только стабильные версии для " + minecraftVersion + " / " + loader + ".";

            if (plans.Count == 0)
                status.Text = "Подходящих стабильных обновлений CurseForge не найдено.";

            UpdateActionButtons();
        }
        catch (Exception ex)
        {
            updatePlans.Clear();
            foreach (DataGridViewRow row in grid.Rows)
            {
                row.Cells[5].Value = "Не проверено";
                row.Cells[5].ToolTipText = ex.Message;
            }

            status.Text = "Проверка обновлений остановлена: " + ex.Message;
            MessageBox.Show(
                this,
                ex.Message,
                "Проверка обновлений CurseForge",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task ApplySelectedUpdateAsync()
    {
        if (grid.SelectedRows.Count == 0
            || grid.SelectedRows[0].Tag is not CurseForgeManagedModInfo selected)
            return;

        if (!updatePlans.TryGetValue(selected.Mod.ModId, out var plan))
        {
            status.Text = "Сначала проверь обновления CurseForge.";
            return;
        }

        if (!plan.CanApply)
        {
            MessageBox.Show(
                this,
                BuildPlanDetails(plan),
                "Обновление заблокировано",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        if (selected.State != CurseForgeManagedFileState.Verified)
        {
            MessageBox.Show(
                this,
                "Текущий JAR не прошёл проверку целостности. Сначала восстанови или переустанови его.",
                "Обновление остановлено",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        var confirmation =
            "Обновить CurseForge-мод " + selected.Mod.DisplayName + "?" +
            Environment.NewLine + Environment.NewLine +
            selected.Mod.VersionLabel + "  →  " + plan.Candidate.VersionLabel +
            Environment.NewLine +
            "Новый файл: " + plan.Candidate.FileName +
            Environment.NewLine + Environment.NewLine +
            "Старый JAR будет временно сохранён. Новый файл пройдёт проверку размера и SHA-1, " +
            "манифест переключится только после успешной проверки." +
            Environment.NewLine +
            "Если операция сорвётся, NovaCraft попытается восстановить прежний JAR.";

        if (MessageBox.Show(
            this,
            confirmation,
            "Подтверждение обновления CurseForge",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        SetBusy(true);
        status.Text = "Обновляю " + selected.Mod.DisplayName + "…";

        try
        {
            var result = await CurseForgeModUpdateService.ApplyAsync(
                api,
                downloadHttp,
                ReadApiKey(),
                modsDirectory,
                minecraftVersion,
                loader,
                plan);

            await RefreshAsync();
            status.Text = result.CleanupWarning
                ?? "Обновлён " + result.Updated.DisplayName +
                    ": " + result.Previous.VersionLabel +
                    " → " + result.Updated.VersionLabel + ".";
        }
        catch (Exception ex)
        {
            status.Text = "Обновление остановлено: " + ex.Message;
            MessageBox.Show(
                this,
                ex.Message,
                "Обновление CurseForge",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            await RefreshAsync();
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task RefreshAsync()
    {
        updatePlans.Clear();
        SetBusy(true);
        status.Text = "Проверяю манифест и SHA-1 каждого управляемого JAR…";

        try
        {
            currentItems = await CurseForgeModManifestStore.InspectAsync(
                modsDirectory,
                minecraftVersion,
                loader);

            grid.Rows.Clear();
            foreach (var item in currentItems)
            {
                var row = grid.Rows[grid.Rows.Add(
                    item.Mod.ModId,
                    item.Mod.DisplayName,
                    item.Mod.VersionLabel + " / " + item.Mod.FileId,
                    item.Mod.FileName,
                    StateText(item.State),
                    hasApiKey ? "Не проверено" : "Нет API-ключа")];
                row.Tag = item;
                row.Cells[4].ToolTipText = item.Detail;
                row.Cells[5].ToolTipText = hasApiKey
                    ? "Нажми «Проверить обновления», чтобы сравнить с актуальными стабильными файлами CurseForge."
                    : "Добавь собственный API-ключ CurseForge в настройках лаунчера.";
            }

            var verified = currentItems.Count(item => item.State == CurseForgeManagedFileState.Verified);
            var missing = currentItems.Count(item => item.State == CurseForgeManagedFileState.Missing);
            var modified = currentItems.Count(item =>
                item.State is CurseForgeManagedFileState.Modified or CurseForgeManagedFileState.Unsafe);

            summary.Text = $"{minecraftVersion} · {loader} · {currentItems.Count} записей CurseForge";
            status.Text = $"Проверено: {verified} · отсутствует: {missing} · изменено/сомнительно: {modified}";
            if (!hasApiKey)
                status.Text += " · обновления требуют API-ключ CurseForge";
        }
        catch (Exception ex)
        {
            currentItems = Array.Empty<CurseForgeManagedModInfo>();
            grid.Rows.Clear();
            summary.Text = $"{minecraftVersion} · {loader}";
            status.Text = "Манифест не прочитан: " + ex.Message;
            MessageBox.Show(this, ex.Message, "Проверка CurseForge-модов",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task RemoveSelectedAsync()
    {
        if (grid.SelectedRows.Count == 0
            || grid.SelectedRows[0].Tag is not CurseForgeManagedModInfo selected)
            return;

        var message = selected.State switch
        {
            CurseForgeManagedFileState.Verified =>
                "JAR совпадает по размеру и SHA-1 с манифестом CurseForge." +
                Environment.NewLine + "Удалить JAR с диска и убрать запись манифеста?" +
                Environment.NewLine + Environment.NewLine + selected.Mod.FileName,
            CurseForgeManagedFileState.Missing =>
                "Файл уже отсутствует." + Environment.NewLine +
                "Убрать устаревшую запись из манифеста?",
            _ =>
                "Файл изменён или его путь выглядит небезопасно." + Environment.NewLine +
                "NovaCraft не будет удалять такой файл." + Environment.NewLine +
                "Убрать только запись из манифеста, оставив файл на диске?"
        };

        if (MessageBox.Show(
            this,
            message,
            "Подтверждение удаления",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        SetBusy(true);
        try
        {
            var result = await CurseForgeModManifestStore.RemoveAsync(
                modsDirectory,
                minecraftVersion,
                loader,
                selected.Mod.ModId);

            if (result is null)
                throw new InvalidOperationException("Запись уже отсутствует в манифесте CurseForge.");

            if (!string.IsNullOrWhiteSpace(result.Warning))
                status.Text = result.Warning;
            else if (result.FileDeleted)
                status.Text = "Проверенный CurseForge JAR и запись манифеста удалены.";
            else
                status.Text = "Запись манифеста удалена; файл на диске не изменялся.";

            await RefreshAsync();
        }
        catch (Exception ex)
        {
            status.Text = "Удаление остановлено: " + ex.Message;
            MessageBox.Show(this, ex.Message, "Удаление CurseForge-мода",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        isBusy = busy;
        refreshButton.Enabled = !busy;
        checkUpdatesButton.Enabled = !busy && hasApiKey;
        grid.Enabled = !busy;
        UpdateActionButtons();
        Cursor = busy ? Cursors.WaitCursor : Cursors.Default;
    }

    private void UpdateActionButtons()
    {
        var hasSelection = grid.SelectedRows.Count > 0
            && grid.SelectedRows[0].Tag is CurseForgeManagedModInfo;
        removeButton.Enabled = !isBusy && hasSelection;

        var canUpdate = false;
        if (!isBusy
            && hasApiKey
            && grid.SelectedRows.Count > 0
            && grid.SelectedRows[0].Tag is CurseForgeManagedModInfo selected
            && selected.State == CurseForgeManagedFileState.Verified
            && updatePlans.TryGetValue(selected.Mod.ModId, out var plan))
        {
            canUpdate = plan.CanApply;
        }

        updateSelectedButton.Enabled = canUpdate;
    }

    private static string StateText(CurseForgeManagedFileState state) => state switch
    {
        CurseForgeManagedFileState.Verified => "Проверен SHA-1",
        CurseForgeManagedFileState.Missing => "Файл отсутствует",
        CurseForgeManagedFileState.Modified => "Хеш / размер не совпадает",
        _ => "Путь небезопасен / недоступен"
    };
}
