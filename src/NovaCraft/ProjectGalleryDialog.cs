using System.Drawing;
using System.Net;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using NovaCraft.Services;

namespace NovaCraft;

/// <summary>
/// Displays provider-supplied project artwork. Images are fetched lazily,
/// redirects are checked at every hop, and the disk cache has a hard size cap.
/// </summary>
internal sealed class ProjectGalleryDialog : Form
{
    private const int MaximumImageBytes = 12 * 1024 * 1024;
    private const int MaximumRedirects = 3;
    private const long MaximumCacheBytes = 512L * 1024 * 1024;
    private const long CacheTrimTargetBytes = 384L * 1024 * 1024;
    private const int MaximumDecodedPixels = 60_000_000;

    private static readonly HttpClient ImageHttp = CreateHttpClient();
    private static readonly SemaphoreSlim CacheTrimGate = new(1, 1);

    private readonly IReadOnlyList<ProjectGalleryImage> images;
    private readonly ProjectImageProvider provider;
    private readonly PictureBox preview = new()
    {
        Dock = DockStyle.Fill,
        SizeMode = PictureBoxSizeMode.Zoom,
        BackColor = Color.FromArgb(8, 11, 18),
        Margin = new Padding(0)
    };
    private readonly Label counter = new()
    {
        AutoSize = true,
        ForeColor = Color.FromArgb(202, 212, 231),
        Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Bold),
        TextAlign = ContentAlignment.MiddleCenter
    };
    private readonly Label status = new()
    {
        AutoSize = true,
        ForeColor = Color.FromArgb(157, 173, 196),
        Font = new Font("Segoe UI", 8.5f),
        Text = "Галерея загружает выбранное изображение"
    };
    private readonly Button previous = new()
    {
        Text = "‹  Назад",
        Width = 112,
        Height = 36,
        FlatStyle = FlatStyle.Flat,
        BackColor = Color.FromArgb(38, 48, 68),
        ForeColor = Color.White,
        Margin = new Padding(4, 4, 12, 4)
    };
    private readonly Button next = new()
    {
        Text = "Вперёд  ›",
        Width = 112,
        Height = 36,
        FlatStyle = FlatStyle.Flat,
        BackColor = Color.FromArgb(92, 72, 184),
        ForeColor = Color.White,
        Margin = new Padding(12, 4, 4, 4)
    };
    private readonly Dictionary<int, Bitmap> loadedImages = new();
    private CancellationTokenSource? activeLoad;
    private readonly CancellationTokenSource lifetime = new();
    private int currentIndex;
    private bool isLoading;

    public ProjectGalleryDialog(
        string projectTitle,
        string providerName,
        ProjectImageProvider provider,
        IReadOnlyList<ProjectGalleryImage> images)
    {
        Load += (_, _) => NovaCraft.Effects.NewYearOverlay.Attach(this);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectTitle);
        ArgumentNullException.ThrowIfNull(images);

        if (images.Count == 0)
            throw new ArgumentException("Для проекта нет доступных изображений.", nameof(images));

        this.provider = provider;
        this.images = images
            .Where(item => item is not null
                && ProjectGalleryImageCatalog.IsAllowedUri(item.Uri, provider))
            .Take(ProjectGalleryImageCatalog.MaximumImagesPerProject)
            .ToArray();

        if (this.images.Count == 0)
            throw new ArgumentException("В галерее нет изображений с разрешённых доменов.", nameof(images));

        Text = projectTitle + " — галерея";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimumSize = new Size(760, 520);
        Size = new Size(1120, 760);
        BackColor = Color.FromArgb(12, 16, 25);
        ForeColor = Color.White;
        ShowInTaskbar = false;
        KeyPreview = true;

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(18),
            BackColor = Color.FromArgb(12, 16, 25)
        };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 62));

        var header = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.Transparent
        };
        var title = new Label
        {
            Dock = DockStyle.Top,
            Height = 30,
            Text = projectTitle,
            ForeColor = Color.White,
            Font = new Font("Segoe UI Semibold", 15f, FontStyle.Bold),
            AutoEllipsis = true
        };
        var subtitle = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 22,
            Text = providerName + "  ·  изображения из официальной галереи проекта",
            ForeColor = Color.FromArgb(154, 170, 194),
            Font = new Font("Segoe UI", 8.5f)
        };
        header.Controls.Add(subtitle);
        header.Controls.Add(title);

        var previewFrame = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(1),
            BackColor = Color.FromArgb(39, 52, 76),
            Margin = new Padding(0, 4, 0, 8)
        };
        previewFrame.Controls.Add(preview);

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 2,
            BackColor = Color.Transparent,
            Margin = Padding.Empty
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 132));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 42));

        var center = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
        counter.Dock = DockStyle.Top;
        counter.Height = 26;
        counter.TextAlign = ContentAlignment.MiddleCenter;
        status.Dock = DockStyle.Bottom;
        status.Height = 22;
        status.TextAlign = ContentAlignment.MiddleCenter;
        center.Controls.Add(status);
        center.Controls.Add(counter);

        previous.FlatAppearance.BorderSize = 0;
        next.FlatAppearance.BorderSize = 0;
        previous.Dock = DockStyle.Fill;
        next.Dock = DockStyle.Fill;
        previous.Click += (_, _) => _ = ShowImageAsync(currentIndex - 1);
        next.Click += (_, _) => _ = ShowImageAsync(currentIndex + 1);

        footer.Controls.Add(previous, 0, 0);
        footer.SetRowSpan(previous, 2);
        footer.Controls.Add(center, 1, 0);
        footer.SetRowSpan(center, 2);
        footer.Controls.Add(next, 2, 0);
        footer.SetRowSpan(next, 2);

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(previewFrame, 0, 1);
        root.Controls.Add(footer, 0, 2);
        Controls.Add(root);

        Shown += async (_, _) => await ShowImageAsync(0);
        FormClosing += (_, _) =>
        {
            lifetime.Cancel();
            activeLoad?.Cancel();
        };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Left && previous.Enabled)
            {
                e.SuppressKeyPress = true;
                _ = ShowImageAsync(currentIndex - 1);
            }
            else if (e.KeyCode == Keys.Right && next.Enabled)
            {
                e.SuppressKeyPress = true;
                _ = ShowImageAsync(currentIndex + 1);
            }
        };

        UpdateNavigation();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lifetime.Cancel();
            activeLoad?.Cancel();
            activeLoad?.Dispose();
            lifetime.Dispose();

            foreach (var bitmap in loadedImages.Values)
                bitmap.Dispose();

            loadedImages.Clear();
            preview.Image = null;
        }

        base.Dispose(disposing);
    }

    private async Task ShowImageAsync(int requestedIndex)
    {
        if (IsDisposed || requestedIndex < 0 || requestedIndex >= images.Count)
            return;

        activeLoad?.Cancel();
        currentIndex = requestedIndex;

        if (loadedImages.TryGetValue(requestedIndex, out var cachedBitmap))
        {
            preview.Image = cachedBitmap;
            status.Text = "Изображение открыто из памяти";
            isLoading = false;
            UpdateNavigation();
            return;
        }

        var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        activeLoad = operation;
        isLoading = true;
        status.Text = "Загружаю изображение с " + provider + "…";
        UpdateNavigation();

        try
        {
            var bitmap = await LoadImageAsync(images[requestedIndex], operation.Token);

            if (operation.IsCancellationRequested || IsDisposed || currentIndex != requestedIndex)
            {
                bitmap.Dispose();
                return;
            }

            loadedImages[requestedIndex] = bitmap;
            preview.Image = bitmap;
            status.Text = "Загружено: " + images[requestedIndex].Description;
            TrimMemoryImages(requestedIndex);
        }
        catch (OperationCanceledException)
        {
            // Moving to another gallery item or closing the dialog cancels the request.
        }
        catch (Exception ex)
        {
            if (!IsDisposed && !operation.IsCancellationRequested && currentIndex == requestedIndex)
                status.Text = "Не удалось загрузить изображение: " + ex.Message;
        }
        finally
        {
            if (ReferenceEquals(activeLoad, operation))
                activeLoad = null;

            operation.Dispose();

            if (!IsDisposed && currentIndex == requestedIndex)
            {
                isLoading = false;
                UpdateNavigation();
            }
        }
    }

    private void UpdateNavigation()
    {
        if (IsDisposed)
            return;

        previous.Enabled = !isLoading && currentIndex > 0;
        next.Enabled = !isLoading && currentIndex < images.Count - 1;
        counter.Text = (currentIndex + 1) + " / " + images.Count;
    }

    private void TrimMemoryImages(int keepIndex)
    {
        while (loadedImages.Count > 3)
        {
            var removeKey = loadedImages.Keys
                .Where(index => index != keepIndex)
                .OrderByDescending(index => Math.Abs(index - keepIndex))
                .FirstOrDefault(-1);

            if (removeKey < 0)
                return;

            var bitmap = loadedImages[removeKey];
            loadedImages.Remove(removeKey);
            bitmap.Dispose();
        }
    }

    private static async Task<Bitmap> LoadImageAsync(
        ProjectGalleryImage image,
        CancellationToken cancellationToken)
    {
        var cachePath = GetCachePath(image.Uri);
        byte[]? bytes = null;

        try
        {
            if (File.Exists(cachePath))
            {
                var info = new FileInfo(cachePath);
                if (info.Length is > 0 and <= MaximumImageBytes)
                    bytes = await File.ReadAllBytesAsync(cachePath, cancellationToken);
                else
                    File.Delete(cachePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            bytes = null;
        }

        if (bytes is not null)
        {
            try
            {
                return DecodeBitmap(bytes);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidDataException or System.Runtime.InteropServices.ExternalException)
            {
                bytes = null;
                TryDeleteFile(cachePath);
            }
        }

        bytes = await DownloadImageAsync(image.Uri, cancellationToken);
        var bitmap = DecodeBitmap(bytes);

        try
        {
            await SaveCacheAsync(cachePath, bytes, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // A cache failure must not prevent the user from seeing the image.
        }

        return bitmap;
    }

    private static Bitmap DecodeBitmap(byte[] bytes)
    {
        using var memory = new MemoryStream(bytes, writable: false);
        using var source = Image.FromStream(
            memory,
            useEmbeddedColorManagement: true,
            validateImageData: true);

        if (source.Width <= 0
            || source.Height <= 0
            || source.Width > 12_000
            || source.Height > 12_000
            || (long)source.Width * source.Height > MaximumDecodedPixels)
        {
            throw new InvalidDataException("Размер изображения превышает безопасный предел.");
        }

        return new Bitmap(source);
    }

    private static async Task<byte[]> DownloadImageAsync(
        Uri initialUri,
        CancellationToken cancellationToken)
    {
        var currentUri = initialUri;

        for (var redirect = 0; redirect <= MaximumRedirects; redirect++)
        {
            if (!ProjectGalleryImageCatalog.IsAllowedUri(currentUri, GetProviderForUri(currentUri)))
                throw new SecurityException("URL изображения не входит в список разрешённых CDN.");

            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            request.Headers.Accept.ParseAdd("image/avif,image/webp,image/png,image/jpeg,image/*;q=0.8");

            using var response = await ImageHttp.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            if (IsRedirect(response.StatusCode))
            {
                if (redirect == MaximumRedirects || response.Headers.Location is null)
                    throw new HttpRequestException("Слишком много перенаправлений при загрузке изображения.");

                var nextUri = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(currentUri, response.Headers.Location);

                if (!ProjectGalleryImageCatalog.IsAllowedUri(nextUri, GetProviderForUri(initialUri)))
                    throw new SecurityException("CDN перенаправил загрузку изображения на посторонний домен.");

                currentUri = nextUri;
                continue;
            }

            response.EnsureSuccessStatusCode();

            var finalUri = response.RequestMessage?.RequestUri ?? currentUri;
            if (!ProjectGalleryImageCatalog.IsAllowedUri(finalUri, GetProviderForUri(initialUri)))
                throw new SecurityException("Финальный адрес изображения не входит в список разрешённых CDN.");

            var contentType = response.Content.Headers.ContentType?.MediaType;
            if (contentType is null || !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("CDN вернул не изображение.");

            if (response.Content.Headers.ContentLength is long length
                && (length <= 0 || length > MaximumImageBytes))
            {
                throw new InvalidDataException("Размер изображения превышает лимит 12 МБ.");
            }

            return await ReadBoundedAsync(response.Content, cancellationToken);
        }

        throw new HttpRequestException("Не удалось получить изображение.");
    }

    private static ProjectImageProvider GetProviderForUri(Uri uri)
    {
        return uri.Host.Equals("media.forgecdn.net", StringComparison.OrdinalIgnoreCase)
            ? ProjectImageProvider.CurseForge
            : ProjectImageProvider.Modrinth;
    }

    private static bool IsRedirect(HttpStatusCode statusCode)
    {
        return statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Redirect
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;
    }

    private static async Task<byte[]> ReadBoundedAsync(
        HttpContent content,
        CancellationToken cancellationToken)
    {
        await using var input = await content.ReadAsStreamAsync(cancellationToken);
        using var output = new MemoryStream();
        var buffer = new byte[64 * 1024];

        while (true)
        {
            var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
            if (read == 0)
                break;

            if (output.Length + read > MaximumImageBytes)
                throw new InvalidDataException("Загруженное изображение превышает лимит 12 МБ.");

            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }

        if (output.Length == 0)
            throw new InvalidDataException("CDN вернул пустой файл изображения.");

        return output.ToArray();
    }

    private static string GetCachePath(Uri uri)
    {
        var cacheRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "NovaCraft",
            "cache",
            "project-gallery");

        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri)));
        return Path.Combine(cacheRoot, key + ".img");
    }

    private static async Task SaveCacheAsync(
        string cachePath,
        byte[] bytes,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(cachePath)
            ?? throw new InvalidOperationException("Не удалось определить папку кэша изображений.");

        Directory.CreateDirectory(directory);

        var temporary = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
            File.Move(temporary, cachePath, overwrite: true);
        }
        finally
        {
            TryDeleteFile(temporary);
        }

        await TrimDiskCacheAsync(directory, cancellationToken);
    }

    private static async Task TrimDiskCacheAsync(
        string directory,
        CancellationToken cancellationToken)
    {
        await CacheTrimGate.WaitAsync(cancellationToken);
        try
        {
            var files = new List<FileInfo>();
            long totalBytes = 0;

            foreach (var path in Directory.EnumerateFiles(directory, "*.img", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists)
                        continue;

                    totalBytes = checked(totalBytes + info.Length);
                    files.Add(info);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OverflowException)
                {
                    // An inaccessible cache entry is ignored and does not abort image loading.
                }
            }

            if (totalBytes <= MaximumCacheBytes)
                return;

            foreach (var file in files.OrderBy(item => item.LastWriteTimeUtc))
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    file.Delete();
                    totalBytes -= file.Length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Keep pruning other entries when one file is locked.
                }

                if (totalBytes <= CacheTrimTargetBytes)
                    break;
            }
        }
        finally
        {
            CacheTrimGate.Release();
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            UseCookies = false,
            MaxConnectionsPerServer = 4
        };

        var client = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "NovaCraft/1.14 (project gallery; https://github.com/iliakuzminoh-prog/NovaCraft-1.14)");
        return client;
    }
}
