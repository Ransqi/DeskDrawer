// 纯检查：通过反射调用已构建的 DeskDrawer.dll 里的 IconLabelLayout，不启动任何窗口。
// 用 GDI DrawText 的总行数当基准，核对 Windows 风格的折行位置、两行截断和省略号。
// 用法：dotnet run --file tools/labelcheck.cs
#pragma warning disable IL2026, IL2072, IL2075, IL3050
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
var fontType = asm.GetType("DeskDrawer.Services.IconLabelFont")!;
var layoutType = asm.GetType("DeskDrawer.Services.IconLabelLayout")!;
var font = fontType.GetMethod("SystemIconTitle", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, null)!;
var family = (string)fontType.GetProperty("FamilyName")!.GetValue(font)!;
var sizeDip = (double)fontType.GetProperty("SizeDip")!.GetValue(font)!;
var weight = (int)fontType.GetProperty("WeightNumber")!.GetValue(font)!;
var italic = (bool)fontType.GetProperty("Italic")!.GetValue(font)!;
var layoutCtor = layoutType.GetConstructor(new[] { typeof(double), typeof(double), fontType })!;
var wrapMethod = layoutType.GetMethod("Wrap")!;
var breakMethod = layoutType.GetMethod("BreakLines", BindingFlags.NonPublic | BindingFlags.Instance)!;

var fail = 0;
void Check(bool cond, string msg)
{
    if (cond) { Console.WriteLine("PASS  " + msg); }
    else { fail++; Console.WriteLine("FAIL  " + msg); }
}

// ---- GDI 基准：同一字体、同一像素宽度下 DrawText 折出的总行数 ----
var oracleDc = Gdi.CreateCompatibleDC(IntPtr.Zero);
Gdi.LOGFONT MakeFont(double dpi) => new()
{
    lfHeight = -(int)Math.Round(sizeDip * dpi / 96.0),
    lfWeight = weight,
    lfItalic = (byte)(italic ? 1 : 0),
    lfCharSet = 1,
    lfQuality = 5,
    lfFaceName = family,
};
int GdiLines(double dpi, string text, int widthPx)
{
    var lf = MakeFont(dpi);
    var hfont = Gdi.CreateFontIndirectW(ref lf);
    var old = Gdi.SelectObject(oracleDc, hfont);
    var h = Gdi.LineHeight(oracleDc, "Ag");
    var rect = new Gdi.RECT { Left = 0, Top = 0, Right = widthPx, Bottom = 0 };
    Gdi.DrawTextW(oracleDc, text, text.Length, ref rect, 0x10 | 0x800 | 0x400 | 0x2000);
    Gdi.SelectObject(oracleDc, old);
    Gdi.DeleteObject(hfont);
    return (rect.Bottom - rect.Top + h - 1) / h;
}

var names = new List<string>
{
    "Microsoft Edge.lnk",
    "clash-verge.exe",
    "This is a very long file name.txt",
    "新建 文本文档.txt",
    "2024年财务报告（最终版）.xlsx",
    "my_file_name_very_long.txt",
    "abcdefghijklmnopqrstuvwxyz.txt",
    "中文English混合文件名测试.docx",
    "setup-x64-v1.2.3.exe",
    "Microsoft Visual Studio 2022.lnk",
    "IntelliJ IDEA Community Edition.lnk",
    "Docker Desktop",
    "Google Chrome.lnk",
    "a b c d e f g h i j k l m n o p q r s t u v w x y z.txt",
    "【重要】会议纪要_2024-12-21_最终版.docx",
};

Console.WriteLine($"字体: {family} {sizeDip} DIP / 权重 {weight}");
var widths = new (double Dip, double Dpi)[] { (68, 96), (68, 120), (52, 120), (116, 96), (276, 96) };
foreach (var (widthDip, dpi) in widths)
{
    using var layout = (IDisposable)layoutCtor.Invoke(new object[] { widthDip, dpi, font });
    var widthPx = (int)Math.Floor(widthDip * dpi / 96.0 + 0.0001);
    var bad = new List<string>();
    foreach (var name in names)
    {
        var lines = ((List<string>)breakMethod.Invoke(layout, new object[] { name })!).ToList();
        var expected = GdiLines(dpi, name, widthPx);
        if (lines.Count != expected)
        {
            bad.Add($"'{name}' 折成 {lines.Count} 行 [{string.Join(" | ", lines)}]，GDI 基准 {expected} 行");
        }
        var formatted = ((string)wrapMethod.Invoke(layout, new object[] { name })!).Split('\n');
        if (lines.Count <= 2)
        {
            if (string.Join("\n", formatted) != string.Join("\n", lines))
            {
                bad.Add($"'{name}' 两行以内不应改动换行: [{string.Join(" | ", formatted)}]");
            }
        }
        else
        {
            if (formatted.Length != 2 || !formatted[1].EndsWith("..."))
            {
                bad.Add($"'{name}' 超过两行应在第二行末尾加省略号: [{string.Join(" | ", formatted)}]");
            }
            foreach (var line in formatted)
            {
                var w = Gdi.MeasureWidth(oracleDc, line, MakeFont(dpi));
                if (w > widthPx)
                {
                    bad.Add($"'{name}' 的输出行超出宽度 {widthPx}px: '{line}' = {w}px");
                }
            }
        }
    }
    Check(bad.Count == 0, $"宽度 {widthDip} DIP @ {dpi} DPI（{widthPx}px）：{names.Count} 个文件名的折行与 GDI 基准一致");
    foreach (var b in bad) Console.WriteLine("      " + b);
}

// ---- 典型位置断言 ----
using (var layout = (IDisposable)layoutCtor.Invoke(new object[] { 68.0, 120.0, font }))
{
    string[] Wrapped(string s) => ((string)wrapMethod.Invoke(layout, new object[] { s })!).Split('\n');

    var edge = Wrapped("Microsoft Edge.lnk");
    Check(edge.SequenceEqual(new[] { "Microsoft", "Edge.lnk" }), "Microsoft Edge.lnk 在空格处换行，而不是把 Edge 拆开");

    var hyphen = Wrapped("clash-verge.exe");
    Check(hyphen[0] != "clash-" && hyphen[0].StartsWith("clash-verge"), "clash-verge.exe 不在连字符处断行（Windows 把连字符当单词的一部分）");

    var longWord = Wrapped("abcdefghijklmnopqrstuvwxyz.txt");
    Check(longWord.Length == 2 && longWord[1].EndsWith("...") && longWord[0].All(char.IsLetter), "无空格长单词按字符边界折行，超过两行加省略号");

    var cjk = Wrapped("新建 文本文档.txt");
    Check(cjk.SequenceEqual(new[] { "新建 文本文", "档.txt" }), "中文文件名在字符间换行，空格优先");

    var truncated = Wrapped("This is a very long file name.txt");
    Check(truncated.Length == 2 && truncated[0] == "This is a" && truncated[1] == "very long...", "This is a very long file name.txt 两行截断结果符合 Windows 桌面");

    Check(Wrapped("短名称").Length == 1, "短文件名保持一行");
}

Gdi.DeleteDC(oracleDc);
Console.WriteLine(fail == 0 ? "\n全部通过" : $"\n失败项: {fail}");
return fail == 0 ? 0 : 1;

static class Gdi
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct LOGFONT
    {
        public int lfHeight, lfWidth, lfEscapement, lfOrientation, lfWeight;
        public byte lfItalic, lfUnderline, lfStrikeOut, lfCharSet, lfOutPrecision, lfClipPrecision, lfQuality, lfPitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string lfFaceName;
    }

    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hdc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, EntryPoint = "CreateFontIndirectW")] public static extern IntPtr CreateFontIndirectW(ref LOGFONT lf);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] public static extern bool GetTextExtentPoint32(IntPtr hdc, string s, int c, out SIZE size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int DrawTextW(IntPtr hdc, string text, int count, ref RECT rect, uint format);

    public static int LineHeight(IntPtr hdc, string s)
    {
        GetTextExtentPoint32(hdc, s, s.Length, out var size);
        return size.cy;
    }

    public static int MeasureWidth(IntPtr hdc, string text, LOGFONT lf)
    {
        var hfont = CreateFontIndirectW(ref lf);
        var old = SelectObject(hdc, hfont);
        GetTextExtentPoint32(hdc, text, text.Length, out var size);
        SelectObject(hdc, old);
        DeleteObject(hfont);
        return size.cx;
    }
}
