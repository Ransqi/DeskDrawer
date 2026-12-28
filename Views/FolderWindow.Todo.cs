using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DeskDrawer.Models;
using DeskDrawer.Services;

namespace DeskDrawer.Views;

/// To-do view part of FolderWindow: the checklist kept in "待办.md" (see Services.TodoStore) — row selection,
/// in-place editing, the add box, drag-to-reorder with an insertion line, delete with a single-level undo,
/// and the debounced save behind the store's Changed event.
public partial class FolderWindow
{
    /// The rows of the to-do list shown while the panel is in the to-do view (filled by the store).
    public ObservableCollection<TodoItem> TodoItems { get; } = new();

    /// Whether the panel shows the to-do checklist instead of the directory's files.
    public bool IsTodoView => _cfg.ViewMode == ViewMode.Todo;

    private TodoStore? _todos;
    private DispatcherTimer? _todoSaveTimer;
    private DispatcherTimer? _todoDragScrollTimer;
    private ScrollViewer? _todoScroll;
    private TodoItem? _editingTodo;
    private (List<TodoItem> Items, int Index)? _todoUndo;
    private bool _todoReloadPending;
    private TodoItem? _todoPressed;
    private bool _todoPressWasSelected;
    private Point _todoPressOrigin;
    private bool _todoDragging;
    private bool _todoDragCaptureTaken;
    private Point _todoDragLastPos;

    /// Creates the two to-do timers on first use: not as field initializers, because field initialization order across partial-class files is not guaranteed.
    private void EnsureTodoTimers()
    {
        if (_todoSaveTimer != null)
        {
            return;
        }
        _todoSaveTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(300) };
        _todoSaveTimer.Tick += (_, _) => { _todoSaveTimer.Stop(); _todos?.SaveNow(); };
        _todoDragScrollTimer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
        _todoDragScrollTimer.Tick += (_, _) => TodoDragScrollTick();
    }

    // ---------------------------------------------------------------- 生命周期与刷新

    /// Rebinds the store when the panel's directory changed, saving the previous list first.
    private void EnsureTodoStore()
    {
        if (_todos != null && string.Equals(_todos.Directory, _cfg.Directory, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        _todos?.SaveNow();
        _todos = new TodoStore(_cfg.Directory, TodoItems);
        _todos.Changed += OnTodosChanged;
    }

    private void OnTodosChanged()
    {
        _todoSaveTimer?.Stop();
        _todoSaveTimer?.Start();
        UpdateTodoChrome();
    }

    private void EnterTodoView()
    {
        EnsureTodoTimers();
        EnsureTodoStore();
        ReloadTodos();
        if (IsLoaded)
        {
            TodoView.UpdateLayout();
            _todoScrollbar.Attach(FindScrollViewer(TodoList));
        }
    }

    private void LeaveTodoView()
    {
        if (_editingTodo is { } editing)
        {
            FinishTodoEdit(editing, commit: true, refocus: false);
        }
        _todos?.SaveNow();
    }

    private void TodoList_Loaded(object sender, RoutedEventArgs e) => _todoScrollbar.Attach(FindScrollViewer(TodoList));

    private void ReloadTodos()
    {
        EnsureTodoStore();
        // 行编辑框打开或新增框有文字时推迟重载，结束后由 FinishTodoEdit / TodoInput 补上
        if (_editingTodo != null || TodoInput.Text.Length > 0)
        {
            _todoReloadPending = true;
            return;
        }
        _todoReloadPending = false;
        if (_todos!.ReloadIfChanged())
        {
            _todoUndo = null;
        }
        var missing = !Directory.Exists(_cfg.Directory);
        MissingPanel.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        MissingText.Text = $"目录不存在：{_cfg.Directory}";
        TodoEmptyHint.Visibility = !missing && TodoItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Visibility = Visibility.Collapsed;
        UpdateTodoChrome();
    }

    /// Refreshes the to-do chrome: the "done/total" counters and which rows "hide completed" collapses.
    private void UpdateTodoChrome()
    {
        var total = TodoItems.Count;
        var done = TodoItems.Count(i => i.IsDone);
        TodoProgress.Text = TodoCount.Text = $"{done}/{total}";
        TodoProgress.Visibility = IsTodoView && total > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var item in TodoItems)
        {
            item.IsHidden = _cfg.HideDoneTodos && item.IsDone;
        }
    }

    private void SetHideDoneTodos(bool hide)
    {
        _cfg.HideDoneTodos = hide;
        UpdateTodoChrome();
        App.Host.Save();
    }

    private void TodoInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        TodoInputHint.Visibility = TodoInput.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- 行内编辑（仿主文件的 BeginInlineRename / FinishInlineRename）

    private void BeginTodoEdit(TodoItem item)
    {
        if (_closed)
        {
            return;
        }
        if (_editingTodo is { } current && current != item)
        {
            FinishTodoEdit(current, commit: true, refocus: false);
        }
        if (_editingTodo == item)
        {
            return;
        }
        _editingTodo = item;
        item.EditText = item.Text;
        item.IsEditing = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_editingTodo != item)
            {
                return;
            }
            if (TodoList.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container
                || FindVisualChild<TextBox>(container) is not { } editor)
            {
                return;
            }
            editor.Focus();
            editor.SelectAll();
        }));
    }

    private void FinishTodoEdit(TodoItem item, bool commit, bool refocus)
    {
        if (_editingTodo != item)
        {
            return;
        }
        var text = item.EditText.Trim();
        var index = TodoItems.IndexOf(item);
        _editingTodo = null;
        item.IsEditing = false;
        if (commit)
        {
            if (text.Length == 0)
            {
                // 提交空文字 = 删除该条
                DeleteTodos(new[] { item });
            }
            else if (text != item.Text)
            {
                var oldText = item.Text;
                item.Text = text; // store 会标脏
                SyncTodoWorkspaceRename(item, oldText);
            }
        }
        if (refocus)
        {
            if (!commit)
            {
                // 取消：保持该行选中，焦点回列表
                TodoList.Focus();
            }
            else if (TodoItems.Count > 0
                     && TodoItems.ElementAtOrDefault(Math.Min(index, TodoItems.Count - 1)) is { } next)
            {
                TodoList.SelectedItem = next;
                TodoList.ScrollIntoView(next);
                TodoList.Focus();
            }
            else
            {
                // 列表已空：焦点交给新增框
                TodoInput.Focus();
            }
        }
        if (_todoReloadPending)
        {
            ReloadTodos();
        }
    }

    private void TodoEditor_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: TodoItem item } || _editingTodo != item)
        {
            return;
        }
        if (e.Key == Key.ImeProcessed)
        {
            return;
        }
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            FinishTodoEdit(item, commit: true, refocus: true);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            FinishTodoEdit(item, commit: false, refocus: true);
        }
    }

    private void TodoEditor_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not TextBox { DataContext: TodoItem item } || _editingTodo != item)
        {
            return;
        }
        FinishTodoEdit(item, commit: true, refocus: false);
    }

    // ---------------------------------------------------------------- 新增框

    private void TodoInput_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed)
        {
            return;
        }
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            var text = TodoInput.Text.Trim();
            if (text.Length == 0)
            {
                return;
            }
            EnsureTodoStore();
            var item = _todos!.Add(text);
            EnsureTodoWorkspace(item);
            TodoInput.Clear();
            TodoList.ScrollIntoView(item);
            if (_todoReloadPending)
            {
                ReloadTodos();
            }
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            TodoInput.Clear();
            TodoList.Focus();
        }
    }

    // ---------------------------------------------------------------- 工作空间文件夹（与待办同名，见 TodoItem.WorkspaceFolderName）

    /// Creates the todo's workspace folder when it is missing (no-op when the panel directory is gone
    /// or the name has no legal character left).
    private void EnsureTodoWorkspace(TodoItem item)
    {
        if (item.WorkspaceName.Length == 0 || !Directory.Exists(_cfg.Directory))
        {
            return;
        }
        var path = Path.Combine(_cfg.Directory, item.WorkspaceName);
        if (Directory.Exists(path))
        {
            return;
        }
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex)
        {
            Log.Error("创建待办工作空间失败: " + path, ex);
        }
    }

    /// Opens the todo's workspace in Explorer, creating the folder first when it is missing (older lists have
    /// no folders yet — the click is where they appear).
    private void OpenTodoWorkspace(TodoItem item)
    {
        if (item.WorkspaceName.Length == 0 || !Directory.Exists(_cfg.Directory))
        {
            return;
        }
        EnsureTodoWorkspace(item);
        ShellService.OpenFolder(Path.Combine(_cfg.Directory, item.WorkspaceName));
    }

    /// After a rename: moves the workspace folder to the new name. Skipped when another remaining todo still
    /// uses the old name (the folder belongs to it) or the target name is taken; a missing old folder simply
    /// leaves nothing to move.
    private void SyncTodoWorkspaceRename(TodoItem item, string oldText)
    {
        var oldName = TodoItem.WorkspaceFolderName(oldText);
        var newName = item.WorkspaceName;
        if (oldName.Length == 0 || newName.Length == 0
            || string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }
        if (TodoItems.Any(i => i != item && string.Equals(i.WorkspaceName, oldName, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }
        var oldPath = Path.Combine(_cfg.Directory, oldName);
        var newPath = Path.Combine(_cfg.Directory, newName);
        if (!Directory.Exists(oldPath) || Directory.Exists(newPath))
        {
            return;
        }
        try
        {
            Directory.Move(oldPath, newPath);
        }
        catch (Exception ex)
        {
            Log.Error("待办工作空间改名失败: " + oldPath + " → " + newPath, ex);
        }
    }

    /// Moves the workspaces of removed todos to the Recycle Bin; a name another remaining todo still uses is
    /// left alone (shared folders survive until their last owner is deleted).
    private void RecycleTodoWorkspaces(IReadOnlyList<TodoItem> removed)
    {
        if (!Directory.Exists(_cfg.Directory))
        {
            return;
        }
        var remaining = TodoItems.Select(i => i.WorkspaceName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paths = removed
            .Select(i => i.WorkspaceName)
            .Where(n => n.Length > 0 && !remaining.Contains(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(n => Path.Combine(_cfg.Directory, n))
            .Where(Directory.Exists)
            .ToList();
        if (paths.Count == 0)
        {
            return;
        }
        try
        {
            FileOperations.DeleteToRecycleBin(_hwnd, paths);
        }
        catch (Exception ex)
        {
            Log.Error("删除待办工作空间失败: " + string.Join("; ", paths), ex);
        }
    }

    private void TodoWorkspace_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TodoItem item })
        {
            OpenTodoWorkspace(item);
        }
    }

    // ---------------------------------------------------------------- 删除 / 撤销 / 排序

    private void DeleteTodos(IReadOnlyList<TodoItem> items)
    {
        var existing = items.Where(TodoItems.Contains).ToList();
        if (existing.Count == 0)
        {
            return;
        }
        var index = TodoItems.IndexOf(existing[0]);
        foreach (var item in existing)
        {
            _todos?.Remove(item);
        }
        RecycleTodoWorkspaces(existing);
        _todoUndo = (existing, index);
        if (TodoItems.Count > 0 && TodoItems.ElementAtOrDefault(Math.Min(index, TodoItems.Count - 1)) is { } next)
        {
            TodoList.SelectedItem = next;
        }
    }

    private void DeleteSelectedTodo()
    {
        if (TodoList.SelectedItem is TodoItem item)
        {
            DeleteTodos(new[] { item });
        }
    }

    private void ClearDoneTodos() => DeleteTodos(TodoItems.Where(i => i.IsDone).ToList());

    private void UndoTodoDelete()
    {
        if (_todoUndo is not { } undo)
        {
            return;
        }
        _todoUndo = null;
        var index = Math.Clamp(undo.Index, 0, TodoItems.Count);
        foreach (var item in undo.Items)
        {
            _todos?.Insert(item, index++);
            EnsureTodoWorkspace(item); // 文件夹已进回收站：补一个空的新文件夹
        }
        var first = undo.Items[0];
        TodoList.SelectedItem = first;
        TodoList.ScrollIntoView(first);
    }

    /// Moves the row to index — the number of other visible rows above the drop point, i.e. the row's final index after removal.
    private void MoveTodo(TodoItem item, int index)
    {
        _todos?.Move(item, index);
        TodoList.SelectedItem = item;
        TodoList.ScrollIntoView(item);
    }

    private void MoveSelectedTodo(int delta)
    {
        if (TodoList.SelectedItem is not TodoItem item)
        {
            return;
        }
        var index = TodoItems.IndexOf(item);
        var target = index + delta;
        if (index < 0 || target < 0 || target > TodoItems.Count - 1)
        {
            return;
        }
        _todos?.Move(item, target);
        TodoList.ScrollIntoView(item);
    }

    // ---------------------------------------------------------------- 行右键菜单

    private ContextMenu BuildTodoItemMenu(TodoItem item)
    {
        var index = TodoItems.IndexOf(item);
        var menu = new ContextMenu();
        menu.Items.Add(Mi("编辑", () => BeginTodoEdit(item), "F2"));
        menu.Items.Add(Mi("删除", () => DeleteTodos(new[] { item }), "Del"));
        menu.Items.Add(new Separator());
        var up = Mi("上移", () => MoveSelectedTodo(-1), "Alt+↑");
        up.IsEnabled = index > 0;
        menu.Items.Add(up);
        var down = Mi("下移", () => MoveSelectedTodo(1), "Alt+↓");
        down.IsEnabled = index >= 0 && index < TodoItems.Count - 1;
        menu.Items.Add(down);
        return menu;
    }

    private void TodoList_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (TodoItemAt(e.OriginalSource as DependencyObject) is not { } item)
        {
            return;
        }
        if (TodoList.SelectedItem != item)
        {
            TodoList.SelectedItem = item;
        }
        e.Handled = true;
        OpenMenu(BuildTodoItemMenu(item), TodoList);
    }

    private void TodoDelete_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TodoItem item })
        {
            DeleteTodos(new[] { item });
        }
    }

    // ---------------------------------------------------------------- 键盘（主文件在 OriginalSource is TextBox 的早退之后调用）

    private void TodoPreviewKeyDown(KeyEventArgs e)
    {
        var item = TodoList.SelectedItem as TodoItem;
        // 按住 Alt 时按键走 WM_SYSKEYDOWN，WPF 报 Key.System，真实键在 SystemKey 里
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Delete when item != null:
                DeleteSelectedTodo();
                e.Handled = true;
                break;
            case Key.F2 when item != null:
            case Key.Enter when item != null:
                BeginTodoEdit(item);
                e.Handled = true;
                break;
            case Key.Z when Keyboard.Modifiers == ModifierKeys.Control:
                UndoTodoDelete();
                e.Handled = true;
                break;
            case Key.Up when (Keyboard.Modifiers & ModifierKeys.Alt) != 0 && item != null:
                MoveSelectedTodo(-1);
                e.Handled = true;
                break;
            case Key.Down when (Keyboard.Modifiers & ModifierKeys.Alt) != 0 && item != null:
                MoveSelectedTodo(1);
                e.Handled = true;
                break;
            case Key.Escape:
                // TodoList 是单选模式，SelectedItems 集合只读，清空选中要用 SelectedItem
                TodoList.SelectedItem = null;
                e.Handled = true;
                break;
        }
    }

    // ---------------------------------------------------------------- 拖动排序（纯鼠标捕获，不走 OLE 拖放）

    /// Walks up from the hit element to the first T, stopping at the row container: something above the ListBoxItem does not count.
    private static T? AncestorBeforeRow<T>(DependencyObject? source) where T : DependencyObject
    {
        var node = source;
        while (node != null)
        {
            if (node is T match)
            {
                return match;
            }
            if (node is ListBoxItem)
            {
                return null;
            }
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    private static TodoItem? TodoItemAt(DependencyObject? source)
    {
        var node = source;
        while (node != null)
        {
            if (node is ListBoxItem item)
            {
                return item.DataContext as TodoItem;
            }
            node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        }
        return null;
    }

    /// The click landed in the editor of the row that is being edited: the text box handles it.
    private bool IsInActiveTodoEditor(DependencyObject? source) =>
        _editingTodo != null && TodoItemAt(source) == _editingTodo && IsInLabelArea(source);

    private static bool IsInTodoCheck(DependencyObject? source) => AncestorBeforeRow<CheckBox>(source) != null;

    /// Any in-row button (workspace, delete): it handles its own click, the row just gets selected.
    private static bool IsInRowButton(DependencyObject? source) => AncestorBeforeRow<Button>(source) != null;

    private void TodoList_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (IsInActiveTodoEditor(source))
        {
            return;
        }
        if (TodoItemAt(source) is not { } item)
        {
            // 空白处：清空选中，焦点交给列表（单选模式下 SelectedItems 集合只读，用 SelectedItem）
            TodoList.SelectedItem = null;
            TodoList.Focus();
            return;
        }
        if (IsInTodoCheck(source) || IsInRowButton(source))
        {
            // 复选框 / 行内按钮自己处理这次点击；这里只保证行被选中，不接管鼠标
            TodoList.SelectedItem = item;
            return;
        }
        if (e.ClickCount >= 2)
        {
            e.Handled = true;
            TodoList.SelectedItem = item;
            BeginTodoEdit(item);
            return;
        }
        // 记下按下时的状态：拖动排序从这里起步；没拖动的话，「再点一次已选中行」在松手时进入编辑
        _todoPressed = item;
        _todoPressWasSelected = TodoList.SelectedItems.Contains(item);
        _todoDragging = false;
        _todoPressOrigin = e.GetPosition(this);
        Dispatcher.BeginInvoke(DispatcherPriority.Send, new Action(TakeTodoDragCapture));
    }

    /// 把鼠标捕获从按下的条目容器抢到列表上（容器按下时会自己拿捕获）：拖动经过其它行时不会改掉选中。
    /// 必须用 Send 优先级，在下一次鼠标移动之前生效——与图标视图的 TakeDragCapture 同一套路。
    /// BandActive 要在捕获之前置位：基类在捕获变化时启动自动滚动计时器，它会在光标停在列表外时沿路改选条目。
    private void TakeTodoDragCapture()
    {
        if (_closed || _todoPressed == null || Mouse.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }
        (Mouse.Captured as UIElement)?.ReleaseMouseCapture();
        TodoList.BandActive = true;
        _todoDragCaptureTaken = TodoList.CaptureMouse();
    }

    private void TodoList_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_todoPressed == null)
        {
            return;
        }
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndTodoPress();
            return;
        }
        var p = e.GetPosition(this);
        if (!_todoDragging)
        {
            if (Math.Abs(p.X - _todoPressOrigin.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(p.Y - _todoPressOrigin.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }
            // 拖动成立：这次按下不再当作「点击」
            _todoDragging = true;
            _todoPressWasSelected = false;
            _draggingOut = true;                 // 穿透模式下拖动期间保持接收鼠标
            TodoList.SelectedItem = _todoPressed;
            _todoDragScrollTimer?.Start();
        }
        e.Handled = true;                         // 不让 ListBox 在拖动途中改选
        _todoDragLastPos = e.GetPosition(TodoList);
        UpdateTodoDragLine();
    }

    private void TodoList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_todoPressed == null)
        {
            return;
        }
        var item = _todoPressed;
        var wasDragging = _todoDragging;
        var wasSelected = _todoPressWasSelected;
        var local = e.GetPosition(TodoList);
        // 落点要在 EndTodoPress 之前算：TodoDropIndex 靠 _todoPressed 排除被拖的行
        var index = wasDragging ? TodoDropIndex(new Point(local.X, Math.Clamp(local.Y, 0, TodoList.ActualHeight))) : 0;
        EndTodoPress();
        if (wasDragging)
        {
            e.Handled = true;
            MoveTodo(item, index);
        }
        else if (wasSelected)
        {
            // 与图标 / 列表视图的原地改名一致：再点一次已选中行 → 进入编辑
            BeginTodoEdit(item);
        }
    }

    /// 鼠标捕获被系统拿走（例如别的窗口弹出）：结束拖动。
    private void TodoList_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_todoDragCaptureTaken)
        {
            EndTodoPress();
        }
    }

    /// Ends the press / drag gesture: hides the insertion line, stops auto-scroll, releases the capture.
    private void EndTodoPress()
    {
        _todoPressed = null;
        _todoDragging = false;
        _draggingOut = false;
        _todoDragScrollTimer?.Stop();
        DropCell.Visibility = Visibility.Collapsed;
        if (_todoDragCaptureTaken)
        {
            _todoDragCaptureTaken = false;
            if (TodoList.IsMouseCaptured)
            {
                TodoList.ReleaseMouseCapture();
            }
        }
        // 捕获释放之后再关：顺序与框选的 EndBand 一致
        TodoList.BandActive = false;
    }

    /// The insert index for a dragged row at this list position: the number of other visible rows whose vertical
    /// midpoint is above the cursor.
    private int TodoDropIndex(Point local)
    {
        var index = 0;
        foreach (var item in TodoItems)
        {
            if (item == _todoPressed || item.IsHidden
                || TodoList.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container
                || container.RenderSize.Height <= 0)
            {
                continue;
            }
            var top = container.TranslatePoint(new Point(0, 0), TodoList).Y;
            if (local.Y >= top + container.RenderSize.Height / 2)
            {
                index++;
            }
        }
        return index;
    }

    /// Draws the 2px insertion line in BandLayer above the index-th other visible row (below the last one at the end).
    private void ShowTodoDropIndex(int index)
    {
        var others = TodoItems.Where(i => i != _todoPressed && !i.IsHidden).ToList();
        ListBoxItem? anchor = null;
        var y = 0.0;
        if (others.Count > 0)
        {
            var at = Math.Min(index, others.Count - 1);
            if (TodoList.ItemContainerGenerator.ContainerFromItem(others[at]) is ListBoxItem container && container.RenderSize.Height > 0)
            {
                var topLeft = container.TranslatePoint(new Point(0, 0), BandLayer);
                y = index < others.Count ? topLeft.Y : topLeft.Y + container.RenderSize.Height;
                anchor = container;
            }
        }
        if (anchor == null)
        {
            DropCell.Visibility = Visibility.Collapsed;
            return;
        }
        Canvas.SetLeft(DropCell, 0);
        Canvas.SetTop(DropCell, y - 1);
        DropCell.Width = Math.Max(0, BandLayer.ActualWidth);
        DropCell.Height = 2;
        DropCell.Visibility = Visibility.Visible;
    }

    private void UpdateTodoDragLine()
    {
        if (_todoPressed == null)
        {
            return;
        }
        ShowTodoDropIndex(TodoDropIndex(new Point(_todoDragLastPos.X, Math.Clamp(_todoDragLastPos.Y, 0, TodoList.ActualHeight))));
    }

    /// While dragging near the top / bottom edge of the list: scrolls 14px per tick and keeps the line current (real cursor position, the mouse may be outside the window).
    private void TodoDragScrollTick()
    {
        if (!_todoDragging || _todoPressed == null)
        {
            _todoDragScrollTimer?.Stop();
            return;
        }
        var viewer = _todoScroll ??= FindScrollViewer(TodoList);
        if (viewer == null || !Native.GetCursorPos(out var pt))
        {
            return;
        }
        var local = TodoList.PointFromScreen(new Point(pt.X, pt.Y));
        if (local.Y < 28)
        {
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset - 14);
        }
        else if (local.Y > TodoList.ActualHeight - 28)
        {
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset + 14);
        }
        _todoDragLastPos = local;
        UpdateTodoDragLine();
    }
}
