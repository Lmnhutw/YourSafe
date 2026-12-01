using System.Collections.Immutable;

namespace PasswordTool.Presentation;

public enum CredentialColumn { Actions, Title, Username, Password, TwoFactor, Notes, Updated }

public enum CredentialDensity { Compact, Standard, Comfortable }

public sealed record CredentialGridPreferences
{
    public ImmutableDictionary<CredentialColumn, double> Widths { get; init; } = ImmutableDictionary<CredentialColumn, double>.Empty;
    public ImmutableHashSet<CredentialColumn> HiddenColumns { get; init; } = ImmutableHashSet<CredentialColumn>.Empty;
    public CredentialDensity Density { get; init; } = CredentialDensity.Standard;

    public bool IsVisible(CredentialColumn column) => !CredentialColumns.CanHide(column) || !HiddenColumns.Contains(column);

    public CredentialGridPreferences WithWidth(CredentialColumn column, double width) =>
        column == CredentialColumn.Actions ? this : this with { Widths = Widths.SetItem(column, CredentialColumns.ClampWidth(column, width)) };

    public CredentialGridPreferences WithVisibility(CredentialColumn column, bool visible) => this with
    {
        HiddenColumns = visible || !CredentialColumns.CanHide(column) ? HiddenColumns.Remove(column) : HiddenColumns.Add(column)
    };

    public CredentialGridPreferences Validated() => this with
    {
        Widths = (Widths ?? ImmutableDictionary<CredentialColumn, double>.Empty)
            .Where(pair => pair.Key != CredentialColumn.Actions && Enum.IsDefined(pair.Key) && double.IsFinite(pair.Value))
            .ToImmutableDictionary(pair => pair.Key, pair => CredentialColumns.ClampWidth(pair.Key, pair.Value)),
        HiddenColumns = (HiddenColumns ?? ImmutableHashSet<CredentialColumn>.Empty)
            .Where(CredentialColumns.CanHide).ToImmutableHashSet(),
        Density = Enum.IsDefined(Density) ? Density : CredentialDensity.Standard
    };
}

public static class CredentialColumns
{
    public const double ColumnGap = 20;
    public const double HorizontalPadding = 12;
    public const double MinimumTableWidth = 1216;

    private static readonly (double DefaultWidth, double MinimumWidth, int Weight)[] Sizing =
    [
        (76, 76, 0), (180, 112, 2), (200, 104, 2), (156, 104, 1),
        (136, 106, 0), (180, 96, 2), (144, 104, 0)
    ];

    public static IReadOnlyList<CredentialColumn> All { get; } = Array.AsReadOnly(Enum.GetValues<CredentialColumn>());

    public static bool CanHide(CredentialColumn column) =>
        column is CredentialColumn.Username or CredentialColumn.Password or CredentialColumn.TwoFactor or
            CredentialColumn.Notes or CredentialColumn.Updated;

    public static double ClampWidth(CredentialColumn column, double width)
    {
        var sizing = Sizing[(int)column];
        return double.IsFinite(width) ? Math.Clamp(width, sizing.MinimumWidth, 1200) : sizing.DefaultWidth;
    }

    public static double[] Calculate(double tableWidth) => Calculate(tableWidth, new());

    public static double[] Calculate(double tableWidth, CredentialGridPreferences preferences)
    {
        var widths = new double[Sizing.Length];
        var totalWeight = 0;
        foreach (var column in All)
        {
            if (!preferences.IsVisible(column)) continue;
            var index = (int)column;
            if (column != CredentialColumn.Actions && preferences.Widths.TryGetValue(column, out var width))
                widths[index] = ClampWidth(column, width);
            else
            {
                widths[index] = Sizing[index].DefaultWidth;
                totalWeight += Sizing[index].Weight;
            }
        }

        var available = tableWidth - LayoutWidth(widths);
        if (totalWeight > 0 && available > 0)
        {
            foreach (var column in All)
            {
                var index = (int)column;
                if (widths[index] > 0 && !preferences.Widths.ContainsKey(column))
                    widths[index] += available * Sizing[index].Weight / totalWeight;
            }
        }

        return widths;
    }

    public static double LayoutWidth(double[] widths) =>
        widths.Sum() + Math.Max(0, widths.Count(width => width > 0) - 1) * ColumnGap + 2 * HorizontalPadding;

    public static (double HeaderVerticalPadding, double RowVerticalPadding) GetSpacing(CredentialDensity density) => density switch
    {
        CredentialDensity.Compact => (4, 2),
        CredentialDensity.Comfortable => (12, 10),
        _ => (8, 6)
    };
}
