using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DeskDrawer.Models;

namespace DeskDrawer.Services;

/// The to-do list of a panel, kept as a Markdown task list in "directory\待办.md":
/// one "- [ ] text" (open) or "- [x] text" (done) per line. Pure and synchronous on purpose — no timers and
/// no WPF types — so tools\todocheck.cs can exercise it through reflection. The owning window debounces
/// saves: it restarts its timer on every <see cref="Changed"/> and calls <see cref="SaveNow"/>.
public sealed class TodoStore
{
    /// File name of the list inside the panel's directory.
    public const string FileName = "待办.md";

    /// Matches one task-list line: optional indent, bullet, "[ ]" / "[x]" / "[X]", then the text.
    private static readonly Regex TaskLine = new(
        @"^\s*[-*+]\s+\[([ xX])\]\s*(.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly ObservableCollection<TodoItem> _items;
    private string? _lastDiskText;
    private readonly HashSet<TodoItem> _hooked = new();

    /// Creates a store for the directory and fills items from the file (an empty list when the file is missing):
    /// the given collection is cleared first and then owned by the store.
    public TodoStore(string directory, ObservableCollection<TodoItem> items)
    {
        Directory = directory;
        Path = System.IO.Path.Combine(directory, FileName);
        _items = items;
        _lastDiskText = ReadDiskText();
        items.Clear();
        foreach (var item in Parse(_lastDiskText ?? ""))
        {
            Hook(item);
            items.Add(item);
        }
    }

    /// The panel directory the list file lives in.
    public string Directory { get; }

    /// Full path of the list file.
    public string Path { get; }

    /// Whether the file on disk is behind the in-memory list.
    public bool IsDirty { get; private set; }

    /// Raised after the list or an item's Text / IsDone changed; the owner schedules a save and refreshes its chrome.
    public event Action? Changed;

    /// Parses the file text: task-list lines become items, blank lines are skipped, any other non-empty line
    /// becomes an open item whose text is the line without leading and trailing whitespace.
    public static List<TodoItem> Parse(string text)
    {
        var items = new List<TodoItem>();
        if (text.StartsWith('\uFEFF'))
        {
            text = text[1..];
        }
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            var match = TaskLine.Match(line);
            if (match.Success)
            {
                items.Add(new TodoItem { Text = match.Groups[2].Value.Trim(), IsDone = match.Groups[1].Value != " " });
            }
            else
            {
                items.Add(new TodoItem { Text = line.Trim() });
            }
        }
        return items;
    }

    /// Renders items as task-list lines joined with CRLF (no trailing line break).
    public static string Serialize(IEnumerable<TodoItem> items)
    {
        // 文字必须压成单行：文件格式是“每行一条”，换行会拆散条目
        return string.Join("\r\n", items.Select(i => (i.IsDone ? "- [x] " : "- [ ] ") + SingleLine(i.Text)));
    }

    /// Collapses line breaks into spaces and trims the ends, so an item always stays on one line.
    private static string SingleLine(string text) => text.Replace('\r', ' ').Replace('\n', ' ').Trim();

    /// The current text of the file, or null when the file does not exist.
    public string? ReadDiskText()
    {
        if (!File.Exists(Path))
        {
            return null;
        }
        try
        {
            return File.ReadAllText(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error("读取待办文件失败: " + Path, ex);
            return null;
        }
    }

    /// Re-reads the file and rebuilds items when its text differs from what was last read or written; returns whether it did.
    public bool ReloadIfChanged()
    {
        var text = ReadDiskText();
        if (text == _lastDiskText)
        {
            return false;
        }
        UnhookAll();
        _items.Clear();
        foreach (var item in Parse(text ?? ""))
        {
            Hook(item);
            _items.Add(item);
        }
        _lastDiskText = text;
        IsDirty = false;
        return true;
    }

    /// Writes the list to the file atomically (temporary file, then replace / move). Does nothing when nothing
    /// changed, and creates the file only once the list has at least one item.
    public void SaveNow()
    {
        if (!IsDirty)
        {
            return;
        }

        // 空清单且文件还不存在：不建空文件，等第一次有条目时再创建
        if (_items.Count == 0 && !File.Exists(Path))
        {
            IsDirty = false;
            return;
        }
        try
        {
            var text = Serialize(_items);
            var tmp = Path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(Path))
            {
                File.Replace(tmp, Path, null);
            }
            else
            {
                File.Move(tmp, Path);
            }
            _lastDiskText = text;
            IsDirty = false;
        }
        catch (Exception ex)
        {
            Log.Error("保存待办文件失败: " + Path, ex);
        }
    }

    /// Appends an open item with the given text and returns it.
    public TodoItem Add(string text)
    {
        var item = new TodoItem { Text = (text ?? "").Trim() };
        Hook(item);
        _items.Add(item);
        MarkDirty();
        return item;
    }

    /// Removes the item; returns whether it was in the list.
    public bool Remove(TodoItem item)
    {
        if (!_items.Contains(item))
        {
            return false;
        }
        _items.Remove(item);
        Unhook(item);
        MarkDirty();
        return true;
    }

    /// Removes the item and re-inserts it so that it ends at newIndex in the resulting list (clamped to the list
    /// range); does nothing when it is already there.
    public void Move(TodoItem item, int newIndex)
    {
        var old = _items.IndexOf(item);
        if (old < 0)
        {
            return;
        }
        // newIndex 是“移除后在结果列表里的最终下标”
        newIndex = Math.Clamp(newIndex, 0, _items.Count - 1);
        _items.RemoveAt(old);
        if (newIndex == old)
        {
            // 原位：还原后直接返回，不算改动
            _items.Insert(old, item);
            return;
        }
        _items.Insert(Math.Min(newIndex, _items.Count), item);
        MarkDirty();
    }

    /// Inserts an existing item — for example one removed a moment ago, to undo that — at the index (clamped to
    /// the list range); the item keeps its text and done state.
    public void Insert(TodoItem item, int index)
    {
        index = Math.Clamp(index, 0, _items.Count);
        Hook(item);
        _items.Insert(index, item);
        MarkDirty();
    }

    /// Removes every done item and returns them in their previous order.
    public List<TodoItem> ClearDone()
    {
        var done = _items.Where(i => i.IsDone).ToList();
        foreach (var item in done)
        {
            _items.Remove(item);
            Unhook(item);
        }
        if (done.Count > 0)
        {
            MarkDirty();
        }
        return done;
    }

    /// Marks the store dirty and notifies the owning window.
    private void MarkDirty()
    {
        IsDirty = true;
        Changed?.Invoke();
    }

    /// Starts watching an item's text and done state; view-only properties (IsHidden / IsEditing / EditText) are ignored.
    private void Hook(TodoItem item)
    {
        if (!_hooked.Add(item))
        {
            return;
        }
        item.PropertyChanged += OnItemPropertyChanged;
    }

    /// Stops watching an item and drops it from the hooked set.
    private void Unhook(TodoItem item)
    {
        if (_hooked.Remove(item))
        {
            item.PropertyChanged -= OnItemPropertyChanged;
        }
    }

    /// Unsubscribes every watched item; used before the list is rebuilt from disk.
    private void UnhookAll()
    {
        foreach (var item in _hooked)
        {
            item.PropertyChanged -= OnItemPropertyChanged;
        }
        _hooked.Clear();
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // 只有持久化的两个属性算改动；IsHidden / IsEditing / EditText 是面板视图状态
        if (e.PropertyName == nameof(TodoItem.Text) || e.PropertyName == nameof(TodoItem.IsDone))
        {
            MarkDirty();
        }
    }
}
