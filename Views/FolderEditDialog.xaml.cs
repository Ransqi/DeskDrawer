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
    private bool _directoryEdited;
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

    public static FolderEditDialog? ShowNew(Native.POINT reference)
    {
        var dialog = new FolderEditDialog { Title = "新建文件夹" };
        dialog.TxtName.Text = "新建文件夹";
        dialog.TxtDir.Text = Path.Combine(App.Host.Settings.DefaultRoot, "新建文件夹");
        dialog.FinishSetup();
        DialogPlacement.CenterOn(dialog, reference);
        return dialog.ShowDialog() == true ? dialog : null;
    }

    public static FolderEditDialog? ShowEdit(FolderConfig cfg, Native.POINT reference)
    {
        var dialog = new FolderEditDialog(true) { Title = "文件夹设置" };
        dialog.TxtName.Text = cfg.Name;
        dialog.TxtDir.Text = cfg.Directory;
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

    // 名称改动时，只要用户没有手动改过目录，就让目录跟着名称走
    private void Field_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready)
        {
            return;
        }
        if (ReferenceEquals(sender, TxtDir))
        {
            _directoryEdited = true;
        }
        else if (!_directoryEdited)
        {
            TxtDir.Text = Path.Combine(App.Host.Settings.DefaultRoot, FolderName.Length == 0 ? "新建文件夹" : FolderName);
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
            Hint.Text = "目录不存在，确定后会自动创建。";
        }
        else
        {
            Hint.Text = _editing
                ? "更改目录只改变面板显示的内容，不会移动磁盘上的文件。"
                : "将使用这个已有的目录。";
        }
    }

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
