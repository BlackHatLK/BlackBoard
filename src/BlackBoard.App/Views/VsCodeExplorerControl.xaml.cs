using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BlackBoard.App.ViewModels;
using BlackBoard.Core.Models;

namespace BlackBoard.App.Views;

public partial class VsCodeExplorerControl : UserControl
{
    private Point _dragStartPoint;
    private FileTreeNode? _draggedNode;

    public VsCodeExplorerControl()
    {
        InitializeComponent();
    }

    private IdeWorkspaceViewModel? Vm => DataContext as IdeWorkspaceViewModel;

    public void FocusSearchInput()
    {
        Dispatcher.BeginInvoke(() =>
        {
            SearchFilesBox.Focus();
            SearchFilesBox.SelectAll();
        });
    }

    private void ExplorerTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is FileTreeNode node)
            Vm?.SelectNode(node, openIfFile: true);
    }

    private void ExplorerTree_KeyDown(object sender, KeyEventArgs e)
    {
        if (Vm is null) return;
        if (e.OriginalSource is TextBox) return; // Don't hijack keys while inline editing

        if (e.Key == Key.F2)
        {
            Vm.BeginRenameCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            Vm.DeleteItemCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Vm.CopyItemCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.X && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Vm.CutItemCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Vm.PasteItemCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Vm.UndoExplorerActionCommand.Execute(null);
            e.Handled = true;
        }
        else if ((e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control) ||
                 (e.Key == Key.Z && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
        {
            Vm.RedoExplorerActionCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void ExplorerTree_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        _dragStartPoint = e.GetPosition(null);
        _draggedNode = FindTreeNodeFromVisual(e.OriginalSource as DependencyObject);
    }

    private void ExplorerTree_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _draggedNode is null || _draggedNode.IsEditing)
            return;

        Vector diff = _dragStartPoint - e.GetPosition(null);
        if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
        {
            var nodeToDrag = _draggedNode;
            _draggedNode = null;
            DragDrop.DoDragDrop(ExplorerTree, new DataObject(typeof(FileTreeNode), nodeToDrag), DragDropEffects.Move);
        }
    }

    private void ExplorerTree_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(FileTreeNode)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void ExplorerTree_Drop(object sender, DragEventArgs e)
    {
        if (Vm is null) return;
        if (!e.Data.GetDataPresent(typeof(FileTreeNode))) return;
        if (e.Data.GetData(typeof(FileTreeNode)) is not FileTreeNode sourceNode) return;

        var targetNode = FindTreeNodeFromVisual(e.OriginalSource as DependencyObject);
        string? targetDir = targetNode switch
        {
            null => null,
            { IsDirectory: true } => targetNode.FullPath,
            _ => Path.GetDirectoryName(targetNode.FullPath)
        };

        Vm.MoveItem(sourceNode, targetDir);
        e.Handled = true;
    }

    private void ExplorerTree_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? source = e.OriginalSource as DependencyObject;
        while (source is not null && source is not TreeViewItem)
            source = VisualTreeHelper.GetParent(source);

        if (source is TreeViewItem item)
        {
            item.IsSelected = true;
            item.Focus();
            if (item.DataContext is FileTreeNode node)
                Vm?.SelectNode(node, openIfFile: false);
        }
    }

    private void InlineEditBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox tb && tb.IsVisible)
        {
            Dispatcher.BeginInvoke(() =>
            {
                tb.Focus();
                // VS Code behavior: select filename stem without extension when renaming a file
                if (tb.DataContext is FileTreeNode node && !node.IsDirectory && !node.IsNew)
                {
                    int dotIdx = tb.Text.LastIndexOf('.');
                    if (dotIdx > 0) tb.Select(0, dotIdx);
                    else tb.SelectAll();
                }
                else
                {
                    tb.SelectAll();
                }
            });
        }
    }

    private void InlineEditBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox tb || tb.DataContext is not FileTreeNode node) return;

        if (e.Key == Key.Enter)
        {
            Vm?.CommitInlineEdit(node);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Vm?.CancelInlineEdit(node);
            e.Handled = true;
        }
    }

    private void InlineEditBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox tb && tb.DataContext is FileTreeNode node && node.IsEditing)
            Vm?.CommitInlineEdit(node);
    }

    private void OpenEditorRow_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is EditorTab tab)
            Vm?.SelectTabCommand.Execute(tab);
    }

    private void SearchMatch_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is SearchMatch match)
            Vm?.OpenSearchMatchCommand.Execute(match);
    }

    private static FileTreeNode? FindTreeNodeFromVisual(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is TreeViewItem item && item.DataContext is FileTreeNode node)
                return node;
            source = VisualTreeHelper.GetParent(source);
        }
        return null;
    }
}
