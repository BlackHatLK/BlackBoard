using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using BlackBoard.Core.Models;
using BlackBoard.Core.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace BlackBoard.App.ViewModels;

public sealed partial class EditorTab : ObservableObject
{
    [ObservableProperty] private string _fullPath = string.Empty;
    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _relativePath = string.Empty;
    [ObservableProperty] private string _language = "plaintext";
    [ObservableProperty] private string _content = string.Empty;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private int _cursorLine = 1;
    [ObservableProperty] private int _cursorColumn = 1;
    [ObservableProperty] private int _selectionLength;
    [ObservableProperty] private string _eol = "CRLF";

    public string BadgeText => FileTreeNode.GetBadgeText(Title);
    public string BadgeColor => FileTreeNode.GetBadgeColor(Title);
    public string BadgeBgColor => FileTreeNode.GetBadgeBgColor(Title);

    partial void OnTitleChanged(string value)
    {
        OnPropertyChanged(nameof(BadgeText));
        OnPropertyChanged(nameof(BadgeColor));
        OnPropertyChanged(nameof(BadgeBgColor));
    }
}

public sealed class QuickOpenItem
{
    public string FullPath { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string RelativePath { get; set; } = string.Empty;
    public string RelativeDir { get; set; } = string.Empty;
    public string BadgeText => FileTreeNode.GetBadgeText(Name);
    public string BadgeColor => FileTreeNode.GetBadgeColor(Name);
    public string BadgeBgColor => FileTreeNode.GetBadgeBgColor(Name);
}

public sealed partial class IdeWorkspaceViewModel : ObservableObject, IDisposable
{
    private readonly Action<string> _setStatus;
    private readonly Action<LocalSite?> _previewSite;
    private readonly Func<string> _getTheme;
    private readonly Func<string> _getAccent;

    private enum ExplorerOpKind { Delete, Create, RenameOrMove }

    private sealed record ExplorerUndoEntry(
        ExplorerOpKind Kind,
        string OriginalPath,
        string SecondaryPath,
        bool IsDirectory,
        string DisplayName);

    private readonly string _undoTrashRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ElevantTech", "BlackBoard", "undo-trash", Guid.NewGuid().ToString("N")[..8]);

    private readonly Stack<ExplorerUndoEntry> _undoStack = new();
    private readonly Stack<ExplorerUndoEntry> _redoStack = new();

    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _watcherDebounceCts;
    private CancellationTokenSource? _searchCts;
    private List<string> _indexedFiles = [];
    private string? _clipboardPath;
    private bool _clipboardIsCut;
    private bool _suppressTreeRebuild;

    [ObservableProperty] private LocalSite? _selectedSite;
    [ObservableProperty] private string _sidebarTab = "Explorer"; // "Explorer" or "Search"
    [ObservableProperty] private bool _isOpenEditorsExpanded = true;
    [ObservableProperty] private bool _isFolderTreeExpanded = true;
    [ObservableProperty] private EditorTab? _activeTab;
    [ObservableProperty] private FileTreeNode? _selectedNode;
    [ObservableProperty] private string _selectedFolder = string.Empty;

    // Editor Status Strip
    [ObservableProperty] private string _breadcrumbText = string.Empty;
    [ObservableProperty] private string _cursorInfo = "Ln 1, Col 1";
    [ObservableProperty] private string _languageDisplay = "PLAIN TEXT";
    [ObservableProperty] private string _eolDisplay = "CRLF";
    [ObservableProperty] private bool _wordWrapEnabled;
    [ObservableProperty] private bool _minimapEnabled = true;

    // Search in Files (Ctrl+Shift+F)
    [ObservableProperty] private string _searchQuery = string.Empty;
    [ObservableProperty] private string _replaceQuery = string.Empty;
    [ObservableProperty] private bool _searchMatchCase;
    [ObservableProperty] private bool _searchUseRegex;
    [ObservableProperty] private bool _showReplaceRow;
    [ObservableProperty] private string _searchScopeFolder = string.Empty;
    [ObservableProperty] private string _searchSummary = string.Empty;

    // Quick Open (Ctrl+P)
    [ObservableProperty] private bool _isQuickOpenVisible;
    [ObservableProperty] private string _quickOpenQuery = string.Empty;
    [ObservableProperty] private QuickOpenItem? _selectedQuickOpenItem;

    // Integrated Bottom Terminal (Ctrl+`)
    [ObservableProperty] private bool _isTerminalVisible;
    [ObservableProperty] private string _terminalCommandInput = string.Empty;
    [ObservableProperty] private string _terminalOutput = "BlackBoard Integrated Terminal — type any command (php, node, npm, git, dir) and press Enter.\n";

    public ObservableCollection<LocalSite> Sites { get; }
    public ObservableCollection<FileTreeNode> FileTree { get; } = [];
    public ObservableCollection<EditorTab> OpenTabs { get; } = [];
    public ObservableCollection<SearchFileResult> SearchResults { get; } = [];
    public ObservableCollection<QuickOpenItem> QuickOpenItems { get; } = [];

    public bool HasActiveTab => ActiveTab is not null;
    public bool HasOpenTabs => OpenTabs.Count > 0;
    public bool HasClipboardItem => !string.IsNullOrEmpty(_clipboardPath) && (File.Exists(_clipboardPath) || Directory.Exists(_clipboardPath));
    public bool CanUndoExplorer => _undoStack.Count > 0;
    public bool CanRedoExplorer => _redoStack.Count > 0;
    public string UndoExplorerTooltip => _undoStack.Count > 0
        ? $"Undo {FormatOpLabel(_undoStack.Peek())} (Ctrl+Z)"
        : "Nothing to Undo (Ctrl+Z)";
    public string RedoExplorerTooltip => _redoStack.Count > 0
        ? $"Redo {FormatOpLabel(_redoStack.Peek())} (Ctrl+Y)"
        : "Nothing to Redo (Ctrl+Y)";
    public string SiteRootHeader => (SelectedSite?.Domain ?? "NO SITE SELECTED").ToUpperInvariant();
    public bool HasSearchScope => !string.IsNullOrWhiteSpace(SearchScopeFolder);
    public string SearchScopeDisplay => SelectedSite is not null && !string.IsNullOrWhiteSpace(SearchScopeFolder)
        ? $"Folder: {Path.GetRelativePath(SelectedSite.DocumentRoot, SearchScopeFolder)}"
        : string.Empty;

    // Events bridged to Monaco WebView2 in VsCodeEditorControl
    public event Action<string, string, string, string>? MonacoOpenModel;      // path, content, lang, theme
    public event Action<string, int, int>? MonacoRevealLocation;              // path, line, col
    public event Action<string>? MonacoCloseModel;                            // path
    public event Action<string, string, string>? MonacoRenameModel;           // oldPath, newPath, newLang
    public event Action<string, string>? MonacoThemeChanged;                  // themeMode, accentHex
    public event Action<string>? MonacoRequestSave;                           // path (or "*" for all)
    public event Action<string>? MonacoRunAction;                             // action name
    public event Action? RequestFocusEditor;

    public IdeWorkspaceViewModel(
        ObservableCollection<LocalSite> sites,
        Action<string> setStatus,
        Action<LocalSite?> previewSite,
        Func<string> getTheme,
        Func<string> getAccent)
    {
        Sites = sites;
        _setStatus = setStatus;
        _previewSite = previewSite;
        _getTheme = getTheme;
        _getAccent = getAccent;

        OpenTabs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasOpenTabs));
    }

    partial void OnSelectedSiteChanged(LocalSite? value)
    {
        OnPropertyChanged(nameof(SiteRootHeader));
        SearchScopeFolder = string.Empty;
        SelectedFolder = value?.DocumentRoot ?? string.Empty;
        SetupWatcher(value?.DocumentRoot);
        RefreshTree(autoOpenDefault: true);
    }

    partial void OnActiveTabChanged(EditorTab? value)
    {
        foreach (var t in OpenTabs)
            t.IsActive = ReferenceEquals(t, value);

        OnPropertyChanged(nameof(HasActiveTab));
        UpdateStatusFromActiveTab();

        if (value is not null)
        {
            MonacoOpenModel?.Invoke(value.FullPath, value.Content, value.Language, _getTheme());
            HighlightNodeByPath(FileTree, value.FullPath);
        }
    }

    partial void OnSearchScopeFolderChanged(string value)
    {
        OnPropertyChanged(nameof(HasSearchScope));
        OnPropertyChanged(nameof(SearchScopeDisplay));
    }

    partial void OnSearchQueryChanged(string value) => _ = RunSearchAsync();
    partial void OnSearchMatchCaseChanged(bool value) => _ = RunSearchAsync();
    partial void OnSearchUseRegexChanged(bool value) => _ = RunSearchAsync();
    partial void OnQuickOpenQueryChanged(string value) => UpdateQuickOpenMatches();

    public void EnsureSiteLoaded()
    {
        if (SelectedSite is null)
            SelectedSite = Sites.FirstOrDefault();
        else if (FileTree.Count == 0)
            RefreshTree(autoOpenDefault: true);
    }

    public void OpenSite(LocalSite? site)
    {
        if (site is not null && !ReferenceEquals(SelectedSite, site))
            SelectedSite = site;
        else
            EnsureSiteLoaded();
    }

    public void NotifyThemeChanged() => MonacoThemeChanged?.Invoke(_getTheme(), _getAccent());

    // ────────────────────────── EXPLORER TREE ──────────────────────────

    [RelayCommand]
    private void ShowExplorerSidebar() => SidebarTab = "Explorer";

    [RelayCommand]
    private void ShowSearchSidebar()
    {
        SidebarTab = "Search";
        _ = RunSearchAsync();
    }

    [RelayCommand]
    private void ToggleReplaceRow() => ShowReplaceRow = !ShowReplaceRow;

    [RelayCommand]
    private void ClearSearchScope()
    {
        SearchScopeFolder = string.Empty;
        _ = RunSearchAsync();
    }

    [RelayCommand]
    private void RefreshExplorer() => RefreshTree(autoOpenDefault: false);

    [RelayCommand]
    private void CollapseAllFolders() => SetExpandedRecursive(FileTree, false);

    public void RefreshTree(bool autoOpenDefault = false)
    {
        if (_suppressTreeRebuild) return;

        var expandedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectExpandedPaths(FileTree, expandedPaths);
        string? prevSelected = SelectedNode?.FullPath;

        FileTree.Clear();
        if (SelectedSite is null) return;

        if (!string.IsNullOrWhiteSpace(SelectedSite.DocumentRoot))
            try { Directory.CreateDirectory(SelectedSite.DocumentRoot); } catch { }

        var nodes = WorkspaceFileService.LoadTree(SelectedSite.DocumentRoot);
        RestoreExpandedState(nodes, expandedPaths, autoExpandTopLevel: expandedPaths.Count == 0);
        foreach (var n in nodes) FileTree.Add(n);

        _indexedFiles = WorkspaceFileService.EnumerateFiles(SelectedSite.DocumentRoot, 5000).ToList();

        if (!string.IsNullOrEmpty(prevSelected))
            HighlightNodeByPath(FileTree, prevSelected);

        if (autoOpenDefault && (ActiveTab is null || !ActiveTab.FullPath.StartsWith(SelectedSite.DocumentRoot, StringComparison.OrdinalIgnoreCase)))
        {
            var defaultFile = nodes.FirstOrDefault(n => !n.IsDirectory &&
                (n.Name.Equals("index.php", StringComparison.OrdinalIgnoreCase) ||
                 n.Name.Equals("index.html", StringComparison.OrdinalIgnoreCase)))
                ?? nodes.FirstOrDefault(n => !n.IsDirectory);

            if (defaultFile is not null)
                OpenFile(defaultFile.FullPath);
        }
    }

    public void SelectNode(FileTreeNode? node, bool openIfFile)
    {
        SelectedNode = node;
        if (node is null) return;

        SelectedFolder = node.IsDirectory
            ? node.FullPath
            : (Path.GetDirectoryName(node.FullPath) ?? SelectedSite?.DocumentRoot ?? string.Empty);

        if (openIfFile && !node.IsDirectory && !node.IsNew && File.Exists(node.FullPath))
        {
            RequestFocusEditor?.Invoke();
            OpenFile(node.FullPath);
        }
    }

    // ────────────────────────── INLINE NEW FILE / FOLDER / RENAME ──────────────────────────

    [RelayCommand]
    private void BeginNewFile() => InsertInlinePlaceholder(isDirectory: false);

    [RelayCommand]
    private void BeginNewFolder() => InsertInlinePlaceholder(isDirectory: true);

    private void InsertInlinePlaceholder(bool isDirectory)
    {
        if (SelectedSite is null) return;
        SidebarTab = "Explorer";
        CancelAllInlineEdits(FileTree);

        // Determine parent node in the tree
        FileTreeNode? parentNode = SelectedNode switch
        {
            null => null,
            { IsDirectory: true } => SelectedNode,
            _ => SelectedNode.Parent
        };

        string targetDir = parentNode?.FullPath ?? SelectedSite.DocumentRoot;
        var placeholder = new FileTreeNode
        {
            Name = string.Empty,
            FullPath = targetDir,
            IsDirectory = isDirectory,
            IsNew = true,
            Parent = parentNode,
            EditText = string.Empty,
            IsEditing = true,
            IsSelected = true
        };

        if (parentNode is not null)
        {
            parentNode.IsExpanded = true;
            parentNode.Children.Insert(0, placeholder);
        }
        else
        {
            FileTree.Insert(0, placeholder);
        }

        SelectedNode = placeholder;
    }

    [RelayCommand]
    private void BeginRename(FileTreeNode? node)
    {
        var target = node ?? SelectedNode;
        if (target is null || target.IsNew) return;

        CancelAllInlineEdits(FileTree);
        target.EditText = target.Name;
        target.IsEditing = true;
        target.IsSelected = true;
        SelectedNode = target;
    }

    public void CommitInlineEdit(FileTreeNode node)
    {
        if (!node.IsEditing || SelectedSite is null) return;

        string newName = node.EditText.Trim();
        node.IsEditing = false;

        if (string.IsNullOrWhiteSpace(newName))
        {
            if (node.IsNew) RemovePlaceholder(node);
            return;
        }

        try
        {
            _suppressTreeRebuild = true;
            if (node.IsNew)
            {
                string baseDir = Directory.Exists(node.FullPath) ? node.FullPath : SelectedSite.DocumentRoot;
                string targetPath = Path.Combine(baseDir, newName.Replace('/', Path.DirectorySeparatorChar));

                if (node.IsDirectory)
                {
                    Directory.CreateDirectory(targetPath);
                    PushUndo(new ExplorerUndoEntry(ExplorerOpKind.Create, targetPath, string.Empty, true, newName));
                    _setStatus($"Created folder '{newName}'.");
                }
                else
                {
                    string? parentDir = Path.GetDirectoryName(targetPath);
                    if (!string.IsNullOrEmpty(parentDir)) Directory.CreateDirectory(parentDir);
                    if (!File.Exists(targetPath)) File.WriteAllText(targetPath, string.Empty);
                    PushUndo(new ExplorerUndoEntry(ExplorerOpKind.Create, targetPath, string.Empty, false, newName));
                    _suppressTreeRebuild = false;
                    RefreshTree();
                    OpenFile(targetPath);
                    _setStatus($"Created '{newName}'.");
                    return;
                }
            }
            else if (!newName.Equals(node.Name, StringComparison.Ordinal))
            {
                string oldPath = node.FullPath;
                string parentDir = Path.GetDirectoryName(oldPath) ?? SelectedSite.DocumentRoot;
                string newPath = Path.Combine(parentDir, newName);

                if (node.IsDirectory)
                {
                    Directory.Move(oldPath, newPath);
                    UpdateOpenTabsAfterFolderRename(oldPath, newPath);
                }
                else
                {
                    File.Move(oldPath, newPath);
                    UpdateOpenTabAfterFileRename(oldPath, newPath);
                }
                PushUndo(new ExplorerUndoEntry(ExplorerOpKind.RenameOrMove, oldPath, newPath, node.IsDirectory, $"{node.Name} → {newName}"));
                _setStatus($"Renamed '{node.Name}' → '{newName}'.");
            }
        }
        catch (Exception ex)
        {
            _setStatus($"Operation failed: {ex.Message}");
        }
        finally
        {
            _suppressTreeRebuild = false;
        }

        RefreshTree();
    }

    public void CancelInlineEdit(FileTreeNode node)
    {
        node.IsEditing = false;
        if (node.IsNew) RemovePlaceholder(node);
    }

    private void RemovePlaceholder(FileTreeNode node)
    {
        if (node.Parent is not null)
            node.Parent.Children.Remove(node);
        else
            FileTree.Remove(node);
    }

    // ────────────────────────── CUT / COPY / PASTE / DUPLICATE / DELETE / DRAG-DROP ──────────────────────────

    [RelayCommand]
    private void CutItem(FileTreeNode? node)
    {
        var target = node ?? SelectedNode;
        if (target is null || target.IsNew) return;
        _clipboardPath = target.FullPath;
        _clipboardIsCut = true;
        OnPropertyChanged(nameof(HasClipboardItem));
        _setStatus($"Cut '{target.Name}' — select destination folder and Paste (Ctrl+V).");
    }

    [RelayCommand]
    private void CopyItem(FileTreeNode? node)
    {
        var target = node ?? SelectedNode;
        if (target is null || target.IsNew) return;
        _clipboardPath = target.FullPath;
        _clipboardIsCut = false;
        OnPropertyChanged(nameof(HasClipboardItem));
        _setStatus($"Copied '{target.Name}' — select destination folder and Paste (Ctrl+V).");
    }

    [RelayCommand]
    private void PasteItem(FileTreeNode? targetNode)
    {
        if (SelectedSite is null || string.IsNullOrEmpty(_clipboardPath)) return;

        var destNode = targetNode ?? SelectedNode;
        string destDir = destNode switch
        {
            null => SelectedSite.DocumentRoot,
            { IsDirectory: true } => destNode.FullPath,
            _ => Path.GetDirectoryName(destNode.FullPath) ?? SelectedSite.DocumentRoot
        };

        try
        {
            string name = Path.GetFileName(_clipboardPath);
            bool isDir = Directory.Exists(_clipboardPath);
            if (!isDir && !File.Exists(_clipboardPath)) return;

            string destPath = GetUniqueDestinationPath(destDir, name, isDir);
            if (_clipboardIsCut)
            {
                string oldPath = _clipboardPath;
                if (isDir)
                {
                    Directory.Move(oldPath, destPath);
                    UpdateOpenTabsAfterFolderRename(oldPath, destPath);
                }
                else
                {
                    File.Move(oldPath, destPath);
                    UpdateOpenTabAfterFileRename(oldPath, destPath);
                }
                PushUndo(new ExplorerUndoEntry(ExplorerOpKind.RenameOrMove, oldPath, destPath, isDir, name));
                _clipboardPath = null;
                _clipboardIsCut = false;
                OnPropertyChanged(nameof(HasClipboardItem));
                _setStatus($"Moved '{name}' → {Path.GetFileName(destDir)}.");
            }
            else
            {
                if (isDir) CopyDirectoryRecursive(_clipboardPath, destPath);
                else File.Copy(_clipboardPath, destPath);
                PushUndo(new ExplorerUndoEntry(ExplorerOpKind.Create, destPath, string.Empty, isDir, Path.GetFileName(destPath)));
                _setStatus($"Pasted '{Path.GetFileName(destPath)}'.");
            }

            RefreshTree();
        }
        catch (Exception ex)
        {
            _setStatus($"Paste failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private void DuplicateItem(FileTreeNode? node)
    {
        var target = node ?? SelectedNode;
        if (target is null || target.IsDirectory || !File.Exists(target.FullPath)) return;

        try
        {
            string dir = Path.GetDirectoryName(target.FullPath) ?? string.Empty;
            string copyPath = GetUniqueDestinationPath(dir, target.Name, isDirectory: false, preferCopySuffix: true);
            File.Copy(target.FullPath, copyPath);
            PushUndo(new ExplorerUndoEntry(ExplorerOpKind.Create, copyPath, string.Empty, false, Path.GetFileName(copyPath)));
            RefreshTree();
            OpenFile(copyPath);
            _setStatus($"Duplicated '{target.Name}' → '{Path.GetFileName(copyPath)}'.");
        }
        catch (Exception ex)
        {
            _setStatus($"Duplicate failed: {ex.Message}");
        }
    }

    [RelayCommand]
    private void DeleteItem(FileTreeNode? node)
    {
        var target = node ?? SelectedNode;
        if (target is null || target.IsNew) return;

        string targetPath = target.FullPath;
        string targetName = target.Name;
        bool isDir = target.IsDirectory;

        try
        {
            _suppressTreeRebuild = true;
            CloseMatchingOpenTabs(targetPath, isDir);

            string trashPath = AllocateTrashPath(targetName);
            if (isDir && Directory.Exists(targetPath))
            {
                ClearReadOnlyRecursive(targetPath);
                MoveDirectorySafe(targetPath, trashPath);
                PushUndo(new ExplorerUndoEntry(ExplorerOpKind.Delete, targetPath, trashPath, true, targetName));
            }
            else if (!isDir && File.Exists(targetPath))
            {
                File.SetAttributes(targetPath, FileAttributes.Normal);
                MoveFileSafe(targetPath, trashPath);
                PushUndo(new ExplorerUndoEntry(ExplorerOpKind.Delete, targetPath, trashPath, false, targetName));
            }

            SelectedNode = null;
            _setStatus($"Deleted '{targetName}' (Press Ctrl+Z to undo).");
        }
        catch (Exception ex)
        {
            _setStatus($"Delete failed for '{targetName}': {ex.Message}");
        }
        finally
        {
            _suppressTreeRebuild = false;
        }

        RefreshTree(autoOpenDefault: false);
    }

    [RelayCommand]
    private void UndoExplorerAction()
    {
        if (_undoStack.Count == 0)
        {
            _setStatus("Nothing to undo in Explorer.");
            return;
        }

        var entry = _undoStack.Pop();
        try
        {
            _suppressTreeRebuild = true;
            switch (entry.Kind)
            {
                case ExplorerOpKind.Delete:
                    EnsureParentDir(entry.OriginalPath);
                    if (entry.IsDirectory && Directory.Exists(entry.SecondaryPath))
                        MoveDirectorySafe(entry.SecondaryPath, entry.OriginalPath);
                    else if (!entry.IsDirectory && File.Exists(entry.SecondaryPath))
                        MoveFileSafe(entry.SecondaryPath, entry.OriginalPath);

                    _redoStack.Push(entry);
                    _setStatus($"Undid delete: restored '{entry.DisplayName}' (Ctrl+Y to redo).");
                    break;

                case ExplorerOpKind.Create:
                    CloseMatchingOpenTabs(entry.OriginalPath, entry.IsDirectory);
                    string trashPath = string.IsNullOrEmpty(entry.SecondaryPath)
                        ? AllocateTrashPath(Path.GetFileName(entry.OriginalPath))
                        : entry.SecondaryPath;
                    if (entry.IsDirectory && Directory.Exists(entry.OriginalPath))
                    {
                        ClearReadOnlyRecursive(entry.OriginalPath);
                        MoveDirectorySafe(entry.OriginalPath, trashPath);
                    }
                    else if (!entry.IsDirectory && File.Exists(entry.OriginalPath))
                    {
                        File.SetAttributes(entry.OriginalPath, FileAttributes.Normal);
                        MoveFileSafe(entry.OriginalPath, trashPath);
                    }

                    _redoStack.Push(entry with { SecondaryPath = trashPath });
                    _setStatus($"Undid create: removed '{entry.DisplayName}' (Ctrl+Y to redo).");
                    break;

                case ExplorerOpKind.RenameOrMove:
                    EnsureParentDir(entry.OriginalPath);
                    if (entry.IsDirectory && Directory.Exists(entry.SecondaryPath))
                    {
                        MoveDirectorySafe(entry.SecondaryPath, entry.OriginalPath);
                        UpdateOpenTabsAfterFolderRename(entry.SecondaryPath, entry.OriginalPath);
                    }
                    else if (!entry.IsDirectory && File.Exists(entry.SecondaryPath))
                    {
                        MoveFileSafe(entry.SecondaryPath, entry.OriginalPath);
                        UpdateOpenTabAfterFileRename(entry.SecondaryPath, entry.OriginalPath);
                    }

                    _redoStack.Push(entry);
                    _setStatus($"Undid move/rename: restored '{entry.DisplayName}' (Ctrl+Y to redo).");
                    break;
            }
        }
        catch (Exception ex)
        {
            _setStatus($"Undo failed: {ex.Message}");
        }
        finally
        {
            _suppressTreeRebuild = false;
            NotifyUndoRedoChanged();
        }

        RefreshTree(autoOpenDefault: false);
        if (entry.Kind is ExplorerOpKind.Delete or ExplorerOpKind.RenameOrMove)
            HighlightNodeByPath(FileTree, entry.OriginalPath);
    }

    [RelayCommand]
    private void RedoExplorerAction()
    {
        if (_redoStack.Count == 0)
        {
            _setStatus("Nothing to redo in Explorer.");
            return;
        }

        var entry = _redoStack.Pop();
        try
        {
            _suppressTreeRebuild = true;
            switch (entry.Kind)
            {
                case ExplorerOpKind.Delete:
                    CloseMatchingOpenTabs(entry.OriginalPath, entry.IsDirectory);
                    string trashPath = string.IsNullOrEmpty(entry.SecondaryPath)
                        ? AllocateTrashPath(entry.DisplayName)
                        : entry.SecondaryPath;
                    if (entry.IsDirectory && Directory.Exists(entry.OriginalPath))
                    {
                        ClearReadOnlyRecursive(entry.OriginalPath);
                        MoveDirectorySafe(entry.OriginalPath, trashPath);
                    }
                    else if (!entry.IsDirectory && File.Exists(entry.OriginalPath))
                    {
                        File.SetAttributes(entry.OriginalPath, FileAttributes.Normal);
                        MoveFileSafe(entry.OriginalPath, trashPath);
                    }

                    _undoStack.Push(entry with { SecondaryPath = trashPath });
                    _setStatus($"Redid delete: removed '{entry.DisplayName}' (Ctrl+Z to undo).");
                    break;

                case ExplorerOpKind.Create:
                    EnsureParentDir(entry.OriginalPath);
                    if (entry.IsDirectory && Directory.Exists(entry.SecondaryPath))
                        MoveDirectorySafe(entry.SecondaryPath, entry.OriginalPath);
                    else if (!entry.IsDirectory && File.Exists(entry.SecondaryPath))
                        MoveFileSafe(entry.SecondaryPath, entry.OriginalPath);

                    _undoStack.Push(entry);
                    _setStatus($"Redid create: restored '{entry.DisplayName}'.");
                    break;

                case ExplorerOpKind.RenameOrMove:
                    EnsureParentDir(entry.SecondaryPath);
                    if (entry.IsDirectory && Directory.Exists(entry.OriginalPath))
                    {
                        MoveDirectorySafe(entry.OriginalPath, entry.SecondaryPath);
                        UpdateOpenTabsAfterFolderRename(entry.OriginalPath, entry.SecondaryPath);
                    }
                    else if (!entry.IsDirectory && File.Exists(entry.OriginalPath))
                    {
                        MoveFileSafe(entry.OriginalPath, entry.SecondaryPath);
                        UpdateOpenTabAfterFileRename(entry.OriginalPath, entry.SecondaryPath);
                    }

                    _undoStack.Push(entry);
                    _setStatus($"Redid move/rename: '{entry.DisplayName}'.");
                    break;
            }
        }
        catch (Exception ex)
        {
            _setStatus($"Redo failed: {ex.Message}");
        }
        finally
        {
            _suppressTreeRebuild = false;
            NotifyUndoRedoChanged();
        }

        RefreshTree(autoOpenDefault: false);
        if (entry.Kind == ExplorerOpKind.Create)
            HighlightNodeByPath(FileTree, entry.OriginalPath);
        else if (entry.Kind == ExplorerOpKind.RenameOrMove)
            HighlightNodeByPath(FileTree, entry.SecondaryPath);
    }

    private void PushUndo(ExplorerUndoEntry entry)
    {
        _undoStack.Push(entry);
        _redoStack.Clear();
        NotifyUndoRedoChanged();
    }

    private void NotifyUndoRedoChanged()
    {
        OnPropertyChanged(nameof(CanUndoExplorer));
        OnPropertyChanged(nameof(CanRedoExplorer));
        OnPropertyChanged(nameof(UndoExplorerTooltip));
        OnPropertyChanged(nameof(RedoExplorerTooltip));
    }

    private static string FormatOpLabel(ExplorerUndoEntry e) => e.Kind switch
    {
        ExplorerOpKind.Delete => $"Delete '{e.DisplayName}'",
        ExplorerOpKind.Create => $"Create '{e.DisplayName}'",
        ExplorerOpKind.RenameOrMove => $"Rename/Move '{e.DisplayName}'",
        _ => e.DisplayName
    };

    private string AllocateTrashPath(string name)
    {
        string slotDir = Path.Combine(_undoTrashRoot, Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(slotDir);
        return Path.Combine(slotDir, name);
    }

    private void CloseMatchingOpenTabs(string targetPath, bool isDir)
    {
        if (isDir)
        {
            string prefix = targetPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var tab in OpenTabs.Where(t =>
                t.FullPath.Equals(targetPath, StringComparison.OrdinalIgnoreCase) ||
                t.FullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                CloseTab(tab);
            }
        }
        else
        {
            var tab = OpenTabs.FirstOrDefault(t => t.FullPath.Equals(targetPath, StringComparison.OrdinalIgnoreCase));
            if (tab is not null) CloseTab(tab);
        }
    }

    private static void EnsureParentDir(string path)
    {
        string? parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
    }

    private static void MoveFileSafe(string source, string dest)
    {
        EnsureParentDir(dest);
        if (File.Exists(dest))
        {
            File.SetAttributes(dest, FileAttributes.Normal);
            File.Delete(dest);
        }
        try
        {
            File.Move(source, dest);
        }
        catch (IOException)
        {
            File.Copy(source, dest, overwrite: true);
            File.SetAttributes(source, FileAttributes.Normal);
            File.Delete(source);
        }
    }

    private static void MoveDirectorySafe(string source, string dest)
    {
        EnsureParentDir(dest);
        if (Directory.Exists(dest))
        {
            ClearReadOnlyRecursive(dest);
            Directory.Delete(dest, recursive: true);
        }
        try
        {
            Directory.Move(source, dest);
        }
        catch (IOException)
        {
            CopyDirectoryRecursive(source, dest);
            ClearReadOnlyRecursive(source);
            Directory.Delete(source, recursive: true);
        }
    }

    private static void ClearReadOnlyRecursive(string dirPath)
    {
        foreach (var file in Directory.EnumerateFiles(dirPath, "*", SearchOption.AllDirectories))
        {
            try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
        }
        foreach (var dir in Directory.EnumerateDirectories(dirPath, "*", SearchOption.AllDirectories))
        {
            try { File.SetAttributes(dir, FileAttributes.Normal); } catch { }
        }
    }

    [RelayCommand]
    private void FindInFolder(FileTreeNode? node)
    {
        var target = node ?? SelectedNode;
        if (target is null) return;
        SearchScopeFolder = target.IsDirectory
            ? target.FullPath
            : (Path.GetDirectoryName(target.FullPath) ?? string.Empty);
        SidebarTab = "Search";
        _ = RunSearchAsync();
    }

    [RelayCommand]
    private void RevealInFileExplorer(FileTreeNode? node)
    {
        var target = node ?? SelectedNode;
        string? path = target?.FullPath ?? ActiveTab?.FullPath ?? SelectedSite?.DocumentRoot;
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            string arg = File.Exists(path) ? $"/select,\"{path}\"" : $"\"{path}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", arg) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _setStatus($"Could not open File Explorer: {ex.Message}");
        }
    }

    [RelayCommand]
    private void CopyPath(FileTreeNode? node)
    {
        string? path = (node ?? SelectedNode)?.FullPath ?? ActiveTab?.FullPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        Clipboard.SetText(path);
        _setStatus($"Copied path: {path}");
    }

    [RelayCommand]
    private void CopyRelativePath(FileTreeNode? node)
    {
        string? path = (node ?? SelectedNode)?.FullPath ?? ActiveTab?.FullPath;
        if (string.IsNullOrWhiteSpace(path) || SelectedSite is null) return;
        string rel = Path.GetRelativePath(SelectedSite.DocumentRoot, path);
        Clipboard.SetText(rel);
        _setStatus($"Copied relative path: {rel}");
    }

    public void MoveItem(FileTreeNode sourceNode, string? targetDirectory)
    {
        if (SelectedSite is null || sourceNode.IsNew) return;
        string destDir = string.IsNullOrWhiteSpace(targetDirectory)
            ? SelectedSite.DocumentRoot
            : targetDirectory;
        if (!Directory.Exists(destDir)) return;

        string sourcePath = Path.GetFullPath(sourceNode.FullPath);
        string destPath = Path.GetFullPath(Path.Combine(destDir, sourceNode.Name));

        if (sourcePath.Equals(destPath, StringComparison.OrdinalIgnoreCase)) return;
        if (sourceNode.IsDirectory && destPath.StartsWith(sourcePath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            _setStatus("Cannot move a folder into itself.");
            return;
        }
        if (File.Exists(destPath) || Directory.Exists(destPath))
        {
            _setStatus($"'{sourceNode.Name}' already exists in destination.");
            return;
        }

        try
        {
            if (sourceNode.IsDirectory)
            {
                Directory.Move(sourcePath, destPath);
                UpdateOpenTabsAfterFolderRename(sourcePath, destPath);
            }
            else
            {
                File.Move(sourcePath, destPath);
                UpdateOpenTabAfterFileRename(sourcePath, destPath);
            }

            PushUndo(new ExplorerUndoEntry(ExplorerOpKind.RenameOrMove, sourcePath, destPath, sourceNode.IsDirectory, sourceNode.Name));
            RefreshTree();
            string relDest = Path.GetRelativePath(SelectedSite.DocumentRoot, destDir);
            _setStatus($"Moved '{sourceNode.Name}' → {(relDest == "." ? SelectedSite.Domain : relDest)}");
        }
        catch (Exception ex)
        {
            _setStatus($"Move failed: {ex.Message}");
        }
    }

    // ────────────────────────── MULTI-TAB EDITOR ──────────────────────────

    public void OpenFile(string fullPath, int? goToLine = null, int? goToColumn = null)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath)) return;

        var existing = OpenTabs.FirstOrDefault(t => t.FullPath.Equals(fullPath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            ActiveTab = existing;
            if (goToLine.HasValue)
                MonacoRevealLocation?.Invoke(existing.FullPath, goToLine.Value, goToColumn ?? 1);
            return;
        }

        try
        {
            var info = new FileInfo(fullPath);
            if (WorkspaceFileService.IsBinaryFile(fullPath) || info.Length > 2 * 1024 * 1024)
            {
                _setStatus($"Cannot open binary or large (>2 MB) file '{info.Name}' in text editor.");
                return;
            }

            string text = File.ReadAllText(fullPath);
            string rel = SelectedSite is not null
                ? Path.GetRelativePath(SelectedSite.DocumentRoot, fullPath)
                : info.Name;

            var tab = new EditorTab
            {
                FullPath = fullPath,
                Title = info.Name,
                RelativePath = rel,
                Language = DetectLanguage(info.Name),
                Content = text,
                Eol = text.Contains("\r\n") ? "CRLF" : "LF",
                IsDirty = false
            };

            OpenTabs.Add(tab);
            ActiveTab = tab;

            if (goToLine.HasValue)
                MonacoRevealLocation?.Invoke(tab.FullPath, goToLine.Value, goToColumn ?? 1);

            _setStatus($"Opened {info.Name}");
        }
        catch (Exception ex)
        {
            _setStatus($"Could not open file: {ex.Message}");
        }
    }

    [RelayCommand]
    private void SelectTab(EditorTab? tab)
    {
        if (tab is not null)
        {
            RequestFocusEditor?.Invoke();
            ActiveTab = tab;
        }
    }

    [RelayCommand]
    private void CloseTab(EditorTab? tab)
    {
        var target = tab ?? ActiveTab;
        if (target is null) return;

        int idx = OpenTabs.IndexOf(target);
        if (idx < 0) return;

        OpenTabs.RemoveAt(idx);
        MonacoCloseModel?.Invoke(target.FullPath);

        if (ReferenceEquals(ActiveTab, target))
        {
            ActiveTab = OpenTabs.Count > 0
                ? OpenTabs[Math.Min(idx, OpenTabs.Count - 1)]
                : null;
        }
    }

    [RelayCommand]
    private void CloseOtherTabs(EditorTab? keepTab)
    {
        var keep = keepTab ?? ActiveTab;
        if (keep is null) return;
        foreach (var tab in OpenTabs.Where(t => !ReferenceEquals(t, keep)).ToList())
            CloseTab(tab);
        ActiveTab = keep;
    }

    [RelayCommand]
    private void CloseAllTabs()
    {
        foreach (var tab in OpenTabs.ToList())
            CloseTab(tab);
    }

    [RelayCommand]
    private void SaveActiveTab()
    {
        if (ActiveTab is null) return;
        MonacoRequestSave?.Invoke(ActiveTab.FullPath);
    }

    [RelayCommand]
    private void SaveAllTabs()
    {
        if (OpenTabs.Count == 0) return;
        MonacoRequestSave?.Invoke("*");
    }

    public void CommitMonacoSave(string path, string content)
    {
        var tab = OpenTabs.FirstOrDefault(t => t.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase)) ?? ActiveTab;
        if (tab is null) return;

        try
        {
            File.WriteAllText(tab.FullPath, content);
            tab.Content = content;
            tab.IsDirty = false;
            tab.Eol = content.Contains("\r\n") ? "CRLF" : "LF";
            UpdateStatusFromActiveTab();
            _setStatus($"Saved {tab.Title}");
        }
        catch (Exception ex)
        {
            _setStatus($"Save failed for {tab.Title}: {ex.Message}");
        }
    }

    public void NotifyMonacoDirty(string path, bool isDirty)
    {
        var tab = OpenTabs.FirstOrDefault(t => t.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (tab is not null) tab.IsDirty = isDirty;
    }

    public void NotifyMonacoCursor(int line, int column, int selectionLength)
    {
        if (ActiveTab is not null)
        {
            ActiveTab.CursorLine = line;
            ActiveTab.CursorColumn = column;
            ActiveTab.SelectionLength = selectionLength;
        }
        CursorInfo = selectionLength > 0
            ? $"Ln {line}, Col {column} ({selectionLength} selected)"
            : $"Ln {line}, Col {column}";
    }

    [RelayCommand]
    private void RunEditorAction(string action)
    {
        if (action == "wrap") WordWrapEnabled = !WordWrapEnabled;
        else if (action == "minimap") MinimapEnabled = !MinimapEnabled;
        MonacoRunAction?.Invoke(action);
    }

    [RelayCommand]
    private void PreviewCurrentSite() => _previewSite(SelectedSite);

    // ────────────────────────── SEARCH & REPLACE IN FILES ──────────────────────────

    [RelayCommand]
    private void ToggleSearchMatchCase() => SearchMatchCase = !SearchMatchCase;

    [RelayCommand]
    private void ToggleSearchUseRegex() => SearchUseRegex = !SearchUseRegex;

    private async Task RunSearchAsync()
    {
        _searchCts?.Cancel();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        SearchResults.Clear();
        if (SelectedSite is null || string.IsNullOrEmpty(SearchQuery))
        {
            SearchSummary = string.Empty;
            return;
        }

        string folder = !string.IsNullOrWhiteSpace(SearchScopeFolder) && Directory.Exists(SearchScopeFolder)
            ? SearchScopeFolder
            : SelectedSite.DocumentRoot;

        try
        {
            await Task.Delay(140, ct);
            var results = await Task.Run(() =>
                WorkspaceFileService.Search(SelectedSite.DocumentRoot, folder, SearchQuery, SearchMatchCase, SearchUseRegex, 500, ct), ct);

            if (ct.IsCancellationRequested) return;

            int totalMatches = 0;
            foreach (var r in results)
            {
                SearchResults.Add(r);
                totalMatches += r.MatchCount;
            }
            SearchSummary = totalMatches == 0
                ? "No results found"
                : $"{totalMatches} result(s) in {results.Count} file(s)";
        }
        catch (OperationCanceledException) { }
        catch (ArgumentException ex)
        {
            SearchSummary = $"Invalid regex: {ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenSearchMatch(SearchMatch? match)
    {
        if (match is null) return;
        OpenFile(match.FilePath, match.Line, match.Column);
    }

    [RelayCommand]
    private async Task ReplaceAllInFilesAsync()
    {
        if (SelectedSite is null || string.IsNullOrEmpty(SearchQuery) || SearchResults.Count == 0) return;

        int filesChanged = 0;
        var comparison = SearchMatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        Regex? rx = SearchUseRegex
            ? new Regex(SearchQuery, SearchMatchCase ? RegexOptions.None : RegexOptions.IgnoreCase)
            : null;

        foreach (var fileRes in SearchResults.ToList())
        {
            try
            {
                string original = File.ReadAllText(fileRes.FilePath);
                string replaced = rx is not null
                    ? rx.Replace(original, ReplaceQuery)
                    : original.Replace(SearchQuery, ReplaceQuery, comparison);

                if (!string.Equals(original, replaced, StringComparison.Ordinal))
                {
                    File.WriteAllText(fileRes.FilePath, replaced);
                    filesChanged++;

                    // Refresh open tab if already open
                    var openTab = OpenTabs.FirstOrDefault(t => t.FullPath.Equals(fileRes.FilePath, StringComparison.OrdinalIgnoreCase));
                    if (openTab is not null)
                    {
                        openTab.Content = replaced;
                        openTab.IsDirty = false;
                        MonacoOpenModel?.Invoke(openTab.FullPath, openTab.Content, openTab.Language, _getTheme());
                    }
                }
            }
            catch { }
        }

        _setStatus($"Replaced occurrences across {filesChanged} file(s).");
        await RunSearchAsync();
    }

    // ────────────────────────── QUICK OPEN (Ctrl+P) & GO TO LINE (Ctrl+G) ──────────────────────────

    [RelayCommand]
    private void OpenQuickOpen(string? initialPrefix)
    {
        if (SelectedSite is null) return;
        _indexedFiles = WorkspaceFileService.EnumerateFiles(SelectedSite.DocumentRoot, 5000).ToList();
        QuickOpenQuery = initialPrefix ?? string.Empty;
        IsQuickOpenVisible = true;
        UpdateQuickOpenMatches();
    }

    [RelayCommand]
    private void CloseQuickOpen() => IsQuickOpenVisible = false;

    [RelayCommand]
    private void AcceptQuickOpen(QuickOpenItem? item)
    {
        string q = QuickOpenQuery.Trim();
        if (q.StartsWith(':') && int.TryParse(q[1..], out int line) && line > 0 && ActiveTab is not null)
        {
            IsQuickOpenVisible = false;
            MonacoRevealLocation?.Invoke(ActiveTab.FullPath, line, 1);
            return;
        }

        var target = item ?? SelectedQuickOpenItem ?? QuickOpenItems.FirstOrDefault();
        if (target is null) return;
        IsQuickOpenVisible = false;
        OpenFile(target.FullPath);
    }

    private void UpdateQuickOpenMatches()
    {
        QuickOpenItems.Clear();
        if (SelectedSite is null) return;

        string q = QuickOpenQuery.Trim();
        if (q.StartsWith(':')) return; // Go-to-line mode

        var matches = _indexedFiles
            .Select(path =>
            {
                string rel = Path.GetRelativePath(SelectedSite.DocumentRoot, path);
                string name = Path.GetFileName(path);
                int score = ScoreFuzzy(q, name, rel);
                return (path, name, rel, score);
            })
            .Where(x => x.score >= 0)
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.rel.Length)
            .Take(25);

        foreach (var m in matches)
        {
            string? dir = Path.GetDirectoryName(m.rel);
            QuickOpenItems.Add(new QuickOpenItem
            {
                FullPath = m.path,
                Name = m.name,
                RelativePath = m.rel,
                RelativeDir = string.IsNullOrEmpty(dir) ? string.Empty : dir
            });
        }

        SelectedQuickOpenItem = QuickOpenItems.FirstOrDefault();
    }

    private static int ScoreFuzzy(string query, string name, string rel)
    {
        if (string.IsNullOrEmpty(query)) return 100;
        if (name.Equals(query, StringComparison.OrdinalIgnoreCase)) return 1000;
        if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return 800;
        if (name.Contains(query, StringComparison.OrdinalIgnoreCase)) return 600;
        if (rel.Contains(query, StringComparison.OrdinalIgnoreCase)) return 400;

        // Subsequence match (VS Code style: "ip" matches "index.php")
        int qi = 0;
        for (int i = 0; i < rel.Length && qi < query.Length; i++)
        {
            if (char.ToLowerInvariant(rel[i]) == char.ToLowerInvariant(query[qi]))
                qi++;
        }
        return qi == query.Length ? 200 : -1;
    }

    // ────────────────────────── INTEGRATED TERMINAL (Ctrl+`) ──────────────────────────

    [RelayCommand]
    private void ToggleTerminal() => IsTerminalVisible = !IsTerminalVisible;

    [RelayCommand]
    private void ClearTerminal() => TerminalOutput = string.Empty;

    [RelayCommand]
    private async Task RunTerminalCommandAsync()
    {
        string cmd = TerminalCommandInput.Trim();
        if (string.IsNullOrWhiteSpace(cmd)) return;

        TerminalCommandInput = string.Empty;
        string workDir = SelectedSite?.DocumentRoot is { Length: > 0 } root && Directory.Exists(root)
            ? root
            : Environment.CurrentDirectory;

        TerminalOutput += $"\n{workDir}> {cmd}\n";

        try
        {
            string output = await Task.Run(() =>
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c {cmd}",
                    WorkingDirectory = workDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using var proc = Process.Start(psi);
                if (proc is null) return "Failed to start command.";
                string stdout = proc.StandardOutput.ReadToEnd();
                string stderr = proc.StandardError.ReadToEnd();
                proc.WaitForExit(15000);
                return string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}{stderr}";
            });

            TerminalOutput += string.IsNullOrEmpty(output) ? "(done)\n" : output;
            if (TerminalOutput.Length > 18000)
                TerminalOutput = TerminalOutput[^14000..];
        }
        catch (Exception ex)
        {
            TerminalOutput += $"Error: {ex.Message}\n";
        }
    }

    // ────────────────────────── HELPERS ──────────────────────────

    private void UpdateStatusFromActiveTab()
    {
        if (ActiveTab is null)
        {
            BreadcrumbText = SelectedSite?.Domain ?? string.Empty;
            LanguageDisplay = "PLAIN TEXT";
            EolDisplay = "CRLF";
            CursorInfo = "Ln 1, Col 1";
            return;
        }

        string rel = SelectedSite is not null
            ? Path.GetRelativePath(SelectedSite.DocumentRoot, ActiveTab.FullPath)
            : ActiveTab.Title;
        BreadcrumbText = SelectedSite is not null
            ? $"{SelectedSite.Domain}  ›  {rel.Replace("\\", "  ›  ")}"
            : ActiveTab.Title;
        LanguageDisplay = ActiveTab.Language.ToUpperInvariant();
        EolDisplay = ActiveTab.Eol;
        NotifyMonacoCursor(ActiveTab.CursorLine, ActiveTab.CursorColumn, ActiveTab.SelectionLength);
    }

    private void UpdateOpenTabAfterFileRename(string oldPath, string newPath)
    {
        var tab = OpenTabs.FirstOrDefault(t => t.FullPath.Equals(oldPath, StringComparison.OrdinalIgnoreCase));
        if (tab is null) return;

        string newTitle = Path.GetFileName(newPath);
        string newLang = DetectLanguage(newTitle);
        tab.FullPath = newPath;
        tab.Title = newTitle;
        tab.Language = newLang;
        tab.RelativePath = SelectedSite is not null ? Path.GetRelativePath(SelectedSite.DocumentRoot, newPath) : newTitle;
        MonacoRenameModel?.Invoke(oldPath, newPath, newLang);
        if (ReferenceEquals(ActiveTab, tab)) UpdateStatusFromActiveTab();
    }

    private void UpdateOpenTabsAfterFolderRename(string oldFolder, string newFolder)
    {
        string prefix = oldFolder.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var tab in OpenTabs.Where(t => t.FullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            string newPath = Path.Combine(newFolder, tab.FullPath[prefix.Length..]);
            UpdateOpenTabAfterFileRename(tab.FullPath, newPath);
        }
    }

    private void SetupWatcher(string? root)
    {
        _watcher?.Dispose();
        _watcher = null;

        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return;

        try
        {
            _watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                EnableRaisingEvents = true
            };
            _watcher.Created += OnFsChanged;
            _watcher.Deleted += OnFsChanged;
            _watcher.Renamed += OnFsChanged;
        }
        catch { }
    }

    private void OnFsChanged(object sender, FileSystemEventArgs e)
    {
        if (_suppressTreeRebuild) return;
        _watcherDebounceCts?.Cancel();
        _watcherDebounceCts = new CancellationTokenSource();
        var ct = _watcherDebounceCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, ct);
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    if (!HasActiveInlineEdit(FileTree))
                        RefreshTree();
                });
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    private static bool HasActiveInlineEdit(IEnumerable<FileTreeNode> nodes)
    {
        foreach (var n in nodes)
            if (n.IsEditing || HasActiveInlineEdit(n.Children)) return true;
        return false;
    }

    private static void CancelAllInlineEdits(IList<FileTreeNode> nodes)
    {
        for (int i = nodes.Count - 1; i >= 0; i--)
        {
            var n = nodes[i];
            if (n.IsNew) { nodes.RemoveAt(i); continue; }
            n.IsEditing = false;
            CancelAllInlineEdits(n.Children);
        }
    }

    private static void CollectExpandedPaths(IEnumerable<FileTreeNode> nodes, HashSet<string> target)
    {
        foreach (var n in nodes)
        {
            if (n.IsDirectory && n.IsExpanded) target.Add(n.FullPath);
            CollectExpandedPaths(n.Children, target);
        }
    }

    private static void RestoreExpandedState(IEnumerable<FileTreeNode> nodes, HashSet<string> expanded, bool autoExpandTopLevel)
    {
        foreach (var n in nodes)
        {
            if (n.IsDirectory)
            {
                n.IsExpanded = expanded.Contains(n.FullPath) || (autoExpandTopLevel && n.Parent is null);
                RestoreExpandedState(n.Children, expanded, false);
            }
        }
    }

    private static void SetExpandedRecursive(IEnumerable<FileTreeNode> nodes, bool expanded)
    {
        foreach (var n in nodes)
        {
            if (n.IsDirectory)
            {
                n.IsExpanded = expanded;
                SetExpandedRecursive(n.Children, expanded);
            }
        }
    }

    private static bool HighlightNodeByPath(IEnumerable<FileTreeNode> nodes, string fullPath)
    {
        bool found = false;
        foreach (var n in nodes)
        {
            bool childFound = HighlightNodeByPath(n.Children, fullPath);
            if (childFound) n.IsExpanded = true;
            bool match = n.FullPath.Equals(fullPath, StringComparison.OrdinalIgnoreCase);
            n.IsSelected = match;
            if (match || childFound) found = true;
        }
        return found;
    }

    private static string GetUniqueDestinationPath(string dir, string name, bool isDirectory, bool preferCopySuffix = false)
    {
        string candidate = Path.Combine(dir, name);
        if (!preferCopySuffix && !File.Exists(candidate) && !Directory.Exists(candidate))
            return candidate;

        string stem = isDirectory ? name : Path.GetFileNameWithoutExtension(name);
        string ext = isDirectory ? string.Empty : Path.GetExtension(name);
        candidate = Path.Combine(dir, $"{stem} copy{ext}");
        int n = 2;
        while (File.Exists(candidate) || Directory.Exists(candidate))
            candidate = Path.Combine(dir, $"{stem} copy {n++}{ext}");
        return candidate;
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        foreach (var dir in Directory.GetDirectories(sourceDir))
            CopyDirectoryRecursive(dir, Path.Combine(destDir, Path.GetFileName(dir)));
    }

    public static string DetectLanguage(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".php" => "php",
        ".html" or ".htm" => "html",
        ".css" => "css",
        ".scss" => "scss",
        ".less" => "less",
        ".js" or ".mjs" or ".cjs" or ".jsx" => "javascript",
        ".ts" or ".tsx" => "typescript",
        ".json" => "json",
        ".sql" => "sql",
        ".md" or ".markdown" => "markdown",
        ".xml" or ".xaml" or ".csproj" or ".slnx" or ".svg" or ".config" => "xml",
        ".yml" or ".yaml" => "yaml",
        ".cs" => "csharp",
        ".py" => "python",
        ".ps1" => "powershell",
        ".sh" => "shell",
        ".bat" or ".cmd" => "bat",
        _ => "plaintext"
    };

    public void Dispose()
    {
        _watcher?.Dispose();
        _watcherDebounceCts?.Cancel();
        _searchCts?.Cancel();
        try
        {
            if (Directory.Exists(_undoTrashRoot))
            {
                ClearReadOnlyRecursive(_undoTrashRoot);
                Directory.Delete(_undoTrashRoot, recursive: true);
            }
        }
        catch { }
    }
}
