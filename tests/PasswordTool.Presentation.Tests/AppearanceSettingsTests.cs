using PasswordTool_WinUI;

namespace PasswordTool.Presentation.Tests;

public sealed class AppearanceSettingsTests
{
    [Fact]
    public void Rgb_input_is_normalized_and_rejects_short_alpha_or_whitespace_colors()
    {
        Assert.Equal("#12ABEF", AppearanceSettings.NormalizeRgb("  #12abef  "));
        foreach (var invalid in new[] { null, "", "red", "#123", "#FF123456", "# FFFFF", "#12 456", "#12GG56" })
            Assert.Throws<ArgumentException>(() => AppearanceSettings.NormalizeRgb(invalid));
    }

    [Fact]
    public void Preferences_round_trip_separately_and_invalid_save_preserves_previous_file()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PasswordTool.AppearanceTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "appearance.json");
        try
        {
            var expected = new AppearanceSettings { Theme = AppearanceTheme.Dark, AllTabName = " All accounts ", AllTabColor = "#12abef" };
            expected.Save(path);
            var normalized = expected with { AllTabName = "All accounts", AllTabColor = "#12ABEF" };
            Assert.Equal(normalized, AppearanceSettings.Load(path));
            Assert.Contains("\"Dark\"", File.ReadAllText(path));
            Assert.DoesNotContain("AccentMode", File.ReadAllText(path));
            Assert.DoesNotContain("CustomAccent", File.ReadAllText(path));
            Assert.Throws<ArgumentException>(() => (expected with { AllTabColor = "# FFFFF" }).Save(path));
            Assert.Throws<ArgumentException>(() => (expected with { AllTabName = new string('a', 101) }).Save(path));
            Assert.Equal(normalized, AppearanceSettings.Load(path));
            Assert.Single(Directory.GetFiles(directory));
            (expected with { AllTabName = string.Empty, AllTabColor = string.Empty }).Save(path);
            Assert.Null(AppearanceSettings.Load(path).AllTabName);
            Assert.Null(AppearanceSettings.Load(path).AllTabColor);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void Missing_corrupt_or_unsupported_preferences_fall_back_to_system_theme_and_blue()
    {
        var directory = Path.Combine(Path.GetTempPath(), "PasswordTool.AppearanceTests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "appearance.json");
        try
        {
            Assert.Equal(new AppearanceSettings(), AppearanceSettings.Load(path));
            Directory.CreateDirectory(directory);
            foreach (var invalid in new[] { "{", "null", "{\"Theme\":\"Neon\"}", "{\"Theme\":99}", "{\"AllTabColor\":\"# FFFFF\"}", "{\"AllTabName\":\"" + new string('a', 101) + "\"}" })
            {
                File.WriteAllText(path, invalid);
                Assert.Equal(new AppearanceSettings(), AppearanceSettings.Load(path));
            }
            File.WriteAllText(path, "{\"Theme\":\"Dark\",\"AccentMode\":\"Custom\",\"CustomAccent\":\"#FF0000\"}");
            Assert.Equal(new AppearanceSettings { Theme = AppearanceTheme.Dark }, AppearanceSettings.Load(path));
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"Grid\":{\"Density\":\"Unknown\"}")]
    [InlineData(",\"Grid\":false")]
    public void Old_or_invalid_grid_preferences_keep_the_saved_theme(string gridJson)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "{\"Theme\":\"Dark\",\"IsVerticalTabs\":true" + gridJson + "}");
            var loaded = AppearanceSettings.Load(path);
            Assert.Equal(AppearanceTheme.Dark, loaded.Theme);
            Assert.Equal(CredentialDensity.Standard, loaded.Grid.Density);
            Assert.Empty(loaded.Grid.Widths);
            Assert.Empty(loaded.Grid.HiddenColumns);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Grid_preferences_round_trip_by_column_name_and_read_saved_density()
    {
        var path = Path.GetTempFileName();
        try
        {
            var grid = new CredentialGridPreferences { Density = CredentialDensity.Compact }
                .WithWidth(CredentialColumn.Title, 230)
                .WithWidth(CredentialColumn.Notes, 270)
                .WithVisibility(CredentialColumn.Notes, false);
            new AppearanceSettings { Theme = AppearanceTheme.Light, Grid = grid }.Save(path);

            var saved = File.ReadAllText(path);
            Assert.Contains("\"Title\"", saved);
            Assert.Contains("\"Notes\"", saved);
            Assert.Contains("\"Compact\"", saved);
            Assert.DoesNotContain("IsVerticalTabs", saved);
            var loaded = AppearanceSettings.Load(path);
            Assert.Equal(AppearanceTheme.Light, loaded.Theme);
            Assert.Equal(CredentialDensity.Compact, loaded.Grid.Density);
            Assert.Equal(230, loaded.Grid.Widths[CredentialColumn.Title]);
            Assert.Equal(270, loaded.Grid.Widths[CredentialColumn.Notes]);
            Assert.False(loaded.Grid.IsVisible(CredentialColumn.Notes));
            Assert.True(loaded.Grid.IsVisible(CredentialColumn.Title));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Foregrounds_and_accent_surface_colors_keep_contrast_for_bright_dark_and_midrange_colors()
    {
        Assert.Equal("#204BDB", AppearanceSettings.DefaultAccent);
        Assert.Equal("#FFFFFF", AppearanceSettings.TextColorFor(AppearanceSettings.DefaultAccent));
        Assert.Equal("#000000", AppearanceSettings.TextColorFor("#EB42D0"));
        foreach (var color in new[] { "#000000", "#FFFFFF", "#204BDB", "#EB42D0", "#FF0000", "#00FF00", "#00AA00", "#777777" })
        {
            Assert.True(AppearanceSettings.ContrastRatio(color, AppearanceSettings.TextColorFor(color)) >= 4.5);
            foreach (var dark in new[] { false, true })
            {
                var foreground = AppearanceSettings.ColorForSurface(color, dark);
                Assert.True(AppearanceSettings.ContrastRatio(foreground, dark ? "#2D2D2D" : "#EEF2F6") >= 4.5);
                var fill = AppearanceSettings.ColorForSurface(color, dark, 3);
                var text = AppearanceSettings.TextColorFor(fill);
                foreach (var amount in new[] { 0d, 0.08, 0.16 })
                    Assert.True(AppearanceSettings.ContrastRatio(text, AppearanceSettings.Blend(fill, text == "#FFFFFF" ? "#000000" : "#FFFFFF", amount)) >= 4.5);
            }
        }
    }
}
