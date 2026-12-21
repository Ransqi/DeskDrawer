using System;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Media.Imaging;

namespace DeskDrawer.Models;

/// An entry in a panel (a file, folder, or shortcut).
public sealed class ItemEntry : INotifyPropertyChanged
{
    public ItemEntry(string fullPath, string displayName, string labelText, bool isDirectory, bool isShortcut, bool isUrl, long lastWriteTick)
    {
        FullPath = fullPath;
        DisplayName = displayName;
        LabelText = labelText;
        IsDirectory = isDirectory;
        IsShortcut = isShortcut;
        IsUrl = isUrl;
        LastWriteTick = lastWriteTick;
        ModifiedText = new DateTime(lastWriteTick, DateTimeKind.Utc).ToLocalTime().ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);
    }

    public string FullPath { get; }
    public string DisplayName { get; }
    public string ModifiedText { get; }

    /// 按 Windows 桌面折行规则预先分好行的标签文字（行与行之间用 \n 分隔，最多两行）。
    public string LabelText { get; }
    public bool IsDirectory { get; }
    public bool IsShortcut { get; }
    public bool IsUrl { get; }
    public long LastWriteTick { get; }

    /// The grid cell the icon is drawn on; assigned by the panel's layout on every pass (not persisted here).
    public int Col { get; set; }

    public int Row { get; set; }

    private BitmapSource? _icon;

    public BitmapSource? Icon
    {
        get => _icon;
        set
        {
            if (ReferenceEquals(_icon, value))
            {
                return;
            }
            _icon = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon)));
        }
    }

    private bool _isCut;

    /// 剪切标记（Ctrl+X）：为 true 时条目在列表里呈半透明，与资源管理器里被剪切的图标一致。
    public bool IsCut
    {
        get => _isCut;
        set
        {
            if (_isCut == value)
            {
                return;
            }
            _isCut = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCut)));
        }
    }

    private bool _isEditing;

    /// 条目正在原地重命名（模板显示 NameEditor 输入框）。
    public bool IsEditing
    {
        get => _isEditing;
        set
        {
            if (_isEditing == value)
            {
                return;
            }
            _isEditing = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsEditing)));
        }
    }

    private string _editName = "";

    /// 原地重命名输入框里的文字。
    public string EditName
    {
        get => _editName;
        set
        {
            if (_editName == value)
            {
                return;
            }
            _editName = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EditName)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
