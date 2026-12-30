using System.Collections.ObjectModel;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NothingExplorer.Core.Helpers;
using NothingExplorer.Core.Interfaces;

namespace NothingExplorer.ViewModels;

public enum QuickLookKind
{
    None,
    Image,
    Media,
    CodeOrText,
    Markdown,
    Pdf,
    Archive,
    FolderOrBinary
}

public sealed record ArchiveEntryRow(string Path, string FormattedSize, string CompressedSize, bool IsDirectory);

public sealed partial class QuickLookViewModel : ObservableObject
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".ico", ".tif", ".tiff"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".avi", ".wmv", ".webm"
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg"
    };

    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".xaml", ".xml", ".json", ".js", ".ts", ".tsx", ".jsx", ".py", ".cpp", ".c", ".h", ".hpp",
        ".java", ".go", ".rs", ".css", ".scss", ".html", ".htm", ".ps1", ".bat", ".cmd", ".sh",
        ".sql", ".yml", ".yaml", ".toml", ".ini", ".cfg", ".txt", ".log", ".csproj", ".sln", ".gitignore"
    };

    private static readonly Regex TokenRegex = new(
        @"(?<comment>//[^\n]*|#[^\n]*|/\*[\s\S]*?\*/)|(?<string>""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*')|(?<keyword>\b(?:public|private|protected|internal|class|struct|record|interface|enum|namespace|using|async|await|return|if|else|switch|case|for|foreach|while|try|catch|finally|new|var|const|static|readonly|sealed|void|bool|int|long|double|string|true|false|null|def|import|from|function|let|export|default|SELECT|FROM|WHERE|INSERT|UPDATE|DELETE)\b)|(?<number>\b\d+(?:\.\d+)?\b)",
        RegexOptions.Compiled);

    private readonly IIconService _iconService;
    private readonly IShellService _shellService;
    private CancellationTokenSource? _loadCts;
    private string _rawTextContent = string.Empty;

    public ObservableCollection<ArchiveEntryRow> ArchiveEntries { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private QuickLookKind _kind = QuickLookKind.None;

    [ObservableProperty]
    private bool _isAudioOnly;

    [ObservableProperty]
    private string _fileName = string.Empty;

    [ObservableProperty]
    private string _fullPath = string.Empty;

    [ObservableProperty]
    private string _extensionBadge = string.Empty;

    [ObservableProperty]
    private string _telemetrySubtitle = string.Empty;

    [ObservableProperty]
    private BitmapSource? _previewImage;

    [ObservableProperty]
    private Uri? _mediaSource;

    [ObservableProperty]
    private FlowDocument? _formattedDocument;

    [ObservableProperty]
    private string _summaryDetails = string.Empty;

    [ObservableProperty]
    private string _positionTelemetry = string.Empty;

    [ObservableProperty]
    private double _imageZoom = 1.0;

    [ObservableProperty]
    private double _imageRotation;

    [ObservableProperty]
    private double _documentFontSize = 12.5;

    [ObservableProperty]
    private string _copyButtonLabel = "COPY";

    public string ZoomPercentLabel => $"{Math.Round(ImageZoom * 100):0}%";
    public double ModalWidth => IsExpanded ? 1180 : 880;
    public double ModalHeight => IsExpanded ? 760 : 620;

    public event EventHandler<int>? NavigateRelativeRequested;

    public QuickLookViewModel(IIconService iconService, IShellService shellService)
    {
        _iconService = iconService;
        _shellService = shellService;
    }

    partial void OnImageZoomChanged(double value) => OnPropertyChanged(nameof(ZoomPercentLabel));
    partial void OnIsExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(ModalWidth));
        OnPropertyChanged(nameof(ModalHeight));
    }

    partial void OnDocumentFontSizeChanged(double value)
    {
        if (FormattedDocument is not null)
        {
            FormattedDocument.FontSize = value;
        }
    }

    [RelayCommand]
    private void NavigatePrevious() => NavigateRelativeRequested?.Invoke(this, -1);

    [RelayCommand]
    private void NavigateNext() => NavigateRelativeRequested?.Invoke(this, +1);

    [RelayCommand]
    private void ToggleExpand() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private void ZoomIn() => ImageZoom = Math.Clamp(ImageZoom + 0.25, 0.25, 4.0);

    [RelayCommand]
    private void ZoomOut() => ImageZoom = Math.Clamp(ImageZoom - 0.25, 0.25, 4.0);

    [RelayCommand]
    private void ResetZoom()
    {
        ImageZoom = 1.0;
        ImageRotation = 0;
    }

    [RelayCommand]
    private void RotateRight() => ImageRotation = (ImageRotation + 90) % 360;

    [RelayCommand]
    private void IncreaseFont() => DocumentFontSize = Math.Clamp(DocumentFontSize + 1.5, 10, 24);

    [RelayCommand]
    private void DecreaseFont() => DocumentFontSize = Math.Clamp(DocumentFontSize - 1.5, 10, 24);

    [RelayCommand]
    private async Task CopyTextAsync()
    {
        if (string.IsNullOrEmpty(_rawTextContent)) return;
        Clipboard.SetText(_rawTextContent);
        CopyButtonLabel = "COPIED";
        await Task.Delay(1200);
        CopyButtonLabel = "COPY";
    }

    public async Task ToggleAsync(FileItemViewModel? item)
    {
        if (item is null)
        {
            Close();
            return;
        }

        if (IsOpen && string.Equals(FullPath, item.FullPath, StringComparison.OrdinalIgnoreCase))
        {
            Close();
            return;
        }

        await PreviewItemAsync(item);
    }

    public async Task PreviewItemAsync(FileItemViewModel item)
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        IsOpen = true;
        FileName = item.Name;
        FullPath = item.FullPath;
        ExtensionBadge = item.DisplayExtension;
        TelemetrySubtitle = $"{item.TypeDescription}  ·  {item.FormattedSize}  ·  {item.FormattedDate}";
        PreviewImage = null;
        MediaSource = null;
        FormattedDocument = null;
        SummaryDetails = string.Empty;
        ArchiveEntries.Clear();
        _rawTextContent = string.Empty;
        CopyButtonLabel = "COPY";
        ImageZoom = 1.0;
        ImageRotation = 0;
        IsAudioOnly = false;

        if (item.IsDirectory)
        {
            Kind = QuickLookKind.FolderOrBinary;
            await LoadFolderSummaryAsync(item.FullPath, ct);
            return;
        }

        var ext = item.Extension;

        if (ImageExtensions.Contains(ext))
        {
            Kind = QuickLookKind.Image;
            await LoadImagePreviewAsync(item.FullPath, ct);
        }
        else if (VideoExtensions.Contains(ext) || AudioExtensions.Contains(ext))
        {
            IsAudioOnly = AudioExtensions.Contains(ext);
            Kind = QuickLookKind.Media;
            MediaSource = new Uri(item.FullPath);
        }
        else if (string.Equals(ext, ".zip", StringComparison.OrdinalIgnoreCase))
        {
            Kind = QuickLookKind.Archive;
            await LoadZipPreviewAsync(item.FullPath, ct);
        }
        else if (string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase))
        {
            Kind = QuickLookKind.Markdown;
            await LoadMarkdownPreviewAsync(item.FullPath, ct);
        }
        else if (string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            Kind = QuickLookKind.Pdf;
            await LoadPdfPreviewAsync(item.FullPath, ct);
        }
        else if (CodeExtensions.Contains(ext))
        {
            Kind = QuickLookKind.CodeOrText;
            await LoadCodePreviewAsync(item.FullPath, ct);
        }
        else
        {
            Kind = QuickLookKind.FolderOrBinary;
            await LoadBinarySummaryAsync(item.FullPath, ct);
        }
    }

    [RelayCommand]
    public void Close()
    {
        _loadCts?.Cancel();
        IsOpen = false;
        MediaSource = null;
        PreviewImage = null;
        FormattedDocument = null;
        ArchiveEntries.Clear();
        Kind = QuickLookKind.None;
    }

    [RelayCommand]
    private void OpenExternally()
    {
        if (!string.IsNullOrWhiteSpace(FullPath))
        {
            _shellService.OpenItem(FullPath);
            Close();
        }
    }

    private async Task LoadImagePreviewAsync(string path, CancellationToken ct)
    {
        var bmp = await Task.Run(() =>
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.UriSource = new Uri(path);
                bi.DecodePixelWidth = 1800;
                bi.EndInit();
                bi.Freeze();
                return bi;
            }
            catch
            {
                return null;
            }
        }, ct);

        if (ct.IsCancellationRequested) return;

        if (bmp is not null)
        {
            PreviewImage = bmp;
            TelemetrySubtitle = $"{bmp.PixelWidth} × {bmp.PixelHeight} px  ·  {TelemetrySubtitle}";
        }
    }

    private async Task LoadZipPreviewAsync(string path, CancellationToken ct)
    {
        var (rows, totalEntries, totalUncompressed) = await Task.Run(() =>
        {
            var list = new List<ArchiveEntryRow>();
            long totalSize = 0;
            int totalCount = 0;

            try
            {
                using var archive = ZipFile.OpenRead(path);
                totalCount = archive.Entries.Count;
                foreach (var entry in archive.Entries.Take(400))
                {
                    ct.ThrowIfCancellationRequested();
                    bool isDir = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
                    totalSize += entry.Length;
                    list.Add(new ArchiveEntryRow(
                        entry.FullName,
                        isDir ? "DIR" : FormattingHelper.FormatBytes(entry.Length),
                        isDir ? "—" : FormattingHelper.FormatBytes(entry.CompressedLength),
                        isDir));
                }
            }
            catch (Exception ex)
            {
                list.Add(new ArchiveEntryRow($"Unable to inspect archive: {ex.Message}", "—", "—", false));
            }

            return (list, totalCount, totalSize);
        }, ct);

        if (ct.IsCancellationRequested) return;

        ArchiveEntries.Clear();
        foreach (var row in rows) ArchiveEntries.Add(row);
        TelemetrySubtitle = $"ZIP ARCHIVE · {totalEntries} ENTRIES · {FormattingHelper.FormatBytes(totalUncompressed)} UNCOMPRESSED";
    }

    private async Task LoadPdfPreviewAsync(string path, CancellationToken ct)
    {
        var bmp = await _iconService.GetThumbnailOrIconAsync(path, isDirectory: false, pixelSize: 1024, preferThumbnail: true, ct);
        if (ct.IsCancellationRequested) return;
        PreviewImage = bmp;
        SummaryDetails = $"PDF DOCUMENT // {Path.GetFileName(path)}\nPress Enter or click OPEN to view full interactive document.";
    }

    private async Task LoadCodePreviewAsync(string path, CancellationToken ct)
    {
        var (text, totalLines, truncated) = await ReadTextPreviewAsync(path, maxBytes: 128 * 1024, ct);
        if (ct.IsCancellationRequested) return;

        _rawTextContent = text;
        TelemetrySubtitle = $"{totalLines} LINES{(truncated ? " (TRUNCATED)" : "")}  ·  {TelemetrySubtitle}";
        FormattedDocument = BuildSyntaxHighlightedDocument(text, DocumentFontSize);
    }

    private async Task LoadMarkdownPreviewAsync(string path, CancellationToken ct)
    {
        var (text, totalLines, _) = await ReadTextPreviewAsync(path, maxBytes: 128 * 1024, ct);
        if (ct.IsCancellationRequested) return;

        _rawTextContent = text;
        TelemetrySubtitle = $"MARKDOWN · {totalLines} LINES  ·  {TelemetrySubtitle}";
        FormattedDocument = BuildMarkdownDocument(text, DocumentFontSize + 1.0);
    }

    private async Task LoadFolderSummaryAsync(string path, CancellationToken ct)
    {
        var (dirs, files, bytes) = await Task.Run(() =>
        {
            int d = 0, f = 0;
            long b = 0;
            try
            {
                var opts = new EnumerationOptions { IgnoreInaccessible = true };
                foreach (var entry in Directory.EnumerateFileSystemEntries(path, "*", opts))
                {
                    ct.ThrowIfCancellationRequested();
                    if (Directory.Exists(entry))
                    {
                        d++;
                    }
                    else
                    {
                        f++;
                        try { b += new FileInfo(entry).Length; } catch { }
                    }
                }
            }
            catch { }

            return (d, f, b);
        }, ct);

        if (ct.IsCancellationRequested) return;
        SummaryDetails = $"DIRECTORY TELEMETRY\n\nSUBFOLDERS : {dirs}\nFILES      : {files}\nDIRECT SIZE: {FormattingHelper.FormatBytes(bytes)}\nPATH       : {path}";
    }

    private async Task LoadBinarySummaryAsync(string path, CancellationToken ct)
    {
        var hexHeader = await Task.Run(() =>
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var buf = new byte[Math.Min(128, fs.Length)];
                var read = fs.Read(buf, 0, buf.Length);
                var sb = new StringBuilder();
                sb.AppendLine("BINARY HEADER TELEMETRY (FIRST 128 BYTES)");
                sb.AppendLine();
                for (int i = 0; i < read; i += 16)
                {
                    sb.Append($"{i:X4}  ");
                    for (int j = 0; j < 16 && i + j < read; j++)
                    {
                        sb.Append($"{buf[i + j]:X2} ");
                    }
                    sb.AppendLine();
                }

                return sb.ToString();
            }
            catch (Exception ex)
            {
                return $"Unable to read file header: {ex.Message}";
            }
        }, ct);

        if (ct.IsCancellationRequested) return;
        SummaryDetails = hexHeader;
    }

    private static async Task<(string Text, int LineCount, bool Truncated)> ReadTextPreviewAsync(string path, int maxBytes, CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                bool truncated = fs.Length > maxBytes;
                var buffer = new byte[Math.Min(fs.Length, maxBytes)];
                var read = fs.Read(buffer, 0, buffer.Length);
                var text = Encoding.UTF8.GetString(buffer, 0, read);
                var lines = text.Count(c => c == '\n') + 1;
                return (text, lines, truncated);
            }
            catch (Exception ex)
            {
                return ($"// Unable to read file: {ex.Message}", 1, false);
            }
        }, ct);
    }

    private static FlowDocument BuildSyntaxHighlightedDocument(string code, double fontSize)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(14),
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
            FontSize = fontSize,
            LineHeight = fontSize + 7.5
        };

        var defaultBrush = Application.Current?.TryFindResource("PrimaryTextBrush") as Brush ?? Brushes.White;
        var keywordBrush = new SolidColorBrush(Color.FromRgb(0xD7, 0x19, 0x21));
        var stringBrush = new SolidColorBrush(Color.FromRgb(0x7E, 0xC6, 0x99));
        var commentBrush = new SolidColorBrush(Color.FromRgb(0x7A, 0x7A, 0x7A));
        var numberBrush = new SolidColorBrush(Color.FromRgb(0xE5, 0xB5, 0x67));

        var paragraph = new Paragraph { Margin = new Thickness(0) };
        int lastIndex = 0;

        foreach (Match match in TokenRegex.Matches(code))
        {
            if (match.Index > lastIndex)
            {
                paragraph.Inlines.Add(new Run(code[lastIndex..match.Index]) { Foreground = defaultBrush });
            }

            var brush = match.Groups["comment"].Success ? commentBrush
                : match.Groups["string"].Success ? stringBrush
                : match.Groups["keyword"].Success ? keywordBrush
                : match.Groups["number"].Success ? numberBrush
                : defaultBrush;

            var run = new Run(match.Value) { Foreground = brush };
            if (match.Groups["keyword"].Success)
            {
                run.FontWeight = FontWeights.SemiBold;
            }

            paragraph.Inlines.Add(run);
            lastIndex = match.Index + match.Length;
        }

        if (lastIndex < code.Length)
        {
            paragraph.Inlines.Add(new Run(code[lastIndex..]) { Foreground = defaultBrush });
        }

        doc.Blocks.Add(paragraph);
        return doc;
    }

    private static FlowDocument BuildMarkdownDocument(string markdown, double fontSize)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(18),
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI"),
            FontSize = fontSize,
            LineHeight = fontSize + 8.5
        };

        var primaryBrush = Application.Current?.TryFindResource("PrimaryTextBrush") as Brush ?? Brushes.White;
        var secondaryBrush = Application.Current?.TryFindResource("SecondaryTextBrush") as Brush ?? Brushes.Gray;
        var accentBrush = new SolidColorBrush(Color.FromRgb(0xD7, 0x19, 0x21));
        var monoFont = new FontFamily("Cascadia Mono, Consolas");

        bool inCodeFence = false;
        foreach (var rawLine in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            if (rawLine.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCodeFence = !inCodeFence;
                continue;
            }

            if (inCodeFence)
            {
                doc.Blocks.Add(new Paragraph(new Run(rawLine) { FontFamily = monoFont, Foreground = secondaryBrush })
                {
                    Margin = new Thickness(12, 1, 0, 1),
                    FontSize = Math.Max(10, fontSize - 1.5)
                });
                continue;
            }

            if (rawLine.StartsWith("# ", StringComparison.Ordinal))
            {
                doc.Blocks.Add(new Paragraph(new Run(rawLine[2..]) { FontWeight = FontWeights.Bold, Foreground = primaryBrush })
                {
                    FontSize = fontSize + 6.5,
                    Margin = new Thickness(0, 10, 0, 6)
                });
            }
            else if (rawLine.StartsWith("## ", StringComparison.Ordinal))
            {
                doc.Blocks.Add(new Paragraph(new Run(rawLine[3..]) { FontWeight = FontWeights.SemiBold, Foreground = primaryBrush })
                {
                    FontSize = fontSize + 3,
                    Margin = new Thickness(0, 8, 0, 4)
                });
            }
            else if (rawLine.StartsWith("### ", StringComparison.Ordinal))
            {
                doc.Blocks.Add(new Paragraph(new Run(rawLine[4..]) { FontWeight = FontWeights.SemiBold, Foreground = accentBrush, FontFamily = monoFont })
                {
                    FontSize = fontSize,
                    Margin = new Thickness(0, 6, 0, 3)
                });
            }
            else if (rawLine.TrimStart().StartsWith("- ", StringComparison.Ordinal) || rawLine.TrimStart().StartsWith("* ", StringComparison.Ordinal))
            {
                var p = new Paragraph { Margin = new Thickness(12, 2, 0, 2) };
                p.Inlines.Add(new Run("▪ ") { Foreground = accentBrush });
                p.Inlines.Add(new Run(rawLine.TrimStart()[2..]) { Foreground = primaryBrush });
                doc.Blocks.Add(p);
            }
            else
            {
                doc.Blocks.Add(new Paragraph(new Run(rawLine) { Foreground = primaryBrush })
                {
                    Margin = new Thickness(0, 2, 0, 2)
                });
            }
        }

        return doc;
    }
}
