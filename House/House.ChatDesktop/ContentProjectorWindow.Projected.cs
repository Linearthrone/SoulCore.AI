using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using House.ChatDesktop.Views;

namespace House.ChatDesktop;

/// <summary>
/// Reading screens live in this window from construction. Moving a laid-out
/// control tree onto a second TopLevel makes Avalonia 11 call
/// InvalidateArrange on the wrong LayoutManager and takes Presence down.
/// </summary>
public partial class ContentProjectorWindow
{
    private MainWindow? _owner;
    private bool _allowClose;

    internal void AttachOwner(MainWindow owner) => _owner = owner;

    internal void HideProjected()
    {
        HideProjectedScreens();
        RestoreIfMinimized();
        if (IsVisible)
            Hide();
    }

    internal void RestoreIfMinimized()
    {
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
    }

    internal void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    internal void HideProjectedScreens()
    {
        JournalScreen.IsVisible = false;
        ActivitiesScreen.IsVisible = false;
        ResearchScreen.IsVisible = false;
        ProjectScreen.IsVisible = false;
        BondScreen.IsVisible = false;
        TasksScreen.IsVisible = false;
        WorkItemFormScreen.IsVisible = false;
        CalendarScreen.IsVisible = false;
    }

    private MainWindow PresenceOwner =>
        _owner ?? throw new InvalidOperationException("Content projector is missing its Presence owner.");

    private void Back_Click(object? sender, RoutedEventArgs e) => PresenceOwner.Back_Click(sender, e);

    private void IdentityPendingConfirm_Click(object? sender, RoutedEventArgs e) =>
        PresenceOwner.IdentityPendingConfirm_Click(sender, e);

    private void IdentityPendingDismiss_Click(object? sender, RoutedEventArgs e) =>
        PresenceOwner.IdentityPendingDismiss_Click(sender, e);

    private void WorkCreateNew_Click(object? sender, RoutedEventArgs e) =>
        PresenceOwner.WorkCreateNew_Click(sender, e);

    private void WorkRefresh_Click(object? sender, RoutedEventArgs e) =>
        PresenceOwner.WorkRefresh_Click(sender, e);

    private void WorkDelete_Click(object? sender, RoutedEventArgs e) =>
        PresenceOwner.WorkDelete_Click(sender, e);

    private void BandTaskAdd_Click(object? sender, RoutedEventArgs e) =>
        PresenceOwner.BandTaskAdd_Click(sender, e);

    private void BandTaskSuspend_Click(object? sender, RoutedEventArgs e) =>
        PresenceOwner.BandTaskSuspend_Click(sender, e);

    private void BandTaskRelease_Click(object? sender, RoutedEventArgs e) =>
        PresenceOwner.BandTaskRelease_Click(sender, e);

    private void BandTaskDelete_Click(object? sender, RoutedEventArgs e) =>
        PresenceOwner.BandTaskDelete_Click(sender, e);

    private void WorkKindToggle_Changed(object? sender, RoutedEventArgs e) =>
        PresenceOwner.WorkKindToggle_Changed(sender, e);

    private void WorkSave_Click(object? sender, RoutedEventArgs e) =>
        PresenceOwner.WorkSave_Click(sender, e);

    private void CalendarRefresh_Click(object? sender, RoutedEventArgs e) =>
        PresenceOwner.CalendarRefresh_Click(sender, e);

    private void AgendaAdd_Click(object? sender, RoutedEventArgs e) =>
        PresenceOwner.AgendaAdd_Click(sender, e);
}
