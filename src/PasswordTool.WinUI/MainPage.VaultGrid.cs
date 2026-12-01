using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using PasswordTool.Presentation;
using Windows.System;

namespace PasswordTool_WinUI;

public sealed partial class MainPage
{
    private const double CredentialScrollBarSpace = 16;
    private const double CredentialSortIconSize = 12;
    private static readonly (CredentialColumn Column, VaultSortOrder Ascending, VaultSortOrder Descending)[] SortableCredentialColumns =
    [
        (CredentialColumn.Title, VaultSortOrder.TitleAscending, VaultSortOrder.TitleDescending),
        (CredentialColumn.Username, VaultSortOrder.UsernameAscending, VaultSortOrder.UsernameDescending),
        (CredentialColumn.Notes, VaultSortOrder.NotesAscending, VaultSortOrder.NotesDescending),
        (CredentialColumn.Updated, VaultSortOrder.UpdatedOldest, VaultSortOrder.UpdatedNewest)
    ];
    private bool updatingGroupChipState;
    private double[]? credentialWidths;
    private CredentialColumn? resizingColumn;
    private double resizeStartWidth;
    private double resizePointerWidth;

    private void VaultHeaderLayout_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var stacked = e.NewSize.Width < 640;
        Grid.SetRow(VaultLockCard, stacked ? 1 : 0);
        Grid.SetColumn(VaultLockCard, stacked ? 0 : 1);
        Grid.SetRow(VaultLockShadowReceiver, stacked ? 1 : 0);
        Grid.SetColumn(VaultLockShadowReceiver, stacked ? 0 : 1);
        VaultLockCard.Margin = stacked ? new Thickness(0, 8, 0, 0) : new Thickness(0);
        VaultLockCard.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
    }

    private void VaultLockCard_Loaded(object sender, RoutedEventArgs e)
    {
        if (!VaultLockShadow.Receivers.Contains(VaultLockShadowReceiver))
            VaultLockShadow.Receivers.Add(VaultLockShadowReceiver);
    }

    private void ClearVaultFilters_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.Vault.ClearFilters();
        VaultSearchInput.Focus(FocusState.Programmatic);
    }

    private void UpdateGroupChips()
    {
        if (GroupChipsRepeater is null) return;
        UpdateGroupChip(AllGroupChip);
        for (var index = 0; index < ViewModel.Vault.Groups.Count; index++)
            if (GroupChipsRepeater.TryGetElement(index) is ToggleButton chip) UpdateGroupChip(chip);
    }

    private void UpdateGroupChip(ToggleButton chip)
    {
        if (chip.Tag is not VaultItemGroup group) return;
        var selected = Equals(group, ViewModel.Vault.SelectedGroup);
        if (chip.IsChecked != selected)
        {
            updatingGroupChipState = true;
            try { chip.IsChecked = selected; }
            finally { updatingGroupChipState = false; }
        }
        chip.FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
        AutomationProperties.SetItemStatus(chip, selected ? "Selected" : "Not selected");

        if (chip.Content is Grid { Children: var children } && children[0] is Ellipse marker)
        {
            var color = appearance.IsHighContrast ? null : GroupColor(group);
            marker.Visibility = BoolToVisibility(color is not null);
            if (color is not null) marker.Fill = GroupBrush(color);
        }
    }

    private void GroupChipsRepeater_ElementPrepared(ItemsRepeater sender, ItemsRepeaterElementPreparedEventArgs args)
    {
        if (args.Element is ToggleButton chip) UpdateGroupChip(chip);
    }

    private void GroupChip_Loaded(object sender, RoutedEventArgs e) => UpdateGroupChip((ToggleButton)sender);

    private void GroupChip_Checked(object sender, RoutedEventArgs e)
    {
        if (!updatingGroupChipState && sender is ToggleButton { Tag: VaultItemGroup group })
            ViewModel.Vault.SelectGroup(group);
    }

    private void GroupChip_Unchecked(object sender, RoutedEventArgs e)
    {
        if (!updatingGroupChipState && sender is ToggleButton { Tag: VaultItemGroup group } chip &&
            Equals(group, ViewModel.Vault.SelectedGroup))
            UpdateGroupChip(chip);
    }

    private void GroupChip_GotFocus(object sender, RoutedEventArgs e)
    {
        ((ToggleButton)sender).StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    private void GroupChip_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: VaultItemGroup group }) return;
        var index = group.IsAll ? 0 : ViewModel.Vault.Groups.IndexOf(group) + 1;
        var next = e.Key switch
        {
            VirtualKey.Home => 0,
            VirtualKey.End => ViewModel.Vault.Groups.Count,
            VirtualKey.Left => index - 1,
            VirtualKey.Right => index + 1,
            _ => -1
        };
        if (next < 0 || next > ViewModel.Vault.Groups.Count) return;

        e.Handled = true;
        ViewModel.Vault.SelectGroup(next == 0 ? ViewModel.Vault.AllGroup : ViewModel.Vault.Groups[next - 1]);
        var target = next == 0 ? AllGroupChip : (ToggleButton)GroupChipsRepeater.GetOrCreateElement(next - 1);
        target.Focus(FocusState.Keyboard);
    }

    private void BringActiveGroupIntoView()
    {
        if (VaultPage.Visibility != Visibility.Visible) return;
        var index = ViewModel.Vault.Groups.IndexOf(ViewModel.Vault.SelectedGroup);
        var element = index < 0 ? AllGroupChip : GroupChipsRepeater.GetOrCreateElement(index);
        element.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }

    private void GroupChipsScroller_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateGroupChipOverflow();
    private void GroupChipsScroller_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e) => UpdateGroupChipOverflow();

    private void UpdateGroupChipOverflow()
    {
        if (NextGroupChip is null) return;
        // Measure the available strip before reserving space for the overflow buttons.
        var available = GroupChipsScroller.ActualWidth + PreviousGroupChip.ActualWidth + NextGroupChip.ActualWidth;
        var show = GroupChipContents.ActualWidth > available + 1;
        PreviousGroupChip.Visibility = NextGroupChip.Visibility = BoolToVisibility(show);
        PreviousGroupChip.IsEnabled = GroupChipsScroller.HorizontalOffset > 1;
        NextGroupChip.IsEnabled = GroupChipsScroller.HorizontalOffset < GroupChipsScroller.ScrollableWidth - 1;
    }

    private void PreviousGroupChip_Click(object sender, RoutedEventArgs e) => ScrollGroupChips(-1);
    private void NextGroupChip_Click(object sender, RoutedEventArgs e) => ScrollGroupChips(1);

    private void ScrollGroupChips(int direction)
    {
        var target = GroupChipsScroller.HorizontalOffset + direction * Math.Max(120, GroupChipsScroller.ViewportWidth * 0.75);
        GroupChipsScroller.ChangeView(Math.Clamp(target, 0, GroupChipsScroller.ScrollableWidth), null, null);
    }

    private void CredentialGrid_Loaded(object sender, RoutedEventArgs e) => UpdateCredentialLayout();
    private void CredentialTableScroller_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateCredentialLayout();

    private void VaultRow_Loaded(object sender, RoutedEventArgs e)
    {
        var row = (Grid)sender;
        ApplyVaultIconHover(row);
        ApplyCredentialLayout(row);
    }

    private void CredentialList_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not VaultItemListItem item) return;
        AutomationProperties.SetAutomationId(args.ItemContainer, ItemAutomationId("CredentialRow", item.Id));
        AutomationProperties.SetName(args.ItemContainer, item.Title);
        if (args.ItemContainer.ContentTemplateRoot is Grid row) ApplyCredentialLayout(row);
    }

    private void UpdateCredentialLayout()
    {
        if (CredentialList is null) return;
        var settings = appearance.Settings.Grid;
        if (resizingColumn is { } column)
            settings = settings.WithWidth(column, resizePointerWidth);

        var viewport = CredentialTableScroller.ViewportWidth;
        if (viewport <= 0) viewport = CredentialTableScroller.ActualWidth;
        credentialWidths = CredentialColumns.Calculate(Math.Max(0, viewport - CredentialScrollBarSpace), settings);
        CredentialTable.MinWidth = CredentialColumns.LayoutWidth(credentialWidths) + CredentialScrollBarSpace;

        ApplyCredentialLayout(CredentialHeader);
        if (CredentialList.ItemsPanelRoot is Panel panel)
        {
            foreach (var container in panel.Children)
                if (container is ListViewItem { ContentTemplateRoot: Grid row }) ApplyCredentialLayout(row);
        }
    }

    private void ApplyCredentialLayout(Grid grid)
    {
        if (credentialWidths is not { } widths) return;
        var isHeader = grid == CredentialHeader;
        var (headerPadding, rowPadding) = CredentialColumns.GetSpacing(appearance.Settings.Grid.Density);
        var verticalPadding = isHeader ? headerPadding : rowPadding;
        grid.Padding = new Thickness(CredentialColumns.HorizontalPadding, verticalPadding,
            CredentialColumns.HorizontalPadding, verticalPadding);

        // Each visible column after Actions owns its preceding gap. Hidden columns have a zero-width slot.
        for (var index = 0; index < widths.Length; index++)
        {
            var gap = index == 0 || widths[index] == 0 ? 0 : CredentialColumns.ColumnGap;
            grid.ColumnDefinitions[index].Width = new GridLength(widths[index] + gap);
        }

        foreach (var element in grid.Children.OfType<FrameworkElement>())
        {
            if (Grid.GetColumnSpan(element) > 1)
            {
                element.Margin = new Thickness(-CredentialColumns.HorizontalPadding, 0, -CredentialColumns.HorizontalPadding, -verticalPadding);
                continue;
            }

            var index = Grid.GetColumn(element);
            var visible = widths[index] > 0;
            element.Visibility = BoolToVisibility(visible);
            var gap = index == 0 ? 0 : CredentialColumns.ColumnGap;
            if (element is Thumb)
                AutomationProperties.SetItemStatus(element, visible ? $"{widths[index]:0} DIP" : string.Empty);
            else if (element is Border)
                element.Margin = new Thickness(0);
            else
                element.Margin = new Thickness(gap, 0, 0, 0);
        }
    }

    private void CredentialResize_DragStarted(object sender, DragStartedEventArgs e)
    {
        if (credentialWidths is null || !TryGetCredentialColumn(sender, out var column)) return;
        resizingColumn = column;
        resizeStartWidth = resizePointerWidth = credentialWidths[(int)column];
        ((Thumb)sender).Focus(FocusState.Pointer);
    }

    private void CredentialResize_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (resizingColumn is null) return;
        resizePointerWidth += e.HorizontalChange;
        UpdateCredentialLayout();
    }

    private void CredentialResize_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (resizingColumn is not { } column) return;
        resizingColumn = null;
        var width = CredentialColumns.ClampWidth(column, resizePointerWidth);
        if (e.Canceled || Math.Abs(width - resizeStartWidth) < 0.5)
            UpdateCredentialLayout();
        else
            SaveAppearance(appearance.Settings with { Grid = appearance.Settings.Grid.WithWidth(column, width) });
    }

    private void CredentialResize_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && sender is Thumb { IsDragging: true } thumb)
        {
            e.Handled = true;
            thumb.CancelDrag();
            return;
        }

        if (e.Key is not (VirtualKey.Left or VirtualKey.Right) || resizingColumn is not null ||
            credentialWidths is null || !TryGetCredentialColumn(sender, out var column)) return;

        e.Handled = true;
        var width = credentialWidths[(int)column] + (e.Key == VirtualKey.Left ? -8 : 8);
        SaveAppearance(appearance.Settings with { Grid = appearance.Settings.Grid.WithWidth(column, width) });
    }

    private static bool TryGetCredentialColumn(object sender, out CredentialColumn column) =>
        Enum.TryParse((sender as FrameworkElement)?.Tag as string, out column);

    private void CredentialColumnsFlyout_Opening(object sender, object args)
    {
        var flyout = (MenuFlyout)sender;
        flyout.Items.Clear();
        foreach (var column in CredentialColumns.All.Where(CredentialColumns.CanHide))
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = column == CredentialColumn.TwoFactor ? "2FA" : column.ToString(),
                IsChecked = appearance.Settings.Grid.IsVisible(column)
            };
            AutomationProperties.SetAutomationId(item, $"ColumnVisibility{column}");
            item.RegisterPropertyChangedCallback(ToggleMenuFlyoutItem.IsCheckedProperty, (_, _) => SaveAppearance(appearance.Settings with
            {
                Grid = appearance.Settings.Grid.WithVisibility(column, item.IsChecked)
            }));
            flyout.Items.Add(item);
        }
    }

    private void CredentialDensityInput_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingAppearanceInputs || CredentialDensityInput.SelectedIndex < 0) return;
        SaveAppearance(appearance.Settings with
        {
            Grid = appearance.Settings.Grid with { Density = (CredentialDensity)CredentialDensityInput.SelectedIndex }
        });
    }

    private void CredentialSortHeader_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetCredentialColumn(sender, out var column)) return;
        var sort = SortableCredentialColumns.First(entry => entry.Column == column);
        var current = ViewModel.Vault.SelectedSortOrder.Value;
        var value = current == sort.Ascending || (column == CredentialColumn.Updated && current != sort.Descending)
            ? sort.Descending : sort.Ascending;

        ViewModel.Vault.SelectedSortOrder = ViewModel.Vault.SortOrders.First(option => option.Value == value);
    }

    private void UpdateCredentialSortHeaders()
    {
        if (CredentialHeader is null) return;
        var current = ViewModel.Vault.SelectedSortOrder.Value;
        foreach (var button in CredentialHeader.Children.OfType<Button>())
        {
            if (!TryGetCredentialColumn(button, out var column)) continue;
            var sort = SortableCredentialColumns.First(entry => entry.Column == column);
            bool? descending = current == sort.Ascending ? false : current == sort.Descending ? true : null;
            var status = descending switch { false => "Sorted ascending", true => "Sorted descending", _ => "Not sorted" };

            if (button.Content is string label)
            {
                var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
                var labelBorder = new Border
                {
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Child = new TextBlock { Text = label }
                };
                content.Children.Add(labelBorder);
                content.Children.Add(new PathIcon
                {
                    Width = CredentialSortIconSize, Height = CredentialSortIconSize,
                    VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7
                });
                button.PointerEntered += (_, _) => labelBorder.BorderBrush = button.Foreground;
                button.PointerExited += (_, _) => labelBorder.BorderBrush = null;
                button.Content = content;
            }

            var icon = (PathIcon)((StackPanel)button.Content).Children[1];
            icon.Data = CreateCredentialSortIcon(descending);
            AutomationProperties.SetItemStatus(button, status);
            AutomationProperties.SetHelpText(button, status);
        }
    }

    private static PathGeometry CreateCredentialSortIcon(bool? descending)
    {
        var geometry = new PathGeometry();
        if (descending is null)
        {
            for (var index = 0; index < 3; index++) AddBar(0, 3 + index * 4, 8);
            AddPolygon((12, 0), (16, 4), (15, 5), (13, 3), (13, 13),
                (15, 11), (16, 12), (12, 16), (8, 12), (9, 11),
                (11, 13), (11, 3), (9, 5), (8, 4));
        }
        else
        {
            for (var index = 0; index < 4; index++) AddBar(8, 1 + index * 4, 8 - index);
            (double X, double Y)[] arrow =
            [
                (3, 0), (7, 4), (6, 5), (4, 3), (4, 16),
                (2, 16), (2, 3), (1, 4), (0, 3)
            ];
            if (descending == true)
            {
                for (var index = 0; index < arrow.Length; index++)
                    arrow[index].Y = 16 - arrow[index].Y;
            }
            AddPolygon(arrow);
        }
        return geometry;

        void AddBar(double x, double y, double length) =>
            AddPolygon((x, y), (x + length, y), (x + length, y + 2), (x, y + 2));

        void AddPolygon(params (double X, double Y)[] points)
        {
            const double scale = CredentialSortIconSize / 16;
            var figure = new PathFigure { StartPoint = new(points[0].X * scale, points[0].Y * scale), IsClosed = true };
            foreach (var (x, y) in points.Skip(1))
                figure.Segments.Add(new LineSegment { Point = new(x * scale, y * scale) });
            geometry.Figures.Add(figure);
        }
    }

    private VaultItemListItem? FocusedCredential()
    {
        if (FocusManager.GetFocusedElement(XamlRoot) is not ListViewItem container) return null;
        return CredentialList.ItemFromContainer(container) as VaultItemListItem;
    }

    private void CredentialList_GotFocus(object sender, RoutedEventArgs e)
    {
        if (FocusedCredential() is { } item) CredentialList.SelectedItem = item;
    }

    private async void VaultItems_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && FocusedCredential() is { } item)
        {
            e.Handled = true;
            await OpenEditorAsync(item.Id);
        }
        else if (e.Key is VirtualKey.Up or VirtualKey.Down && ReferenceEquals(FocusManager.GetFocusedElement(XamlRoot), CredentialList)
            && CredentialList.Items.Count > 0)
        {
            e.Handled = true;
            var index = e.Key == VirtualKey.Down ? 0 : CredentialList.Items.Count - 1;
            FocusCredential((VaultItemListItem)CredentialList.Items[index]);
        }
    }

    private async void CredentialCopy_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (ViewModel.CurrentRoute != AppRoute.Vault || !ViewModel.IsUnlocked || FocusedCredential() is not { } item) return;
        var password = sender.Key == VirtualKey.P;
        if (password ? !item.HasPassword : string.IsNullOrEmpty(item.Username)) return;

        args.Handled = true;
        if (password) await ViewModel.CopyPasswordAsync(item.Id);
        else await ViewModel.CopyUsernameAsync(item.Id);
    }

    private void RestoreCredentialFocus()
    {
        if (ViewModel.CurrentRoute != AppRoute.Vault || !ViewModel.IsUnlocked) return;
        if (ViewModel.Vault.SelectedItem is { } item) FocusCredential(item);
        else VaultSearchInput.Focus(FocusState.Keyboard);
    }

    private void FocusCredential(VaultItemListItem item)
    {
        CredentialList.ScrollIntoView(item);
        CredentialList.UpdateLayout();
        if (CredentialList.ContainerFromItem(item) is ListViewItem container) container.Focus(FocusState.Keyboard);
    }
}

