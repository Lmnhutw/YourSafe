namespace PasswordTool.Presentation.Tests;

public sealed class CredentialColumnsTests
{
    [Theory]
    [InlineData(800)] [InlineData(CredentialColumns.MinimumTableWidth)] [InlineData(1440)] [InlineData(2400)]
    public void Columns_keep_minimums_and_allocate_all_remaining_width(double width)
    {
        var columns = CredentialColumns.Calculate(width);
        Assert.Equal(76, columns[0]); Assert.Equal(136, columns[4]); Assert.Equal(144, columns[6]);
        Assert.True(columns[1] >= 180 && columns[2] >= 200 && columns[3] >= 156 && columns[5] >= 180);
        Assert.Equal(Math.Max(width, CredentialColumns.MinimumTableWidth), columns.Sum() + 144, 6);
        Assert.Equal((columns[3] - 156) * 2, columns[1] - 180, 6);
    }

    [Fact]
    public void Hidden_columns_consume_no_width_or_gap_and_restore_their_saved_width()
    {
        var grid = new CredentialGridPreferences()
            .WithWidth(CredentialColumn.Notes, 242)
            .WithVisibility(CredentialColumn.Notes, false);
        var hidden = CredentialColumns.Calculate(800, grid);
        Assert.Equal(0, hidden[(int)CredentialColumn.Notes]);
        Assert.Equal(1016, CredentialColumns.LayoutWidth(hidden));

        var shown = CredentialColumns.Calculate(800, grid.WithVisibility(CredentialColumn.Notes, true));
        Assert.Equal(242, shown[(int)CredentialColumn.Notes]);
        Assert.Equal(262, CredentialColumns.LayoutWidth(shown) - CredentialColumns.LayoutWidth(hidden));
    }

    [Fact]
    public void Resized_columns_stay_fixed_and_required_columns_stay_visible()
    {
        var grid = new CredentialGridPreferences()
            .WithWidth(CredentialColumn.Title, 280)
            .WithVisibility(CredentialColumn.Title, false)
            .WithVisibility(CredentialColumn.Actions, false);
        var narrow = CredentialColumns.Calculate(800, grid);
        var wide = CredentialColumns.Calculate(1600, grid);
        Assert.Equal(280, narrow[(int)CredentialColumn.Title]);
        Assert.Equal(280, wide[(int)CredentialColumn.Title]);
        Assert.Equal(76, narrow[(int)CredentialColumn.Actions]);
        Assert.True(wide[(int)CredentialColumn.Notes] > narrow[(int)CredentialColumn.Notes]);
    }

    [Fact]
    public void Fixed_actions_column_ignores_a_saved_width()
    {
        var grid = new CredentialGridPreferences().WithWidth(CredentialColumn.Actions, 300);
        Assert.DoesNotContain(CredentialColumn.Actions, grid.Widths.Keys);
        var legacy = grid with { Widths = grid.Widths.Add(CredentialColumn.Actions, 300) };
        Assert.Equal(76, CredentialColumns.Calculate(1200, legacy)[(int)CredentialColumn.Actions]);
        Assert.DoesNotContain(CredentialColumn.Actions, legacy.Validated().Widths.Keys);
    }
}
