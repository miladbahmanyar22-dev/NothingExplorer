using System.Collections.ObjectModel;
using System.IO;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NothingExplorer.Core.Interfaces;

namespace NothingExplorer.ViewModels;

public enum RenameCaseMode
{
    KeepOriginal,
    Lowercase,
    Uppercase
}

public sealed record BatchRenamePreviewRow(
    string FullPath,
    string OriginalName,
    string ProposedName,
    bool IsChanged,
    bool HasConflict);

public sealed partial class BatchRenameViewModel : ObservableObject
{
    private readonly IFileOperationsService _fileOps;
    private IReadOnlyList<FileItemViewModel> _sourceItems = [];
    private Func<Task>? _onAppliedCallback;

    public ObservableCollection<BatchRenamePreviewRow> PreviewRows { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _findText = string.Empty;

    [ObservableProperty]
    private string _replaceText = string.Empty;

    [ObservableProperty]
    private bool _useRegex;

    [ObservableProperty]
    private bool _caseSensitive;

    [ObservableProperty]
    private bool _useSequentialNumbering;

    [ObservableProperty]
    private string _prefix = string.Empty;

    [ObservableProperty]
    private string _suffix = string.Empty;

    [ObservableProperty]
    private int _startNumber = 1;

    [ObservableProperty]
    private int _paddingDigits = 3;

    [ObservableProperty]
    private RenameCaseMode _caseMode = RenameCaseMode.KeepOriginal;

    [ObservableProperty]
    private string? _validationError;

    [ObservableProperty]
    private string _summaryTelemetry = "0 ITEMS WILL BE RENAMED";

    public bool CanApply => string.IsNullOrEmpty(ValidationError) &&
                            PreviewRows.Any(r => r.IsChanged) &&
                            PreviewRows.All(r => !r.HasConflict);

    public BatchRenameViewModel(IFileOperationsService fileOps)
    {
        _fileOps = fileOps;
    }

    partial void OnFindTextChanged(string value) => RebuildPreview();
    partial void OnReplaceTextChanged(string value) => RebuildPreview();
    partial void OnUseRegexChanged(bool value) => RebuildPreview();
    partial void OnCaseSensitiveChanged(bool value) => RebuildPreview();
    partial void OnUseSequentialNumberingChanged(bool value) => RebuildPreview();
    partial void OnPrefixChanged(string value) => RebuildPreview();
    partial void OnSuffixChanged(string value) => RebuildPreview();
    partial void OnStartNumberChanged(int value) => RebuildPreview();
    partial void OnPaddingDigitsChanged(int value) => RebuildPreview();
    partial void OnCaseModeChanged(RenameCaseMode value) => RebuildPreview();

    public void Open(IReadOnlyList<FileItemViewModel> items, Func<Task> onAppliedCallback)
    {
        _sourceItems = items;
        _onAppliedCallback = onAppliedCallback;
        FindText = string.Empty;
        ReplaceText = string.Empty;
        Prefix = string.Empty;
        Suffix = string.Empty;
        UseRegex = false;
        UseSequentialNumbering = false;
        StartNumber = 1;
        PaddingDigits = 3;
        CaseMode = RenameCaseMode.KeepOriginal;
        ValidationError = null;
        IsOpen = true;
        RebuildPreview();
    }

    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        PreviewRows.Clear();
    }

    [RelayCommand]
    private async Task ApplyRenamesAsync()
    {
        if (!CanApply) return;

        int renamedCount = 0;
        var errors = new List<string>();

        foreach (var row in PreviewRows.Where(r => r.IsChanged && !r.HasConflict).ToList())
        {
            try
            {
                await _fileOps.RenameItemAsync(row.FullPath, row.ProposedName);
                renamedCount++;
            }
            catch (Exception ex)
            {
                errors.Add($"{row.OriginalName}: {ex.Message}");
            }
        }

        if (errors.Count > 0)
        {
            ValidationError = string.Join(" | ", errors.Take(2));
            return;
        }

        IsOpen = false;
        if (renamedCount > 0 && _onAppliedCallback is not null)
        {
            await _onAppliedCallback();
        }
    }

    private void RebuildPreview()
    {
        PreviewRows.Clear();
        ValidationError = null;

        if (_sourceItems.Count == 0)
        {
            SummaryTelemetry = "NO ITEMS SELECTED";
            OnPropertyChanged(nameof(CanApply));
            return;
        }

        Regex? compiledRegex = null;
        if (UseRegex && !string.IsNullOrEmpty(FindText))
        {
            try
            {
                var options = CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase;
                compiledRegex = new Regex(FindText, options);
            }
            catch (ArgumentException ex)
            {
                ValidationError = $"Invalid Regex: {ex.Message}";
                OnPropertyChanged(nameof(CanApply));
                return;
            }
        }

        var proposedNames = new List<(FileItemViewModel Item, string Proposed)>(_sourceItems.Count);
        var invalidChars = Path.GetInvalidFileNameChars();
        int pad = Math.Clamp(PaddingDigits, 1, 8);

        for (int i = 0; i < _sourceItems.Count; i++)
        {
            var item = _sourceItems[i];
            var ext = item.IsDirectory ? string.Empty : Path.GetExtension(item.Name);
            var stem = item.IsDirectory ? item.Name : Path.GetFileNameWithoutExtension(item.Name);

            var updatedStem = stem;

            if (!string.IsNullOrEmpty(FindText))
            {
                if (UseRegex && compiledRegex is not null)
                {
                    updatedStem = compiledRegex.Replace(updatedStem, ReplaceText ?? string.Empty);
                }
                else
                {
                    var cmp = CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                    updatedStem = updatedStem.Replace(FindText, ReplaceText ?? string.Empty, cmp);
                }
            }

            if (UseSequentialNumbering)
            {
                var seq = (StartNumber + i).ToString().PadLeft(pad, '0');
                updatedStem = $"{Prefix}{updatedStem}{Suffix}_{seq}";
            }
            else if (!string.IsNullOrEmpty(Prefix) || !string.IsNullOrEmpty(Suffix))
            {
                updatedStem = $"{Prefix}{updatedStem}{Suffix}";
            }

            updatedStem = CaseMode switch
            {
                RenameCaseMode.Lowercase => updatedStem.ToLowerInvariant(),
                RenameCaseMode.Uppercase => updatedStem.ToUpperInvariant(),
                _ => updatedStem
            };

            var proposed = $"{updatedStem}{ext}";
            proposedNames.Add((item, proposed));
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int changedCount = 0;
        int conflictCount = 0;

        foreach (var (item, proposed) in proposedNames)
        {
            bool invalid = string.IsNullOrWhiteSpace(proposed) || proposed.IndexOfAny(invalidChars) >= 0;
            bool duplicate = !seen.Add(proposed);
            bool conflict = invalid || duplicate;
            bool changed = !string.Equals(item.Name, proposed, StringComparison.Ordinal);

            if (changed) changedCount++;
            if (conflict) conflictCount++;

            PreviewRows.Add(new BatchRenamePreviewRow(item.FullPath, item.Name, proposed, changed, conflict));
        }

        if (conflictCount > 0)
        {
            ValidationError = $"{conflictCount} naming conflict(s) or invalid filename(s) detected.";
        }

        SummaryTelemetry = $"{changedCount} OF {_sourceItems.Count} ITEM(S) WILL BE RENAMED";
        OnPropertyChanged(nameof(CanApply));
    }
}
