using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using House.ChatDesktop.Services;

namespace House.ChatDesktop;

/// <summary>PROP-22.4/22.7 — one in-glass screen at a time, plus the Victoria drawer and portrait card.</summary>
public partial class MainWindow
{
    private enum Screen
    {
        Chat,
        Journal,
        Activities,
        Research,
        Project,
        Bond,
        Tasks,
        WorkForm,
        Calendar,
        Settings,
        Advanced,
        Log
    }

    /// <summary>Row shown in the portrait card's resting-trait list.</summary>
    internal sealed record PortraitTraitRow(string Name, double Weight, string Percent);

    private readonly SoulCoreInferenceProfilesClient _inferenceProfiles = new();
    private Screen _screen = Screen.Chat;
    private ContentProjectorWindow? _projector;
    private int _projectorGuard;
    private IdentitySettingsSnapshot? _lastIdentity;
    private ActivityLogRow? _lastActivityRow;
    private bool _portraitBusy;

    private Control ScreenRoot(Screen screen) =>
        screen switch
        {
            Screen.Chat => ChatScreen,
            Screen.Journal => JournalScreen,
            Screen.Activities => ActivitiesScreen,
            Screen.Research => ResearchScreen,
            Screen.Project => ProjectScreen,
            Screen.Bond => BondScreen,
            Screen.Tasks => TasksScreen,
            Screen.WorkForm => WorkItemFormScreen,
            Screen.Calendar => CalendarScreen,
            Screen.Settings => SettingsScreen,
            Screen.Advanced => AdvancedSettingsScreen,
            Screen.Log => LogScreen,
            _ => throw new ArgumentOutOfRangeException(nameof(screen), screen, null)
        };

    private static bool IsProjected(Screen screen) => screen switch
    {
        Screen.Journal or Screen.Activities or Screen.Research or Screen.Project
            or Screen.Bond or Screen.Tasks or Screen.WorkForm or Screen.Calendar => true,
        Screen.Chat or Screen.Settings or Screen.Advanced or Screen.Log => false,
        _ => throw new ArgumentOutOfRangeException(nameof(screen), screen, null)
    };

    private static string TitleFor(Screen screen) => screen switch
    {
        Screen.Journal => "Her journal",
        Screen.Activities => "Activities",
        Screen.Research => "Research",
        Screen.Project => "Project books",
        Screen.Bond => "Bond",
        Screen.Tasks => "Tasks",
        Screen.WorkForm => "New",
        Screen.Calendar => "Calendar",
        Screen.Chat => "Chat",
        Screen.Settings => "Settings",
        Screen.Advanced => "Advanced",
        Screen.Log => "Log",
        _ => throw new ArgumentOutOfRangeException(nameof(screen), screen, null)
    };

    private void ShowScreen(Screen screen)
    {
        CloseVictoriaDrawer();
        ClosePortraitCard();

        if (IsProjected(screen))
        {
            SetSlabVisibility(Screen.Chat);
            _screen = screen;
            MountProjected(screen);
        }
        else
        {
            CloseContentProjector();
            SetSlabVisibility(screen);
            _screen = screen;
        }

        ActivateScreen(screen);
    }

    private void SetSlabVisibility(Screen slabScreen)
    {
        foreach (var s in Enum.GetValues<Screen>())
        {
            var root = ScreenRoot(s);
            if (IsProjected(s))
            {
                root.IsVisible = false;
                continue;
            }

            root.IsVisible = s == slabScreen;
        }
    }

    private void ActivateScreen(Screen screen)
    {
        switch (screen)
        {
            case Screen.Chat:
                ScrollTranscriptToEnd();
                break;
            case Screen.Journal:
                _ = JournalPane.ReloadAsync();
                break;
            case Screen.Activities:
                _ = ActivitiesPane.ReloadAsync();
                break;
            case Screen.Research:
                _ = ResearchPane.ReloadAsync();
                break;
            case Screen.Project:
                _ = ProjectPane.ReloadAsync();
                break;
            case Screen.Bond:
                MarkBondLedgerSeen();
                UpdateIdentityDetail();
                break;
            case Screen.Tasks:
                _ = RefreshOperatorWorkAsync();
                _ = RefreshBandTasksAsync();
                break;
            case Screen.WorkForm:
                break;
            case Screen.Calendar:
                _ = RefreshAgendaAsync();
                break;
            case Screen.Settings:
                RefreshSettingsScreen();
                break;
            case Screen.Advanced:
                RefreshAdvancedScreen();
                break;
            case Screen.Log:
                RefreshLogScreen();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(screen), screen, null);
        }
    }

    private void MountProjected(Screen screen)
    {
        var win = EnsureProjector();
        foreach (var projected in Enum.GetValues<Screen>())
        {
            if (!IsProjected(projected))
                continue;
            ScreenRoot(projected).IsVisible = projected == screen;
        }

        win.SetScreenTitle(TitleFor(screen));
        win.RestoreIfMinimized();
        if (!win.IsVisible)
        {
            PlaceProjector(win);
            win.Show();
            PlaceProjector(win);
        }

        win.Activate();
    }

    private ContentProjectorWindow EnsureProjector()
    {
        if (_projector is { } existing)
            return existing;

        if (_glassShuttingDown)
            throw new InvalidOperationException("Content projector is already closed.");

        var win = new ContentProjectorWindow();
        win.AttachOwner(this);
        win.Dismissed += OnProjectorDismissed;
        win.Closed += (_, _) =>
        {
            if (ReferenceEquals(_projector, win))
                _projector = null;
        };
        _projector = win;
        PresenceStartupLog.Write("Content projector created");
        return win;
    }

    private void OnProjectorDismissed(object? sender, EventArgs e)
    {
        _projector?.HideProjectedScreens();
        if (_projectorGuard > 0 || !IsProjected(_screen))
            return;

        SetSlabVisibility(Screen.Chat);
        _screen = Screen.Chat;
        ScrollTranscriptToEnd();
    }

    private void CloseContentProjector()
    {
        if (_projector is not { } win)
            return;

        _projectorGuard++;
        try
        {
            win.HideProjected();
        }
        finally
        {
            _projectorGuard--;
        }
    }

    private void PlaceProjector(Window win)
    {
        var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
        var scaling = PresenceSlabFit.ResolveScaling(
            RenderScaling > 0 ? RenderScaling : DesktopScaling,
            screen?.Scaling ?? 0);
        var area = screen?.WorkingArea ?? new PixelRect(0, 0, 1920, 1080);
        // Reject NaN / below-min / Win32 default HWND DIPs. Arrange fits the work area.
        var (widthDip, heightDip) = PresenceSlabFit.NormalizeProjectorDipSize(
            win.Width, win.Height, win.MinWidth, win.MinHeight, area, scaling);
        win.Width = widthDip;
        win.Height = heightDip;

        var widthPx = Math.Max(1, (int)Math.Round(widthDip * scaling));
        var heightPx = Math.Max(1, (int)Math.Round(heightDip * scaling));
        var ownerWidthPx = Math.Max(1, (int)Math.Round(Bounds.Width * scaling));
        var ownerHeightPx = Math.Max(1, (int)Math.Round(Bounds.Height * scaling));
        var minWidthPx = Math.Max(1, (int)Math.Round(win.MinWidth * scaling));
        var plan = ContentProjectorPlacement.Arrange(
            Position, ownerWidthPx, ownerHeightPx, widthPx, heightPx, area, minWidthPx);

        win.Width = Math.Max(win.MinWidth, plan.ProjectorWidthPx / scaling);
        win.Height = Math.Max(win.MinHeight, plan.ProjectorHeightPx / scaling);
        win.Position = plan.ProjectorPosition;
        if (plan.SlabPosition is { } slab)
            Position = slab;

        PresenceStartupLog.Write(
            $"PlaceProjector size {win.Width:0.#}x{win.Height:0.#} px={plan.ProjectorWidthPx}x{plan.ProjectorHeightPx} " +
            $"at {plan.ProjectorPosition.X},{plan.ProjectorPosition.Y} scaling={scaling:0.###} " +
            $"work={area.Width}x{area.Height}");
    }

    private static Screen ParseScreenTag(string? tag) =>
        tag?.Trim().ToLowerInvariant() switch
        {
            "journal" => Screen.Journal,
            "activities" => Screen.Activities,
            "research" => Screen.Research,
            "projects" => Screen.Project,
            "bond" => Screen.Bond,
            "tasks" => Screen.Tasks,
            "calendar" => Screen.Calendar,
            "settings" => Screen.Settings,
            "advanced" => Screen.Advanced,
            _ => Screen.Chat
        };

    internal void Back_Click(object? sender, RoutedEventArgs e) =>
        ShowScreen(ParseScreenTag((sender as Control)?.Tag as string));

    private void Settings_Click(object? sender, RoutedEventArgs e) =>
        ShowScreen(_screen == Screen.Settings ? Screen.Chat : Screen.Settings);

    private void DisposeScreens()
    {
        // Dispose the panes that were constructed with Presence. Creating a
        // replacement projector here would dispose fresh clients and leak the originals.
        if (_projector is { } win)
        {
            try { win.JournalPane.Dispose(); } catch { /* ignore */ }
            try { win.ActivitiesPane.Dispose(); } catch { /* ignore */ }
            try { win.ResearchPane.Dispose(); } catch { /* ignore */ }
            try { win.ProjectPane.Dispose(); } catch { /* ignore */ }
            try { win.ForceClose(); } catch { /* ignore */ }
        }

        _inferenceProfiles.Dispose();
        _systemLog.Dispose();
    }

    // ── Victoria drawer ──────────────────────────────────────────────────────────────────────────

    private void Victoria_Click(object? sender, RoutedEventArgs e)
    {
        if (VictoriaDrawer.IsVisible)
        {
            CloseVictoriaDrawer();
            return;
        }

        ClosePortraitCard();
        VictoriaDrawer.IsVisible = true;
        VictoriaDrawerScrim.IsVisible = true;
        RefreshActivityBand();
        RefreshHonestyBand();
        _ = RefreshLastActivityAsync();
        MarkBondLedgerSeen();
        _ = RefreshIdentityThenMarkBondSeenAsync();
    }

    /// <summary>TASK-20261220-235 — opening V records the current ledger id as seen.</summary>
    private async Task RefreshIdentityThenMarkBondSeenAsync()
    {
        await RefreshIdentityDetailAsync().ConfigureAwait(true);
        MarkBondLedgerSeen();
    }

    private void MarkBondLedgerSeen()
    {
        var latest = BondStatusLight.LatestLedgerId(_lastIdentity);
        if (latest > _uiSettings.LastSeenGrowthLedgerId)
        {
            _uiSettings.LastSeenGrowthLedgerId = latest;
            try { _uiSettings.Save(); }
            catch { /* Local prefs must never block Presence. */ }
        }

        ApplyBondStatusLight();
    }

    private void ApplyBondStatusLight()
    {
        if (BondLight is null)
            return;

        var kind = BondStatusLight.Resolve(_lastIdentity, _uiSettings.LastSeenGrowthLedgerId);
        var tip = BondStatusLight.TooltipFor(kind);
        BondLight.Classes.Set("bond-pulse", kind == BondLightKind.Pulse);

        switch (kind)
        {
            case BondLightKind.Off:
                BondLight.IsVisible = false;
                BondLight.Opacity = 1;
                ToolTip.SetTip(BondLight, null);
                break;
            case BondLightKind.Steady:
                BondLight.IsVisible = true;
                BondLight.Opacity = 1;
                BondLight.Fill = Res("AccentBrush");
                ToolTip.SetTip(BondLight, tip);
                break;
            case BondLightKind.Pulse:
                BondLight.IsVisible = true;
                BondLight.Fill = Res("WarnBrush");
                ToolTip.SetTip(BondLight, tip);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }
    }

    private void CloseVictoriaDrawer()
    {
        if (VictoriaDrawer is null)
            return;
        VictoriaDrawer.IsVisible = false;
        VictoriaDrawerScrim.IsVisible = false;
        if (EmotionCorrectPanel is not null)
            EmotionCorrectPanel.IsVisible = false;
    }

    private void VictoriaDrawerScrim_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        CloseVictoriaDrawer();
        e.Handled = true;
    }

    private void DrawerNav_Click(object? sender, RoutedEventArgs e) =>
        ShowScreen(ParseScreenTag((sender as Control)?.Tag as string));

    private async Task RefreshLastActivityAsync()
    {
        var fetch = await _activities.ListAsync(limit: 5).ConfigureAwait(true);
        _lastActivityRow = fetch.Activities.OrderByDescending(r => r.EntryNo).FirstOrDefault();

        if (_lastActivityRow is { } row)
        {
            LastActivityText.Text =
                $"{row.DateTimeText} · {row.ActivityText} · {row.SubjectText} — {row.DescText}";
            OpenJournalLink.IsVisible = row.JournalEntryId is not null;
        }
        else
        {
            LastActivityText.Text = string.IsNullOrWhiteSpace(fetch.Problem)
                ? "Nothing recorded yet."
                : fetch.Problem;
            OpenJournalLink.IsVisible = false;
        }
    }

    private async void OpenJournalLink_Click(object? sender, RoutedEventArgs e)
    {
        var row = _lastActivityRow;
        ShowScreen(Screen.Journal);
        if (row?.JournalEntryId is { } entryId)
            await JournalPane.OpenEntryAsync(row.JournalBookId, entryId).ConfigureAwait(true);
    }

    // ── Portrait card ────────────────────────────────────────────────────────────────────────────

    private async void Portrait_Click(object? sender, RoutedEventArgs e)
    {
        CloseVictoriaDrawer();
        PortraitCard.IsVisible = true;
        PortraitScrim.IsVisible = true;
        if (_lastIdentity is { } identity)
            ApplyPortraitIdentity(identity);
        else
            _ = RefreshIdentityDetailAsync();

        await LoadPortraitModelsAsync().ConfigureAwait(true);
    }

    private void ClosePortraitCard()
    {
        if (PortraitCard is null)
            return;
        PortraitCard.IsVisible = false;
        PortraitScrim.IsVisible = false;
    }

    private void PortraitClose_Click(object? sender, RoutedEventArgs e) => ClosePortraitCard();

    private void PortraitScrim_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ClosePortraitCard();
        e.Handled = true;
    }

    private async Task LoadPortraitModelsAsync()
    {
        PortraitModelStatusText.Text = "Loading models…";
        var fetch = await _inferenceProfiles.GetAsync().ConfigureAwait(true);
        PortraitModelCombo.ItemsSource = fetch.Profiles;

        var activeModel = fetch.Active?.Model;
        var match = string.IsNullOrWhiteSpace(activeModel)
            ? null
            : fetch.Profiles.FirstOrDefault(p =>
                string.Equals(p.Model, activeModel, StringComparison.OrdinalIgnoreCase));
        PortraitModelCombo.SelectedItem = match;

        PortraitApplyButton.IsEnabled = fetch.Profiles.Count > 0;
        PortraitModelStatusText.Text = !string.IsNullOrWhiteSpace(fetch.Problem)
            ? fetch.Problem
            : fetch.Active is { } a
                ? $"Active: {(string.IsNullOrWhiteSpace(a.Model) ? "none" : a.Model)}{(a.Cloud ? " · cloud" : "")}"
                : "";
    }

    private async void PortraitApply_Click(object? sender, RoutedEventArgs e)
    {
        if (_portraitBusy || PortraitModelCombo.SelectedItem is not InferenceProfile profile)
        {
            if (PortraitModelCombo.SelectedItem is null)
                PortraitModelStatusText.Text = "Pick a model first.";
            return;
        }

        _portraitBusy = true;
        PortraitApplyButton.IsEnabled = false;
        PortraitModelStatusText.Text = $"Applying {profile.Model}…";
        try
        {
            var result = await _inferenceProfiles.ApplyAsync(profile.Model, profile.Cloud).ConfigureAwait(true);
            if (result.Ok)
            {
                var active = result.Active?.Model ?? profile.Model;
                PortraitModelStatusText.Text = $"Applied · {active}";
                _performanceLog.Add($"Chat model → {active}");
                await ProbeHealthAsync().ConfigureAwait(true);
            }
            else
            {
                PortraitModelStatusText.Text = result.Problem ?? "Apply failed.";
                _performanceLog.Add($"Chat model apply failed: {result.Problem}");
            }
        }
        finally
        {
            _portraitBusy = false;
            PortraitApplyButton.IsEnabled = true;
        }
    }

    /// <summary>Called whenever Identity data refreshes: name, charter synopsis, resting traits.</summary>
    private void ApplyPortraitIdentity(IdentitySettingsSnapshot identity)
    {
        if (PortraitNameText is null)
            return;

        if (!string.IsNullOrWhiteSpace(identity.DisplayName))
            PortraitNameText.Text = identity.DisplayName.Trim();

        if (!identity.Reachable)
        {
            PortraitSynopsisText.Text = identity.Detail ?? "Host unreachable — charter unavailable.";
            PortraitTraitList.ItemsSource = Array.Empty<PortraitTraitRow>();
            PortraitTraitsEmptyText.Text = "";
            PortraitTraitsEmptyText.IsVisible = false;
            return;
        }

        var anchors = identity.IdentityAnchors.Count > 0 ? identity.IdentityAnchors : identity.Anchors;
        var pick = anchors.FirstOrDefault(a =>
                       string.Equals(a.Kind, "identity", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(a.Kind, "self", StringComparison.OrdinalIgnoreCase))
                   ?? anchors.OrderByDescending(a => a.Priority).FirstOrDefault();
        PortraitSynopsisText.Text = pick is null
            ? "No charter anchors on this Host yet."
            : Truncate(string.IsNullOrWhiteSpace(pick.Body) ? pick.Title : pick.Body, 360);

        var rows = identity.RestingTraits
            .Select(t => new PortraitTraitRow(
                string.IsNullOrWhiteSpace(t.Name) ? t.Id : t.Name.Trim(),
                Math.Clamp(t.Weight, 0, 1) * 100.0,
                (Math.Clamp(t.Weight, 0, 1) * 100.0).ToString("0", CultureInfo.InvariantCulture) + "%"))
            .ToList();
        PortraitTraitList.ItemsSource = rows;
        PortraitTraitsEmptyText.IsVisible = rows.Count == 0;
        PortraitTraitsEmptyText.Text = rows.Count == 0 ? "No resting traits reported." : "";
    }

    private static string Truncate(string text, int max)
    {
        var t = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return t.Length <= max ? t : t[..(max - 1)] + "…";
    }
}
