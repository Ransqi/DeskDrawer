using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using DeskDrawer.Services;

namespace DeskDrawer.Views;

public partial class FolderWindow
{
    // 防重入：删除进行中（大目录可能耗时数秒）不允许再次弹出确认框或重复发起删除
    private bool _deletingFolder;

    /// 「删除抽屉…」菜单项处理器：先做安全护栏校验，再弹醒目确认框；用户确认后才永久删除源目录并移除抽屉。
    private async void DeleteFolder()
    {
        // 防重入：删除流程进行中不允许再次发起
        if (_deletingFolder)
        {
            return;
        }

        // ---- 安全护栏：路径异常一律拒绝，抽屉保持原样 ----
        var dir = _cfg.Directory;
        if (string.IsNullOrWhiteSpace(dir))
        {
            MessageBox.Show("该抽屉没有绑定目录，无法删除。", "删除抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(dir);
        }
        catch (Exception ex)
        {
            Log.Error("删除抽屉：目录路径无法解析: " + dir, ex);
            MessageBox.Show($"目录路径无法解析：{dir}", "删除抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        // 盘符根目录（如 C:\）绝不允许递归删除
        var root = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrEmpty(root)
            && string.Equals(fullPath.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show($"「{fullPath}」是盘符根目录，不允许删除。", "删除抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!Directory.Exists(fullPath))
        {
            MessageBox.Show($"目录不存在（可能已被删除）：{fullPath}\n\n如只想撤掉入口，请改用「从桌面移除」。",
                "删除抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _deletingFolder = true;
        // 条目数取磁盘上的真实数量（含隐藏文件）；枚举失败时退回面板当前显示的条目数
        int count;
        try
        {
            count = await Task.Run(() => Directory.EnumerateFileSystemEntries(fullPath).Count());
        }
        catch
        {
            count = _items.Count;
        }

        // ---- 醒目确认框：默认焦点落在「取消」上，防止回车误删 ----
        var message = "抽屉名称：" + _cfg.Name + Environment.NewLine
            + "源目录：" + fullPath + Environment.NewLine + Environment.NewLine
            + $"将永久删除该目录及其中的全部文件（共 {count} 项），此操作不可恢复！确定要删除吗？";
        var confirmed = MessageBox.Show(this, message, "删除抽屉",
            MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;
        if (!confirmed)
        {
            _deletingFolder = false;
            return;
        }

        // ---- 永久删除源目录（不走回收站）；大目录删除耗时长，放后台线程避免卡住 UI ----
        try
        {
            await Task.Run(() => Directory.Delete(fullPath, recursive: true));
        }
        catch (Exception ex)
        {
            Log.Error("删除抽屉目录失败: " + fullPath, ex);
            _deletingFolder = false;
            // 失败时抽屉保留不动；窗口若已关闭则不设 Owner（Owner 不能指向已关闭的窗口）
            MessageBox.Show(_closed ? (Window?)null : this,
                $"删除目录失败，抽屉已保留。\n\n目录：{fullPath}\n错误：{ex.Message}",
                "删除抽屉", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // ---- 删除成功：把抽屉从桌面移除（从配置移除、关窗、落盘并同步注册表右键菜单）。
        // RemoveFolder 幂等：目录消失触发的 watcher 刷新只会在窗口上显示“目录不存在”，
        // 不会自动移除抽屉，因此必须在这里显式调用；窗口已关时重复调用同样安全。 ----
        _deletingFolder = false;
        App.Host.RemoveFolder(_cfg);
    }
}
