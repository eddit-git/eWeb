namespace eWeb.Core;

public enum SplitLayout
{
    /// <summary>Side by side.</summary>
    Columns,

    /// <summary>One below the other.</summary>
    Rows,

    /// <summary>Three: one beside two. Four: two rows of two.</summary>
    Grid,
}

/// <param name="Sizes">The share of each panel for columns and rows. For a grid, where the vertical and the horizontal divider stand.</param>
public sealed record SplitState(SplitLayout Layout, IReadOnlyList<Guid> Tabs, IReadOnlyList<double> Sizes);

public readonly record struct PaneArea(double X, double Y, double Width, double Height);

/// <param name="MovesSideways">Whether dragging it changes widths rather than heights.</param>
public sealed record SplitDivider(int Index, PaneArea Area, bool MovesSideways);

/// <summary>Where the panels of a split view go.</summary>
public static class SplitGeometry
{
    public const int MaxPanes = 4;
    public const double Smallest = 0.12;

    public static IReadOnlyList<double> DefaultSizes(SplitLayout layout, int count) =>
        IsGrid(layout, count) ? [0.5, 0.5] : [.. Enumerable.Repeat(1.0 / count, count)];

    /// <returns>Usable sizes, whatever was stored.</returns>
    public static IReadOnlyList<double> Normalize(SplitLayout layout, int count, IReadOnlyList<double>? sizes)
    {
        var defaults = DefaultSizes(layout, count);
        if (sizes is null || sizes.Count != defaults.Count || sizes.Any(s => !double.IsFinite(s) || s <= 0)) return defaults;
        if (IsGrid(layout, count)) return [.. sizes.Select(s => Math.Clamp(s, Smallest, 1 - Smallest))];
        var total = sizes.Sum();
        return sizes.Any(s => s / total < Smallest - 1e-9) ? defaults : [.. sizes.Select(s => s / total)];
    }

    public static (IReadOnlyList<PaneArea> Panes, IReadOnlyList<SplitDivider> Dividers) Arrange(SplitLayout layout, int count, IReadOnlyList<double> sizes, double width, double height, double gap)
    {
        if (count == 1) return ([new(0, 0, width, height)], []);
        if (IsGrid(layout, count))
        {
            var (left, top) = (Math.Max(0, (width - gap) * sizes[0]), Math.Max(0, (height - gap) * sizes[1]));
            var (right, bottom) = (Math.Max(0, width - gap - left), Math.Max(0, height - gap - top));
            var vertical = new SplitDivider(0, new(left, 0, gap, height), MovesSideways: true);
            return count == 3
                ? ([new(0, 0, left, height), new(left + gap, 0, right, top), new(left + gap, top + gap, right, bottom)], [vertical, new(1, new(left + gap, top, right, gap), false)])
                : ([new(0, 0, left, top), new(left + gap, 0, right, top), new(0, top + gap, left, bottom), new(left + gap, top + gap, right, bottom)], [vertical, new(1, new(0, top, width, gap), false)]);
        }

        var isRow = layout != SplitLayout.Rows;
        var free = Math.Max(0, (isRow ? width : height) - gap * (count - 1));
        var panes = new List<PaneArea>();
        var dividers = new List<SplitDivider>();
        var start = 0.0;
        for (var i = 0; i < count; i++)
        {
            var length = free * sizes[i];
            panes.Add(isRow ? new(start, 0, length, height) : new(0, start, width, length));
            start += length;
            if (i == count - 1) break;
            dividers.Add(new(i, isRow ? new(start, 0, gap, height) : new(0, start, width, gap), isRow));
            start += gap;
        }
        return (panes, dividers);
    }

    /// <param name="position">Where the divider should stand, as a share of the whole length.</param>
    public static IReadOnlyList<double> Move(SplitLayout layout, int count, IReadOnlyList<double> sizes, int divider, double position)
    {
        var changed = sizes.ToArray();
        if (IsGrid(layout, count)) changed[divider] = Math.Clamp(position, Smallest, 1 - Smallest);
        else
        {
            var before = sizes.Take(divider).Sum();
            var both = sizes[divider] + sizes[divider + 1];
            changed[divider] = Math.Clamp(position - before, Smallest, Math.Max(Smallest, both - Smallest));
            changed[divider + 1] = both - changed[divider];
        }
        return changed;
    }

    private static bool IsGrid(SplitLayout layout, int count) => layout == SplitLayout.Grid && count > 2;
}
