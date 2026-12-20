using System;
using System.Collections.Generic;

namespace DeskDrawer.Services;

/// A guide line in physical pixels: Pos is the x of a vertical line or the y of a horizontal one, From..To its extent.
internal readonly record struct SnapGuide(int Pos, int From, int To);

/// The snapped rectangle and the guides to draw for it (either may be null).
internal sealed record SnapResult(Native.RECT Rect, SnapGuide? Vertical, SnapGuide? Horizontal);

/// Pure geometry for magnetic alignment between panels; all coordinates are physical pixels and no window is touched.
internal static class SnapEngine
{
    /// Distance in DIP within which a line of the moving panel snaps to a line of another panel.
    public const double ThresholdDip = 6;

    private enum Kind { Near, Far, Center }

    private readonly record struct Span(int Near, int Far)
    {
        public int Center => Near + (Far - Near) / 2;
        public int Of(Kind kind) => kind == Kind.Near ? Near : kind == Kind.Far ? Far : Center;
    }

    private readonly record struct Candidate(int Delta, int Rank, int Index, Kind Own, Kind Line);

    private static Span X(Native.RECT r) => new(r.Left, r.Right);
    private static Span Y(Native.RECT r) => new(r.Top, r.Bottom);

    /// Where the moving side must land to line up with a line of the target; the rank breaks ties (edge-to-edge first).
    private static (int Want, int Rank) Landing(Span target, Kind own, Kind line, int offset)
    {
        var value = target.Of(line);
        if (own == line) { return (value, line == Kind.Center ? 2 : 0); }
        if (own != Kind.Center && line != Kind.Center)
        {
            // 首尾相接：offset = gutter - 2*margin，为负表示两个窗口的阴影留白重合
            return (own == Kind.Near ? value + offset : value - offset, 0);
        }
        return (value, 1);
    }

    /// Nearer wins; at equal distance the lower rank wins, then the earlier target.
    private static bool Improves(int delta, int rank, Candidate? best)
    {
        if (best is not { } b) { return true; }
        return Math.Abs(delta) < Math.Abs(b.Delta) || (Math.Abs(delta) == Math.Abs(b.Delta) && rank < b.Rank);
    }

    /// Nearest landing of the moving side(s) against one target; null when nothing is within the threshold.
    private static Candidate? Best(Span moving, Span target, int index, int threshold, int offset, Kind? ownOnly)
    {
        Candidate? best = null;
        for (var own = Kind.Near; own <= Kind.Center; own++)
        {
            if (ownOnly is { } only && own != only) { continue; }
            for (var line = Kind.Near; line <= Kind.Center; line++)
            {
                var (want, rank) = Landing(target, own, line, offset);
                var delta = want - moving.Of(own);
                if (Math.Abs(delta) <= threshold && Improves(delta, rank, best)) { best = new Candidate(delta, rank, index, own, line); }
            }
        }
        return best;
    }

    /// Screen position of the guide: along the visible edges, in the middle of the gutter for end-to-end snaps,
    /// otherwise on the snapped line itself. The extent covers both panels.
    private static SnapGuide Guide(Span target, Span moving, Span targetPerp, Span movingPerp, Kind own, Kind line, int margin, int offset)
    {
        int pos;
        if (own == line && line != Kind.Center) { pos = line == Kind.Near ? target.Near + margin : target.Far - margin; }
        else if (own != Kind.Center && line != Kind.Center) { pos = line == Kind.Far ? target.Far + offset / 2 : target.Near - offset / 2; }
        else { pos = target.Of(line); }
        return new SnapGuide(pos, Math.Min(targetPerp.Near, movingPerp.Near) + margin, Math.Max(targetPerp.Far, movingPerp.Far) - margin);
    }

    /// margin = shadow border of the moving window in pixels; gutter = visible gap between panels placed end to end.
    public static SnapResult Move(Native.RECT moving, IReadOnlyList<Native.RECT> others, int threshold, int margin, int gutter)
    {
        var offset = gutter - 2 * margin;
        var r = moving;
        Candidate? bx = null, by = null;
        for (var i = 0; i < others.Count; i++)
        {
            var o = others[i];
            if (Best(X(moving), X(o), i, threshold, offset, null) is { } cx && Improves(cx.Delta, cx.Rank, bx)) { bx = cx; }
            if (Best(Y(moving), Y(o), i, threshold, offset, null) is { } cy && Improves(cy.Delta, cy.Rank, by)) { by = cy; }
        }
        if (bx is { } sx) { r.Left += sx.Delta; r.Right += sx.Delta; }
        if (by is { } sy) { r.Top += sy.Delta; r.Bottom += sy.Delta; }
        return Finish(r, others, bx, by, margin, offset);
    }

    /// edge is the grip tag ("N", "E", "SW" …); the other sides stay put. A snap below the minimum size is discarded on that axis.
    public static SnapResult Resize(Native.RECT proposed, string edge, IReadOnlyList<Native.RECT> others, int threshold, int margin, int gutter, int minWidth, int minHeight)
    {
        var offset = gutter - 2 * margin;
        var r = proposed;
        var ownX = edge.Contains('W') ? Kind.Near : edge.Contains('E') ? Kind.Far : (Kind?)null;
        var ownY = edge.Contains('N') ? Kind.Near : edge.Contains('S') ? Kind.Far : (Kind?)null;
        Candidate? bx = null, by = null;
        for (var i = 0; i < others.Count; i++)
        {
            var o = others[i];
            if (ownX is { } ox && Best(X(r), X(o), i, threshold, offset, ox) is { } cx && Improves(cx.Delta, cx.Rank, bx)) { bx = cx; }
            if (ownY is { } oy && Best(Y(r), Y(o), i, threshold, offset, oy) is { } cy && Improves(cy.Delta, cy.Rank, by)) { by = cy; }
        }
        if (bx is { } sx)
        {
            if (ownX == Kind.Near) { r.Left += sx.Delta; } else { r.Right += sx.Delta; }
            if (r.Width < minWidth) { r.Left = proposed.Left; r.Right = proposed.Right; bx = null; }
        }
        if (by is { } sy)
        {
            if (ownY == Kind.Near) { r.Top += sy.Delta; } else { r.Bottom += sy.Delta; }
            if (r.Height < minHeight) { r.Top = proposed.Top; r.Bottom = proposed.Bottom; by = null; }
        }
        return Finish(r, others, bx, by, margin, offset);
    }

    private static SnapResult Finish(Native.RECT r, IReadOnlyList<Native.RECT> others, Candidate? bx, Candidate? by, int margin, int offset)
    {
        SnapGuide? Of(Candidate? c, bool vertical)
        {
            if (c is not { } v) { return null; }
            var o = others[v.Index];
            return vertical ? Guide(X(o), X(r), Y(o), Y(r), v.Own, v.Line, margin, offset)
                            : Guide(Y(o), Y(r), X(o), X(r), v.Own, v.Line, margin, offset);
        }
        return new SnapResult(r, Of(bx, true), Of(by, false));
    }
}
