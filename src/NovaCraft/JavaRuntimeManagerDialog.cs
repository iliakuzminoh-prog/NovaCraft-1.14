using System.Diagnostics;
using NovaCraft.Services;

namespace NovaCraft;

internal sealed class JavaRuntimeManagerDialog : Form
{
    private sealed class CandidateRow
    {
        public required JavaRuntimeCandidate Candidate { get; set; }
        public JavaRuntimeDetails? Details { get; set; }
        public JavaRuntimeCompatibility? Compatibility { get; set; }
    }

    private readonly JavaRuntimeRequirement requirement;
    private readonly string? currentJavaPath;
    private readonly string? automaticJavaPath;
    private readonly DataGridView grid = new();
    private readonly Label requirementLabel = new();
    private readonly Label detailsLabel = new();
    private readonly Label statusLabel = new();
    private readonly ProgressBar progressBar = new();

    private readonly Button discoverButton = new();
    private readonly Button addButton = new();
    private readonly Button probeButton = new();
    private readonly Button openButton = new();
    private readonly Button automaticButton = new();
    private readonly Button useButton = new();

    private readonly Dictionary<string, CandidateRow> candidates =
        new(StringComparer.OrdinalIgnoreCase);

    private bool isBusy;

    public string? SelectedJavaPath { get; private set; }

    public JavaRuntimeManagerDialog(
        JavaRuntimeRequirement requirement,
        string? currentJavaPath,
        string? automaticJavaPath)
    {
        Load += (_, _) => NovaCraft.Effects.NewYearOverlay.Attach(this);
        this.requirement = requirement ?? throw new ArgumentNullException(nameof(requirement));
        this.currentJavaPath = currentJavaPath;
        this.automaticJavaPath = automaticJavaPath;

        Text = "Java Runtime Manager · Nova Craft";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(920, 590);
        Size = new Size(1180, 720);
        BackColor = Color.FromArgb(12, 16, 26);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.2f);
        AutoScaleMode = AutoScaleMode.Dpi;

        BuildInterface();
        Shown += async (_, _) => await DiscoverAsync();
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
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 90));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 108));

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
            Text = "JAVA RUNTIME MANAGER",
            Dock = DockStyle.Top,
            Height = 34,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 16, FontStyle.Bold),
            TextAlign = ContentAlignment.MiddleLeft
        });

        requirementLabel.Dock = DockStyle.Fill;
        requirementLabel.ForeColor = Color.FromArgb(177, 191, 215);
        requirementLabel.Font = new Font("Segoe UI", 8.8f);
        requirementLabel.TextAlign = ContentAlignment.MiddleLeft;
        requirementLabel.AutoEllipsis = true;
        requirementLabel.Text = requirement.MajorVersion is int major
            ? $"Требование Minecraft: Java {major}" +
              (string.IsNullOrWhiteSpace(requirement.Component) ? string.Empty : " · " + requirement.Component) +
              " · " + requirement.Source
            : "Требование Java не удалось определить по метаданным. Выбор runtime потребует подтверждения.";
        header.Controls.Add(requirementLabel);

        var toolbar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Color.Transparent,
            Margin = new Padding(0, 0, 0, 8)
        };

        StyleButton(discoverButton, "Найти Java", 118);
        StyleButton(addButton, "Добавить путь", 126);
        StyleButton(probeButton, "Проверить выбранную", 164, accent: true);
        StyleButton(openButton, "Открыть папку", 118);
        StyleButton(automaticButton, "Авто · CmlLib", 126);
        StyleButton(useButton, "Использовать выбранную", 176, accent: true);

        discoverButton.Click += async (_, _) => await DiscoverAsync();
        addButton.Click += (_, _) => AddFromFileDialog();
        probeButton.Click += async (_, _) => await ProbeSelectedAsync();
        openButton.Click += (_, _) => OpenSelectedFolder();
        automaticButton.Click += (_, _) => UseAutomaticRuntime();
        useButton.Click += (_, _) => UseSelectedRuntime();

        toolbar.Controls.AddRange(new Control[]
        {
            discoverButton, addButton, probeButton,
            openButton, automaticButton, useButton
        });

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
        grid.RowTemplate.Height = 40;
        grid.ColumnHeadersHeight = 40;
        grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
        grid.BackgroundColor = Color.FromArgb(15, 21, 34);
        grid.BorderStyle = BorderStyle.None;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.GridColor = Color.FromArgb(42, 56, 80);
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(27, 37, 57);
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(220, 229, 243);
        grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 8.3f, FontStyle.Bold);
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
            HeaderText = "JAVA EXECUTABLE",
            FillWeight = 33,
            MinimumWidth = 210
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "ИСТОЧНИК",
            FillWeight = 17,
            MinimumWidth = 125
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "ВЕРСИЯ",
            FillWeight = 13,
            MinimumWidth = 95
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "ПОСТАВЩИК",
            FillWeight = 16,
            MinimumWidth = 125
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "АРХИТЕКТУРА",
            FillWeight = 11,
            MinimumWidth = 90
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            HeaderText = "СОВМЕСТИМОСТЬ",
            FillWeight = 18,
            MinimumWidth = 135
        });

        listSurface.Controls.Add(grid);

        var footer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(20, 28, 44),
            Padding = new Padding(12, 8, 12, 8),
            Margin = Padding.Empty
        };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Color.FromArgb(51, 66, 94), 1);
            e.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, footer.Width - 1), Math.Max(0, footer.Height - 1));
        };

        detailsLabel.Dock = DockStyle.Fill;
        detailsLabel.ForeColor = Color.FromArgb(190, 201, 220);
        detailsLabel.Font = new Font("Segoe UI", 8.7f);
        detailsLabel.TextAlign = ContentAlignment.MiddleLeft;
        detailsLabel.AutoEllipsis = true;
        detailsLabel.Text =
            "Найденные установки сначала только отображаются. Выбери Java и нажми «Проверить выбранную» — " +
            "только тогда Nova Craft запустит java.exe для чтения версии и архитектуры.";

        statusLabel.Dock = DockStyle.Bottom;
        statusLabel.Height = 22;
        statusLabel.ForeColor = Color.FromArgb(148, 166, 194);
        statusLabel.Font = new Font("Segoe UI", 8.2f);
        statusLabel.TextAlign = ContentAlignment.MiddleLeft;

        progressBar.Dock = DockStyle.Bottom;
        progressBar.Height = 6;
        progressBar.Style = ProgressBarStyle.Blocks;
        progressBar.Minimum = 0;
        progressBar.Maximum = 100;

        footer.Controls.Add(detailsLabel);
        footer.Controls.Add(statusLabel);
        footer.Controls.Add(progressBar);

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(toolbar, 0, 1);
        root.Controls.Add(listSurface, 0, 2);
        root.Controls.Add(footer, 0, 3);

        Controls.Add(root);
        UpdateButtons();
    }

    private static void StyleButton(Button button, string text, int width, bool accent = false)
    {
        button.Text = text;
        button.Width = width;
        button.Height = 36;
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

    private async Task DiscoverAsync()
    {
        if (isBusy)
            return;

        SetBusy(true, "Ищу Java в стандартных папках, JAVA_HOME, PATH и реестре Windows…");
        try
        {
            var discovered = await Task.Run(
                () => JavaRuntimePathService.DiscoverCandidates());

            TryAddCandidate(currentJavaPath, "Текущая сборка");
            TryAddCandidate(automaticJavaPath, "CmlLib · автоматический runtime");

            foreach (var candidate in discovered)
                TryAddCandidate(candidate.ExecutablePath, candidate.Source);

            RenderCandidates();

            statusLabel.Text = candidates.Count == 0
                ? "Java не найдена. Добавь путь вручную или подготовь runtime через CmlLib."
                : $"Найдено Java-кандидатов: {candidates.Count}. Запуск проверки выполняется только вручную.";
        }
        catch (Exception ex)
        {
            statusLabel.Text = "Поиск Java завершился ошибкой: " + ex.Message;
            MessageBox.Show(this, ex.Message, "Поиск Java",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void TryAddCandidate(string? path, string source)
    {
        if (string.IsNullOrWhiteSpace(path))
            return;

        try
        {
            AddCandidate(path, source);
        }
        catch (Exception ex) when (
            ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // A stale current/automatic path must not stop discovery of other runtimes.
        }
    }

    private void AddFromFileDialog()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Выбери java.exe или javaw.exe",
            Filter = "Java runtime (java.exe;javaw.exe)|java.exe;javaw.exe|Исполняемые файлы (*.exe)|*.exe",
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog(this) != DialogResult.OK)
            return;

        try
        {
            AddCandidate(dialog.FileName, "Добавлен вручную");
            RenderCandidates(dialog.FileName);
            statusLabel.Text = "Java добавлена. Нажми «Проверить выбранную» для чтения версии.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Некорректный Java runtime",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void AddCandidate(string path, string source)
    {
        var validPath = JavaRuntimePathService.ValidateCustomPath(path);
        if (!candidates.TryGetValue(validPath, out var existing))
        {
            candidates.Add(validPath, new CandidateRow
            {
                Candidate = new JavaRuntimeCandidate(validPath, source)
            });
            return;
        }

        if (source is "Текущая сборка" or "CmlLib · автоматический runtime")
            existing.Candidate = existing.Candidate with { Source = source };
    }

    private void RenderCandidates(string? preferredPath = null)
    {
        var selectedPath = preferredPath ?? GetSelectedEntry()?.Candidate.ExecutablePath;
        grid.Rows.Clear();

        foreach (var entry in candidates.Values
            .OrderBy(item => item.Candidate.ExecutablePath, StringComparer.CurrentCultureIgnoreCase))
        {
            var runtime = entry.Details;
            var compatibility = entry.Compatibility;
            var state = compatibility is null
                ? "Не проверена"
                : CompatibilityText(compatibility.Level);

            var row = grid.Rows[grid.Rows.Add(
                entry.Candidate.ExecutablePath,
                entry.Candidate.Source,
                runtime?.Version ?? "—",
                runtime?.Vendor ?? "—",
                runtime is null
                    ? "—"
                    : runtime.Architecture +
                      (runtime.DataModelBits is int bits ? $" · {bits}-bit" : string.Empty),
                state)];
            row.Tag = entry;
            row.Cells[0].ToolTipText = entry.Candidate.ExecutablePath;
            row.Cells[5].ToolTipText = compatibility?.Message ?? "Проверка не запускалась.";

            if (compatibility?.Level == JavaRuntimeCompatibilityLevel.Exact)
                row.Cells[5].Style.ForeColor = Color.FromArgb(128, 205, 157);
            else if (compatibility?.Level is JavaRuntimeCompatibilityLevel.TooOld
                or JavaRuntimeCompatibilityLevel.NewerThanRequired
                or JavaRuntimeCompatibilityLevel.UnknownRequirement)
                row.Cells[5].Style.ForeColor = Color.FromArgb(226, 179, 105);
        }

        if (!string.IsNullOrWhiteSpace(selectedPath))
            SelectCandidate(selectedPath);

        UpdateButtons();
    }

    private void SelectCandidate(string path)
    {
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (row.Tag is CandidateRow entry
                && string.Equals(entry.Candidate.ExecutablePath, path, StringComparison.OrdinalIgnoreCase))
            {
                grid.ClearSelection();
                row.Selected = true;
                grid.CurrentCell = row.Cells[0];
                RenderDetails(entry);
                break;
            }
        }

        UpdateButtons();
    }

    private CandidateRow? GetSelectedEntry() =>
        grid.SelectedRows.Count > 0 && grid.SelectedRows[0].Tag is CandidateRow entry
            ? entry
            : null;

    private async Task ProbeSelectedAsync()
    {
        if (isBusy)
            return;

        var entry = GetSelectedEntry();
        if (entry is null)
            return;

        SetBusy(true, "Проверяю выбранную Java. Процесс получит тайм-аут 8 секунд…");
        try
        {
            var runtime = await JavaRuntimePathService.ProbeAsync(
                entry.Candidate.ExecutablePath,
                timeout: TimeSpan.FromSeconds(8));

            entry.Details = runtime;
            entry.Compatibility = JavaRuntimePathService.EvaluateCompatibility(runtime, requirement);

            RenderCandidates(entry.Candidate.ExecutablePath);
            RenderDetails(entry);

            statusLabel.Text = entry.Compatibility.Level switch
            {
                JavaRuntimeCompatibilityLevel.Exact => "Версия Java соответствует требованию Minecraft.",
                JavaRuntimeCompatibilityLevel.TooOld => "Эта Java слишком старая. Выбрать её для запуска нельзя.",
                JavaRuntimeCompatibilityLevel.NewerThanRequired => "Версия новее требуемой. Для выбора понадобится подтверждение.",
                _ => "Требование неизвестно. Для выбора понадобится подтверждение."
            };
        }
        catch (Exception ex)
        {
            entry.Details = null;
            entry.Compatibility = null;
            RenderCandidates(entry.Candidate.ExecutablePath);
            detailsLabel.Text = "Не удалось проверить этот runtime." + Environment.NewLine + ex.Message;
            statusLabel.Text = "Проверка Java не пройдена.";
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void RenderDetails(CandidateRow entry)
    {
        if (entry.Details is not JavaRuntimeDetails runtime)
        {
            detailsLabel.Text =
                entry.Candidate.ExecutablePath +
                Environment.NewLine +
                "Источник: " + entry.Candidate.Source +
                Environment.NewLine +
                "Runtime пока не запускался. Нажми «Проверить выбранную».";
            return;
        }

        var compatibility = entry.Compatibility;
        var bits = runtime.DataModelBits is int dataModel
            ? dataModel + "-bit"
            : "разрядность не определена";
        var compatibilityText = compatibility?.Message ?? "Совместимость не рассчитана.";
        var memoryWarning = runtime.DataModelBits == 32
            ? Environment.NewLine + "Внимание: 32-битная Java ограничивает доступный размер heap."
            : string.Empty;

        detailsLabel.Text =
            $"Java {runtime.Version} · {runtime.Vendor} · {runtime.Architecture} · {bits}" +
            Environment.NewLine +
            "Java Home: " + runtime.JavaHome +
            Environment.NewLine +
            compatibilityText +
            memoryWarning;
    }

    private void OpenSelectedFolder()
    {
        var entry = GetSelectedEntry();
        if (entry is null)
            return;

        try
        {
            var directory = Path.GetDirectoryName(entry.Candidate.ExecutablePath);
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return;

            var startInfo = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                UseShellExecute = true
            };
            startInfo.ArgumentList.Add(directory);
            Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Не удалось открыть папку Java",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void UseAutomaticRuntime()
    {
        SelectedJavaPath = string.Empty;
        DialogResult = DialogResult.OK;
        Close();
    }

    private void UseSelectedRuntime()
    {
        var entry = GetSelectedEntry();
        if (entry?.Details is null || entry.Compatibility is null)
        {
            MessageBox.Show(this,
                "Сначала проверь выбранный runtime. Непроверенные установки нельзя назначить сборке.",
                "Java не проверена", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        if (!entry.Compatibility.CanUse)
        {
            MessageBox.Show(this, entry.Compatibility.Message,
                "Java несовместима", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        if (entry.Compatibility.RequiresConfirmation)
        {
            var answer = MessageBox.Show(
                this,
                entry.Compatibility.Message + Environment.NewLine + Environment.NewLine +
                "Назначить эту Java активной сборке?",
                "Подтверждение совместимости",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning);

            if (answer != DialogResult.Yes)
                return;
        }

        SelectedJavaPath = entry.Candidate.ExecutablePath;
        DialogResult = DialogResult.OK;
        Close();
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

    private void UpdateButtons()
    {
        var selected = GetSelectedEntry();
        discoverButton.Enabled = !isBusy;
        addButton.Enabled = !isBusy;
        probeButton.Enabled = !isBusy && selected is not null;
        openButton.Enabled = !isBusy && selected is not null;
        automaticButton.Enabled = !isBusy;
        useButton.Enabled = !isBusy &&
            selected?.Details is not null &&
            selected.Compatibility?.CanUse == true;
        grid.Enabled = !isBusy;
    }

    private static string CompatibilityText(JavaRuntimeCompatibilityLevel level) => level switch
    {
        JavaRuntimeCompatibilityLevel.Exact => "Совместима",
        JavaRuntimeCompatibilityLevel.NewerThanRequired => "Новее требования",
        JavaRuntimeCompatibilityLevel.TooOld => "Слишком старая",
        _ => "Требование неизвестно"
    };
}
