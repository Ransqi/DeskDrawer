using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DeskDrawer.Models;

namespace DeskDrawer.Views;

/// Grid placement of the icons in one panel. Every icon owns a cell and keeps it: the cell it was dragged to, or the
/// free cell it first appeared on. Icons whose cell does not fit the current width (the panel got narrower, the icons
/// got bigger, a scrollbar appeared) are shown on some free cell for the time being and return to their own cell as soon
/// as it fits again. With auto-arrange on, icons simply follow the sorted order and the saved cells are left alone.
public sealed class IconLayout
{
    private readonly FolderConfig _cfg;
    private readonly Action _save;

    /// Number of grid columns of the last layout.
    public int Columns { get; private set; } = 1;

    /// Bumped whenever the items or the saved cells change; the items panel lays out again when it sees a new value.
    public int Version { get; private set; }

    // 上一次布局实际显示出来的位置（包括被临时挪走的图标）。调整位置时的交换、找空格都按它算
    private Dictionary<string, IconCell> _shown = new();

    public IconLayout(FolderConfig cfg, Action save)
    {
        _cfg = cfg;
        _save = save;
    }

    /// Announces that the items or the settings changed and that the next layout must be recomputed.
    public void Touch() => Version++;

    /// Assigns the cell of every entry (entries in sorted order) for the given number of columns;
    /// remembers the cell of icons that have none yet.
    public void Arrange(IReadOnlyList<ItemEntry> entries, int columns)
    {
        columns = Math.Max(1, columns);
        Columns = columns;
        // 列表为空时不动已保存的格子：面板启动后的第一次 measure 发生在 RefreshItems 完成之前，
        // 若此时把空结果写回配置，手动摆放的位置会在每次启动时全部丢失
        if (entries.Count == 0)
        {
            return;
        }
        if (_cfg.AutoArrange)
        {
            var shown = new Dictionary<string, IconCell>(entries.Count);
            for (var i = 0; i < entries.Count; i++)
            {
                var cell = new IconCell { Col = i % columns, Row = i / columns };
                entries[i].Col = cell.Col;
                entries[i].Row = cell.Row;
                shown[Path.GetFileName(entries[i].FullPath)] = cell;
            }
            _shown = shown;
            return;
        }

        var saved = _cfg.IconPositions ??= new Dictionary<string, IconCell>();
        var layout = Solve(entries.Select(e => Path.GetFileName(e.FullPath)).ToList(), columns, saved);
        foreach (var entry in entries)
        {
            var cell = layout[Path.GetFileName(entry.FullPath)];
            entry.Col = cell.Col;
            entry.Row = cell.Row;
        }
        // 只把"第一次出现的图标"的格子记进配置。因列数变少被临时挪走的图标保留原来的格子：
        // 面板拖宽、图标缩小、滚动条消失之后它会回到原位
        var changed = false;
        foreach (var pair in layout)
        {
            if (!saved.ContainsKey(pair.Key))
            {
                saved[pair.Key] = pair.Value;
                changed = true;
            }
        }
        _shown = layout;
        if (changed)
        {
            _save();
        }
    }

    /// Moves icons onto the cell a drop landed on. The anchor (the icon the drag started on) takes the cell — the icon
    /// shown there moves to the anchor's old cell — and the rest of the group translates with it: every icon shifts by
    /// the same delta as the anchor, in reading order, taking the next free cell when its shifted cell is occupied.
    /// Saves the configuration.
    public void MoveTo(IReadOnlyList<string> fileNames, string? anchor, int col, int row)
    {
        var saved = _cfg.IconPositions ??= new Dictionary<string, IconCell>();
        // 锚点 = 按下的那个图标；不在拖拽集合里时退回第一个（单选拖拽两者相同）
        var anchorName = anchor != null && fileNames.Contains(anchor) ? anchor : fileNames[0];
        var hasAnchorOld = _shown.TryGetValue(anchorName, out var anchorOld);

        // 不能动的位置 = 除被拖图标和目标格原占者之外，当前显示着的所有格子
        var occupant = _shown.FirstOrDefault(kv => kv.Value.Col == col && kv.Value.Row == row && !fileNames.Contains(kv.Key));
        var taken = new HashSet<long>();
        foreach (var pair in _shown)
        {
            if (!fileNames.Contains(pair.Key) && pair.Key != occupant.Key)
            {
                taken.Add((long)pair.Value.Row * Columns + pair.Value.Col);
            }
        }

        // 锚点先落到目标格；原占位者挪去锚点刚才的格子（锚点没有旧格就退回自动分配）
        saved[anchorName] = new IconCell { Col = col, Row = row };
        taken.Add((long)row * Columns + col);
        if (occupant.Key != null)
        {
            if (hasAnchorOld)
            {
                saved[occupant.Key] = new IconCell { Col = anchorOld!.Col, Row = anchorOld.Row };
                taken.Add((long)anchorOld.Row * Columns + anchorOld.Col);
            }
            else
            {
                saved.Remove(occupant.Key);
            }
        }

        // 其余图标按锚点的位移整体平移（按旧格子的阅读顺序放，空位充足时组内相对位置不变）；
        // 平移落到已占格子或负坐标时向后找空格
        var dCol = hasAnchorOld ? col - anchorOld!.Col : 0;
        var dRow = hasAnchorOld ? row - anchorOld!.Row : 0;
        var rest = fileNames.Where(name => name != anchorName)
            .Select(name => (Name: name, HasOld: _shown.TryGetValue(name, out var old), Old: old))
            .OrderBy(t => t.HasOld ? (long)t.Old!.Row * Columns + t.Old.Col : long.MaxValue);
        foreach (var t in rest)
        {
            var next = t.HasOld
                ? new IconCell { Col = Math.Max(0, t.Old!.Col + dCol), Row = Math.Max(0, t.Old!.Row + dRow) }
                : new IconCell { Col = col, Row = row };
            while (taken.Contains((long)next.Row * Columns + next.Col))
            {
                // 这一格有人就往后找：到行尾换行
                Step(ref next);
            }
            saved[t.Name] = new IconCell { Col = next.Col, Row = next.Row };
            taken.Add((long)next.Row * Columns + next.Col);
        }
        Version++;
        _save();
    }

    private void Step(ref IconCell cell)
    {
        if (++cell.Col >= Columns)
        {
            cell.Col = 0;
            cell.Row++;
        }
    }

    /// Pure placement. Cells that are saved and still fit are kept (first come, first served); everything else goes to
    /// the first free cell in reading order — icons whose column disappeared first (in their old reading order), then new ones.
    public static Dictionary<string, IconCell> Solve(IReadOnlyList<string> names, int columns, IReadOnlyDictionary<string, IconCell> saved)
    {
        var result = new Dictionary<string, IconCell>(names.Count);
        var occupied = new HashSet<long>();
        long Key(int col, int row) => (long)row * columns + col;

        foreach (var name in names)
        {
            if (saved.TryGetValue(name, out var cell)
                && cell.Col >= 0 && cell.Col < columns && cell.Row >= 0
                && occupied.Add(Key(cell.Col, cell.Row)))
            {
                result[name] = new IconCell { Col = cell.Col, Row = cell.Row };
            }
        }

        var rest = names.Where(name => !result.ContainsKey(name))
            .Select(name => saved.TryGetValue(name, out var cell) ? (Name: name, Row: cell.Row, Col: cell.Col) : (Name: name, Row: int.MaxValue, Col: 0))
            .OrderBy(item => item.Row)
            .ThenBy(item => item.Col)
            .Select(item => item.Name)
            .ToList();
        var cursor = 0;
        for (var row = 0; cursor < rest.Count; row++)
        {
            for (var col = 0; col < columns && cursor < rest.Count; col++)
            {
                if (occupied.Add(Key(col, row)))
                {
                    result[rest[cursor++]] = new IconCell { Col = col, Row = row };
                }
            }
        }
        return result;
    }
}
