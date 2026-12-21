using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace DeskDrawer.Services;

/// The font Windows uses for icon titles on the desktop (SPI_GETICONTITLELOGFONT), in WPF units.
public sealed class IconLabelFont
{
    private const double DefaultSizeDip = 12;
    private FontFamily? _fontFamily;

    private IconLabelFont(string familyName, double sizeDip, int weight, bool italic)
    {
        FamilyName = familyName;
        SizeDip = sizeDip;
        WeightNumber = Math.Clamp(weight, 1, 999);
        Italic = italic;
    }

    public string FamilyName { get; }

    public double SizeDip { get; }

    public int WeightNumber { get; }

    public bool Italic { get; }

    public FontFamily FontFamily => _fontFamily ??= new FontFamily(FamilyName);

    public FontWeight Weight => FontWeight.FromOpenTypeWeight(WeightNumber);

    public FontStyle Style => Italic ? FontStyles.Italic : FontStyles.Normal;

    public static IconLabelFont SystemIconTitle()
    {
        try
        {
            var lf = new Native.LOGFONT { lfFaceName = "" };
            if (Native.SystemParametersInfo(Native.SPI_GETICONTITLELOGFONT, 0, ref lf, 0) && !string.IsNullOrEmpty(lf.lfFaceName))
            {
                // SPI 返回的字号按系统 DPI 缩放，换算回 WPF 的 DIP（96 DPI）字号
                var systemDpi = Math.Max(96u, Native.GetDpiForSystem());
                var sizeDip = lf.lfHeight != 0 ? Math.Abs(lf.lfHeight) * 96.0 / systemDpi : DefaultSizeDip;
                return new IconLabelFont(lf.lfFaceName, sizeDip, lf.lfWeight > 0 ? lf.lfWeight : 400, lf.lfItalic != 0);
            }
        }
        catch
        {
            // 取不到系统图标标题字体时退回默认字体
        }
        return new IconLabelFont("Segoe UI", DefaultSizeDip, 400, false);
    }

    public double PixelHeight(double dpi) => SizeDip * dpi / 96.0;
}

/// Wraps icon labels the way the Windows desktop list view does: words stay together and break only at spaces (CJK
/// characters break anywhere), over-long words split between characters, and text past two lines ends with "..."
/// on the second line. WPF's own TextWrapping breaks at hyphens and other punctuation, which puts line breaks in
/// different places than the Windows desktop, so labels are measured with GDI using the icon title font and the lines
/// are precomputed here.
public sealed class IconLabelLayout : IDisposable
{
    private const int MaxLines = 2;
    private const string Ellipsis = "...";

    private IntPtr _dc;
    private IntPtr _font;
    private IntPtr _previousFont;
    private readonly int _width;

    public IconLabelLayout(double widthDip, double dpi, IconLabelFont font)
    {
        _width = Math.Max(1, (int)Math.Floor(widthDip * dpi / 96.0 + 0.0001));
        var height = Math.Max(1, (int)Math.Round(font.PixelHeight(dpi)));
        var logFont = new Native.LOGFONT
        {
            lfHeight = -height,
            lfWeight = font.WeightNumber,
            lfItalic = (byte)(font.Italic ? 1 : 0),
            lfCharSet = 1,
            lfQuality = 5,
            lfFaceName = font.FamilyName,
        };
        _dc = Native.CreateCompatibleDC(IntPtr.Zero);
        _font = Native.CreateFontIndirect(ref logFont);
        if (_dc != IntPtr.Zero && _font != IntPtr.Zero)
        {
            _previousFont = Native.SelectObject(_dc, _font);
        }
        else
        {
            Dispose();
        }
    }

    private bool Ready => _dc != IntPtr.Zero && _font != IntPtr.Zero;

    public string Wrap(string text)
    {
        if (string.IsNullOrEmpty(text) || !Ready)
        {
            return text;
        }

        var lines = BreakLines(text);
        if (lines.Count == 0)
        {
            return text;
        }
        if (lines.Count <= MaxLines)
        {
            return string.Join("\n", lines);
        }
        return lines[0] + "\n" + Ellipsize(lines[1]);
    }

    private List<string> BreakLines(string text)
    {
        var lines = new List<string>();
        var current = new StringBuilder();
        var tokens = Tokenize(text);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token == " ")
            {
                if (current.Length == 0)
                {
                    continue;
                }
                if (Width(current + " ") <= _width)
                {
                    current.Append(' ');
                }
                else
                {
                    lines.Add(current.ToString().TrimEnd());
                    current.Clear();
                }
                continue;
            }
            if (Width(current + token) <= _width)
            {
                current.Append(token);
                continue;
            }
            if (current.Length > 0)
            {
                lines.Add(current.ToString().TrimEnd());
                current.Clear();
                i--;
                continue;
            }
            var rest = token;
            while (rest.Length > 0)
            {
                var take = FitLength(rest);
                current.Append(rest, 0, take);
                rest = rest.Substring(take);
                if (rest.Length > 0)
                {
                    lines.Add(current.ToString().TrimEnd());
                    current.Clear();
                }
            }
        }
        if (current.Length > 0)
        {
            lines.Add(current.ToString().TrimEnd());
        }
        return lines;
    }

    private static List<string> Tokenize(string text)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == ' ' || c == '\t')
            {
                tokens.Add(" ");
                i++;
            }
            else if (!IsSurrogatePair(text, i) && IsCjk(c))
            {
                tokens.Add(c.ToString());
                i++;
            }
            else
            {
                var start = i;
                while (i < text.Length && text[i] != ' ' && text[i] != '\t' && (IsSurrogatePair(text, i) || !IsCjk(text[i])))
                {
                    i += IsSurrogatePair(text, i) ? 2 : 1;
                }
                tokens.Add(text.Substring(start, i - start));
            }
        }
        return tokens;
    }

    private static bool IsSurrogatePair(string text, int index) =>
        index + 1 < text.Length && char.IsHighSurrogate(text[index]) && char.IsLowSurrogate(text[index + 1]);

    private static bool IsCjk(char c) =>
        (c >= 0x1100 && c <= 0x11FF) || (c >= 0x2E80 && c <= 0xA4CF) || (c >= 0xAC00 && c <= 0xD7AF)
        || (c >= 0xF900 && c <= 0xFAFF) || (c >= 0xFE30 && c <= 0xFE4F) || (c >= 0xFF00 && c <= 0xFFEF);

    private int FitLength(string text)
    {
        var best = 0;
        var i = 0;
        while (i < text.Length)
        {
            i += IsSurrogatePair(text, i) ? 2 : 1;
            if (Width(text.Substring(0, i)) <= _width)
            {
                best = i;
            }
            else
            {
                break;
            }
        }
        if (best > 0)
        {
            return best;
        }
        return IsSurrogatePair(text, 0) ? 2 : 1;
    }

    private string Ellipsize(string line)
    {
        for (var length = line.Length; length > 0; length--)
        {
            if (char.IsHighSurrogate(line[length - 1]))
            {
                continue;
            }
            var candidate = line.Substring(0, length).TrimEnd() + Ellipsis;
            if (Width(candidate) <= _width)
            {
                return candidate;
            }
        }
        return Ellipsis;
    }

    private int Width(string text)
    {
        if (text.Length == 0)
        {
            return 0;
        }
        return Native.GetTextExtentPoint32(_dc, text, text.Length, out var size) ? size.cx : 0;
    }

    public void Dispose()
    {
        if (_dc != IntPtr.Zero)
        {
            if (_previousFont != IntPtr.Zero)
            {
                Native.SelectObject(_dc, _previousFont);
                _previousFont = IntPtr.Zero;
            }
            Native.DeleteDC(_dc);
            _dc = IntPtr.Zero;
        }
        if (_font != IntPtr.Zero)
        {
            Native.DeleteObject(_font);
            _font = IntPtr.Zero;
        }
    }
}
