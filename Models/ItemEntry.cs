using System.ComponentModel;
using System.Windows.Media.Imaging;

namespace DeskDrawer.Models;

/// An entry in a panel (a file, folder, or shortcut).
public sealed class ItemEntry : INotifyPropertyChanged
{
    public ItemEntry(string fullPath, string displayName, bool isDirectory, bool isShortcut, bool isUrl, long lastWriteTick)
    {
        FullPath = fullPath;
        DisplayName = displayName;
        IsDirectory = isDirectory;
        IsShortcut = isShortcut;
        IsUrl = isUrl;
        LastWriteTick = lastWriteTick;
    }

    public string FullPath { get; }
    public string DisplayName { get; }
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

    public event PropertyChangedEventHandler? PropertyChanged;
}
