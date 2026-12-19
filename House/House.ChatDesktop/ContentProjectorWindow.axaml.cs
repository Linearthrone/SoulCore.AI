using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace House.ChatDesktop;

/// <summary>
/// Landscape glass slab for journal, research, projects, tasks, and the other reading screens.
/// Same shell, rim, and colors as Presence — sized for lists beside a reading pane.
/// </summary>
public partial class ContentProjectorWindow : Window
{
    public event EventHandler? Dismissed;

    public Grid ScreenHost => Host;

    public ContentProjectorWindow()
    {
        InitializeComponent();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
                SyncMaximizeChrome();
        };
    }

    public void SetScreenTitle(string title)
    {
        var text = string.IsNullOrWhiteSpace(title) ? "House Victoria" : title.Trim();
        ScreenTitleText.Text = text;
        Title = $"{text} — House Victoria";
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            RestoreIfMinimized();
            Hide();
            Dismissed?.Invoke(this, EventArgs.Empty);
            return;
        }

        Dismissed?.Invoke(this, EventArgs.Empty);
        base.OnClosing(e);
    }

    private void TitleDragRegion_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (WindowState == WindowState.Maximized)
            return;
        BeginMoveDrag(e);
    }

    private void TitleDragRegion_DoubleTapped(object? sender, TappedEventArgs e) => ToggleMaximize();

    private void Minimize_Click(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void Maximize_Click(object? sender, RoutedEventArgs e) => ToggleMaximize();

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void SyncMaximizeChrome()
    {
        if (MaximizeButton is null)
            return;
        MaximizeButton.Content = WindowState == WindowState.Maximized ? "❐" : "□";
        ToolTip.SetTip(MaximizeButton, WindowState == WindowState.Maximized ? "Restore" : "Maximize");
        var enabled = WindowState != WindowState.Maximized;
        foreach (var grip in new Border?[]
                 {
                     ResizeWest, ResizeEast, ResizeNorth, ResizeSouth,
                     ResizeNorthWest, ResizeNorthEast, ResizeSouthWest, ResizeSouthEast
                 })
        {
            if (grip is null)
                continue;
            grip.IsHitTestVisible = enabled;
            grip.IsVisible = enabled;
        }
    }

    private void ResizeEdge_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (WindowState == WindowState.Maximized)
            return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        if (sender is not Control { Tag: string tag })
            return;

        var edge = tag switch
        {
            "West" => WindowEdge.West,
            "East" => WindowEdge.East,
            "North" => WindowEdge.North,
            "South" => WindowEdge.South,
            "NorthWest" => WindowEdge.NorthWest,
            "NorthEast" => WindowEdge.NorthEast,
            "SouthWest" => WindowEdge.SouthWest,
            "SouthEast" => WindowEdge.SouthEast,
            _ => (WindowEdge?)null
        };
        if (edge is null)
            return;

        BeginResizeDrag(edge.Value, e);
    }
}
