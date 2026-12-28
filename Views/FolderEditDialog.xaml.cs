using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using DeskDrawer.Models;
using DeskDrawer.Services;
using Microsoft.Win32;

namespace DeskDrawer.Views;

/// Dialog for creating a folder / editing a folder's settings.
public partial class FolderEditDialog : Window
{
    private readonly bool _editing;
    private string _originalDirectory = "";
    private bool _directoryEdited;
    // 程序自己把目录框改跟着名称走时为真：这次改动不算用户手动修改
    private bool _syncingDirectory;
    private bool _ready;

    public FolderEditDialog()
    {
        InitializeComponent();
        WindowTheme.ApplyTitleBar(this);
    }

    private FolderEditDialog(bool editing)
        : this()
    {
        _editing = editing;
    }

    public string FolderName => TxtName.Text.Trim();

    public string DirectoryPath => TxtDir.Text.Trim();

    /// Shows the "new" dialog: name + storage directory. todo = the panel starts in the to-do view ("新建待办" title and default name).
    public static FolderEditDialog? ShowNew(Native.POINT reference, bool todo = false)
    {
        var name = todo ? "新建待办" : "新建文件夹";
        var dialog = new FolderEditDialog { Title = name };
        dialog.TxtName.Text = name;
        dialog.TxtDir.Text = Path.Combine(App.Host.Settings.DefaultRoot, name);
        dialog.FinishSetup();
        DialogPlacement.CenterOn(dialog, reference);
        return dialog.ShowDialog() == true ? dialog : null;
    }

    public static FolderEditDialog? ShowEdit(FolderConfig cfg, Native.POINT reference)
    {
        var dialog = new FolderEditDialog(true) { Title = "文件夹设置" };
        dialog.TxtName.Text = cfg.Name;
        dialog.TxtDir.Text = cfg.Directory;
        dialog._originalDirectory = cfg.Directory;
        dialog._directoryEdited = true;
        dialog.FinishSetup();
        DialogPlacement.CenterOn(dialog, reference);
        return dialog.ShowDialog() == true ? dialog : null;
    }

    private void FinishSetup()
    {
        _ready = true;
        Validate();
        Loaded += (_, _) =>
        {
            TxtName.SelectAll();
            TxtName.Focus();
        };
    }

    // 名称改动时，只要用户没有手动改过目录，就让目录一直跟着名称走
    private void Field_TextChanged(object sender, TextChangedEventArgs e)
    {
        // 目录框的变化来自程序自己的同步：直接返回，不能把 _directoryEdited 置真
        if (!_ready || _syncingDirectory)
        {
            return;
        }
        if (ReferenceEquals(sender, TxtDir))
        {
            _directoryEdited = true;
        }
        else if (!_directoryEdited)
        {
            _syncingDirectory = true;
            try
            {
                TxtDir.Text = Path.Combine(App.Host.Settings.DefaultRoot, FolderName.Length == 0 ? "新建文件夹" : FolderName);
            }
            catch (ArgumentException)
            {
                // 名称里暂时有非法字符，组合不出合法路径：保留上一次的目录，确定按钮本来就会被 Validate 禁用
            }
            finally
            {
                _syncingDirectory = false;
            }
        }
        Validate();
    }

    private void Validate()
    {
        var ok = FolderName.Length > 0
                 && FolderName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
                 && Path.IsPathRooted(DirectoryPath);
        OkButton.IsEnabled = ok;
        if (!ok)
        {
            Hint.Text = "名称不能为空或包含非法字符；存储目录必须是完整路径。";
        }
        else if (!Directory.Exists(DirectoryPath))
        {
            // 编辑时改了路径 = 给原目录改名（见 AppHost.ApplyFolderEdit）；新建或原目录缺失时才会真正新建目录
            Hint.Text = _editing && !SameDirectory(DirectoryPath, _originalDirectory)
                ? "确定后原存储目录将改为此路径（改名/移动），目录里的文件原样保留。"
                : "目录不存在，确定后会自动创建。";
        }
        else
        {
            Hint.Text = "将使用这个已有的目录。";
        }
    }

    private static bool SameDirectory(string a, string b) =>
        string.Equals(a?.TrimEnd('\\', '/'), b?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择存储目录" };
        if (Directory.Exists(DirectoryPath))
        {
            dialog.InitialDirectory = DirectoryPath;
        }
        if (dialog.ShowDialog(this) == true)
        {
            TxtDir.Text = dialog.FolderName;
            _directoryEdited = true;
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
