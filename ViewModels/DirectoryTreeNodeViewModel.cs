using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using NothingExplorer.Core.Interfaces;

namespace NothingExplorer.ViewModels;

public sealed partial class DirectoryTreeNodeViewModel : ObservableObject
{
    private readonly IFileSystemEnumerator? _enumerator;
    private readonly Func<bool>? _includeHiddenProvider;
    private bool _hasLoadedChildren;

    public static DirectoryTreeNodeViewModel Placeholder { get; } = new("Loading...", string.Empty, null, null, isPlaceholder: true);

    public string Name { get; }
    public string FullPath { get; }
    public bool IsPlaceholder { get; }

    public ObservableCollection<DirectoryTreeNodeViewModel> Children { get; } = [];

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private bool _isSelected;

    public DirectoryTreeNodeViewModel(
        string name,
        string fullPath,
        IFileSystemEnumerator? enumerator,
        Func<bool>? includeHiddenProvider,
        bool isPlaceholder = false)
    {
        Name = name;
        FullPath = fullPath;
        _enumerator = enumerator;
        _includeHiddenProvider = includeHiddenProvider;
        IsPlaceholder = isPlaceholder;

        if (!isPlaceholder)
        {
            Children.Add(Placeholder);
        }
    }

    partial void OnIsExpandedChanged(bool value)
    {
        if (value && !_hasLoadedChildren && !IsPlaceholder)
        {
            _ = LoadChildrenAsync();
        }
    }

    private async Task LoadChildrenAsync()
    {
        if (_enumerator is null || _hasLoadedChildren)
        {
            return;
        }

        _hasLoadedChildren = true;
        var includeHidden = _includeHiddenProvider?.Invoke() ?? false;
        var subDirs = await _enumerator.GetSubdirectoriesAsync(FullPath, includeHidden, CancellationToken.None);

        Children.Clear();
        foreach (var dir in subDirs)
        {
            Children.Add(new DirectoryTreeNodeViewModel(dir.Name, dir.FullPath, _enumerator, _includeHiddenProvider));
        }
    }
}
