// 图标提取链路探针（issue #5/#9 排查）：反射调用已构建 DeskDrawer.dll 的 IconService.Load，
// 同时逐步打印 IShellItemImageFactory 各环节 HRESULT。用法：dotnet run --file tools/iconprobe.cs
#:property BuiltInComInteropSupport=true
#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishTrimmed=false
#pragma warning disable IL2026, IL2072, IL2075, IL3050
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

string? dll = null;
for (var dir = new DirectoryInfo(Environment.CurrentDirectory); dir != null; dir = dir.Parent)
{
    var candidate = Path.Combine(dir.FullName, "bin", "Debug", "net10.0-windows", "DeskDrawer.dll");
    if (File.Exists(candidate))
    {
        dll = candidate;
        break;
    }
}
if (dll == null)
{
    Console.WriteLine("FAIL  找不到已构建的 DeskDrawer.dll（先执行 dotnet build DeskDrawer.csproj -c Debug）");
    return 1;
}

var asm = Assembly.LoadFrom(dll);
var nativeType = asm.GetType("DeskDrawer.Services.Native")!;
var iconServiceType = asm.GetType("DeskDrawer.Services.IconService")!;
var factoryIid = (Guid)nativeType.GetField("IID_IShellItemImageFactory")!.GetValue(null)!;
var sizeType = nativeType.GetNestedType("SIZE")!;
var createItem = nativeType.GetMethod("SHCreateItemFromParsingName")!;
var getImage = nativeType.GetNestedType("IShellItemImageFactory")!.GetMethod("GetImage")!;
var loadMethod = iconServiceType.GetMethod("Load", BindingFlags.NonPublic | BindingFlags.Static)!;
var bigggerSizeOk = (uint)nativeType.GetField("SIIGBF_BIGGERSIZEOK")!.GetValue(null)!;
var iconOnly = (uint)nativeType.GetField("SIIGBF_ICONONLY")!.GetValue(null)!;

// ---- 造测试样本 ----
var root = Path.Combine(Path.GetTempPath(), "iconprobe-" + DateTime.Now.Ticks);
Directory.CreateDirectory(root);
var plain = Path.Combine(root, "plain-folder");
Directory.CreateDirectory(plain);
var custom = Path.Combine(root, "custom-folder");
Directory.CreateDirectory(custom);
File.WriteAllText(Path.Combine(custom, "desktop.ini"),
    "[.ShellClassInfo]\r\nIconResource=%SystemRoot%\\System32\\ddores.dll,3\r\n");
File.SetAttributes(custom, FileAttributes.ReadOnly | FileAttributes.System);
var customAbs = Path.Combine(root, "custom-abs-folder");
Directory.CreateDirectory(customAbs);
File.WriteAllText(Path.Combine(customAbs, "desktop.ini"),
    "[.ShellClassInfo]\r\nIconResource=C:\\Windows\\System32\\shell32.dll,21\r\n");
File.SetAttributes(customAbs, FileAttributes.ReadOnly | FileAttributes.System);
var customIcon = Path.Combine(root, "custom-icon-folder");
Directory.CreateDirectory(customIcon);
File.WriteAllText(Path.Combine(customIcon, "desktop.ini"),
    "[.ShellClassInfo]\r\nIconResource=%SystemRoot%\\System32\\ddores.dll,3\r\n");
File.SetAttributes(customIcon, FileAttributes.ReadOnly | FileAttributes.System);
var lnkPath = Path.Combine(root, "notepad.lnk");
{
    // 用应用自己的 ShellService.CreateShortcut 造 .lnk（IShellLinkW 实现，不走 WScript.Shell）
    var shellServiceType = asm.GetType("DeskDrawer.Services.ShellService")!;
    shellServiceType.GetMethod("CreateShortcut")!
        .Invoke(null, new object?[] { Path.Combine(Environment.SystemDirectory, "notepad.exe"), root });
}
var downloads = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "\\Downloads";

object Size(int cx, int cy)
{
    var s = Activator.CreateInstance(sizeType)!;
    sizeType.GetField("cx")!.SetValue(s, cx);
    sizeType.GetField("cy")!.SetValue(s, cy);
    return s;
}

// 任意 flags 组合的 GetImage 指纹（不带 WPF，直接读 HBITMAP 像素做 SHA）
string? ProbeFlags(string path, uint flags, int size)
{
    try
    {
        var args = new object[] { path, IntPtr.Zero, factoryIid, null };
        var hr1 = (int)createItem.Invoke(null, args)!;
        var factory = args[3];
        if (hr1 != 0 || factory == null)
        {
            return $"factory hr=0x{hr1:X8}";
        }
        var gargs = new object[] { Size(size, size), flags, IntPtr.Zero };
        var hr2 = (int)getImage.Invoke(factory, gargs)!;
        var hbmp = (IntPtr)gargs[2];
        if (hr2 != 0 || hbmp == IntPtr.Zero)
        {
            return $"GetImage hr=0x{hr2:X8}";
        }
        var dimsArgs = new object[] { hbmp, 0, 0 };
        var ok = (bool)nativeType.GetMethod("GetBitmapDimensions")!.Invoke(null, dimsArgs)!;
        if (!ok)
        {
            nativeType.GetMethod("DeleteObject")!.Invoke(null, new object[] { hbmp });
            return "no-dims";
        }
        int w = (int)dimsArgs[1]!, h = (int)dimsArgs[2]!;
        var pixels = (byte[]?)nativeType.GetMethod("GetBitmapPixels32")!
            .Invoke(null, new object[] { hbmp, w, h });
        nativeType.GetMethod("DeleteObject")!.Invoke(null, new object[] { hbmp });
        if (pixels == null)
        {
            return "no-pixels";
        }
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels))[..16];
        return $"{w}x{h} px#{hash}";
    }
    catch (Exception ex)
    {
        return "异常: " + (ex.InnerException?.Message ?? ex.Message);
    }
}

// 直接跑 item factory 链路，逐步报告 HRESULT（与 IconService.TryLoadViaItemFactory 相同参数）
void ProbeFactory(string path)
{
    try
    {
        var args = new object[] { path, IntPtr.Zero, factoryIid, null };
        var hr1 = (int)createItem.Invoke(null, args)!;
        var factory = args[3];
        if (hr1 != 0 || factory == null)
        {
            Console.WriteLine($"    factory 创建失败 hr=0x{hr1:X8}");
            return;
        }
        var gargs = new object[] { Size(48, 48), iconOnly | bigggerSizeOk, IntPtr.Zero };
        var hr2 = (int)getImage.Invoke(factory, gargs)!;
        var hbmp = (IntPtr)gargs[2];
        if (hr2 != 0 || hbmp == IntPtr.Zero)
        {
            Console.WriteLine($"    GetImage 失败 hr=0x{hr2:X8}");
            return;
        }
        var dimsArgs = new object[] { hbmp, 0, 0 };
        var ok = (bool)nativeType.GetMethod("GetBitmapDimensions")!.Invoke(null, dimsArgs)!;
        Console.WriteLine(ok
            ? $"    GetImage OK {dimsArgs[1]}x{dimsArgs[2]}"
            : "    GetImage OK 但读不到尺寸");
        nativeType.GetMethod("DeleteObject")!.Invoke(null, new object[] { hbmp });
    }
    catch (Exception ex)
    {
        Console.WriteLine("    factory 探针异常: " + ex.InnerException?.Message ?? ex.Message);
    }
}

// 调 IconService.Load，返回像素内容指纹（null 或 宽x高+哈希）
string? ProbeLoad(string path)
{
    try
    {
        var result = loadMethod.Invoke(null, new object[] { path, 48 });
        if (result == null)
        {
            return "null（回退 SHGetFileInfo 也失败）";
        }
        var bsType = result.GetType();
        var w = (int)bsType.GetProperty("PixelWidth")!.GetValue(result)!;
        var h = (int)bsType.GetProperty("PixelHeight")!.GetValue(result)!;
        var pixels = new byte[w * 4 * h];
        bsType.GetMethod("CopyPixels", new[] { typeof(Array), typeof(int), typeof(int) })!
            .Invoke(result, new object[] { pixels, w * 4, 0 });
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels))[..16];
        return $"{w}x{h} px#{hash}";
    }
    catch (Exception ex)
    {
        return "Load 异常: " + (ex.InnerException?.Message ?? ex.Message);
    }
}

var fixtures = new (string Name, string Path, bool IsPlain)[]
{
    ("普通空文件夹", plain, true),
    ("desktop.ini自定义图标文件夹(env)", custom, false),
    ("desktop.ini自定义图标文件夹(abs)", customAbs, false),
    ("desktop.ini自定义图标文件夹(ddores)", customIcon, false),
    ("notepad.lnk", lnkPath, false),
    ("Downloads(系统文件夹)", downloads, false),
};

var fail = 0;
string? customFingerprint = null;
string? plainFingerprint = null;
foreach (var (name, path, isPlain) in fixtures)
{
    if (path == null || !Directory.Exists(path) && !File.Exists(path))
    {
        Console.WriteLine($"SKIP  {name}（样本不存在）");
        continue;
    }
    Console.WriteLine($"== {name}: {path}");
    Console.WriteLine("  [IShellItemImageFactory 链路]");
    ProbeFactory(path);
    Console.WriteLine("  [IconService.Load 实际结果]");
    var fp = ProbeLoad(path);
    Console.WriteLine($"    {fp}");
    if (fp!.StartsWith("null") || fp.StartsWith("Load 异常"))
    {
        fail++;
    }
    if (isPlain)
    {
        plainFingerprint = fp;
    }
    else if (name.Contains("desktop.ini"))
    {
        if (fp == plainFingerprint)
        {
            Console.WriteLine($"    >>> 与默认文件夹图标相同（desktop.ini 未被解析）");
        }
    }
}

// #5 关键实验：真实抽屉路径，ICONONLY vs 不带 ICONONLY（Explorer 48px 内容预览缩略图）
var probeDir = "D:\\桌面文件夹目录\\常用\\游戏";
var iconOnlyFp = ProbeFlags(probeDir, iconOnly | bigggerSizeOk, 48);
var thumbFp = ProbeFlags(probeDir, bigggerSizeOk, 48);
var appFp = ProbeLoad(probeDir);
Console.WriteLine($"== 真实文件夹 {probeDir}");
Console.WriteLine($"    ICONONLY|BIGGERSIZEOK : {iconOnlyFp}");
Console.WriteLine($"    仅 BIGGERSIZEOK       : {thumbFp}");
Console.WriteLine($"    IconService.Load 实际 : {appFp}");
if (iconOnlyFp != null && thumbFp != null && !thumbFp.Contains("hr=") && iconOnlyFp != thumbFp)
{
    Console.WriteLine("    >>> 两种 flags 结果不同——ICONONLY 抹掉了文件夹内容预览缩略图（Explorer 48px 视图显示的是后者）");
}
if (appFp != null && thumbFp != null && !thumbFp.Contains("hr="))
{
    var appHash = appFp.Contains("px#") ? appFp[(appFp.IndexOf("px#") + 3)..] : null;
    var thumbHash = thumbFp[(thumbFp.IndexOf("px#") + 3)..];
    if (appHash == thumbHash)
    {
        Console.WriteLine("PASS  IconService.Load 对文件夹返回的是与资源管理器一致的内容预览缩略图（#5 已修复）");
    }
    else
    {
        fail++;
        Console.WriteLine("FAIL  IconService.Load 对文件夹仍返回非缩略图内容（#5 未修复）");
    }
}

// desktop.ini 变体只做信息输出：图标选择不同无法用统一判据，上面逐项打印"与默认相同"提示
var _ = customFingerprint;

try { File.SetAttributes(custom, FileAttributes.Directory); } catch { }
try { File.SetAttributes(customAbs, FileAttributes.Directory); } catch { }
try { File.SetAttributes(customIcon, FileAttributes.Directory); } catch { }
try { Directory.Delete(root, true); } catch { }
Console.WriteLine(fail == 0 ? "全部通过" : $"失败项: {fail}");
return fail == 0 ? 0 : 1;
