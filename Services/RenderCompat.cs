using System;
using System.Windows.Interop;
using System.Windows.Media;

namespace DeskDrawer.Services;

/// 检测软渲染环境（无 GPU / 远程桌面，WPF 渲染档位为 0）。
/// AllowsTransparency 的分层窗口在软渲染下由 CPU 逐帧重绘整窗再送 DWM，会明显闪烁；
/// 此时 FolderWindow 改走普通不透明窗口路径（直角、无阴影），鼠标穿透由原生子类过程
/// 保住 WS_EX_LAYERED 实现（见 FolderWindow.InstallStyleGuard）。
internal static class RenderCompat
{
    /// 设置环境变量 DESKDRAWER_FORCE_COMPAT=1 可在正常机器上强制走兼容路径，便于验证
    public static bool SoftwareRendering { get; } =
        Environment.GetEnvironmentVariable("DESKDRAWER_FORCE_COMPAT") == "1"
        || (RenderCapability.Tier >> 16) == 0;
}
