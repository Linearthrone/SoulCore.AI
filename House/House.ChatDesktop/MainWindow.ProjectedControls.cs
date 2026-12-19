using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using House.ChatDesktop.Views;

namespace House.ChatDesktop;

/// <summary>
/// Named reading-screen controls now live on <see cref="ContentProjectorWindow"/>.
/// These aliases keep the existing MainWindow code-behind pointed at those instances.
/// </summary>
public partial class MainWindow
{
    private ContentProjectorWindow Projected => EnsureProjector();

    private Border JournalScreen => Projected.JournalScreen;
    private JournalView JournalPane => Projected.JournalPane;
    private Border ActivitiesScreen => Projected.ActivitiesScreen;
    private ActivitiesView ActivitiesPane => Projected.ActivitiesPane;
    private Border ResearchScreen => Projected.ResearchScreen;
    private ResearchView ResearchPane => Projected.ResearchPane;
    private Border ProjectScreen => Projected.ProjectScreen;
    private ProjectBookView ProjectPane => Projected.ProjectPane;
    private Border BondScreen => Projected.BondScreen;
    private TextBlock IdentityBondCountersText => Projected.IdentityBondCountersText;
    private TextBlock IdentityPendingBandCrossText => Projected.IdentityPendingBandCrossText;
    private ItemsControl IdentityPendingBandCrossList => Projected.IdentityPendingBandCrossList;
    private TextBlock IdentitySoakText => Projected.IdentitySoakText;
    private TextBlock IdentityGrowthLedgerText => Projected.IdentityGrowthLedgerText;
    private TextBlock IdentityCharterKindsText => Projected.IdentityCharterKindsText;
    private TextBlock IdentityRestingTraitsText => Projected.IdentityRestingTraitsText;
    private TextBlock IdentityContextTraitsText => Projected.IdentityContextTraitsText;
    private TextBlock IdentityGrowthTraitsText => Projected.IdentityGrowthTraitsText;
    private TextBlock IdentityStatsText => Projected.IdentityStatsText;
    private TextBlock IdentityPromptMixText => Projected.IdentityPromptMixText;
    private TextBox DisplayNameBox => Projected.DisplayNameBox;
    private TextBox IdentityDetailBox => Projected.IdentityDetailBox;
    private TextBox IdentityCharterBox => Projected.IdentityCharterBox;
    private Border TasksScreen => Projected.TasksScreen;
    private TextBlock OperatorWorkStatusText => Projected.OperatorWorkStatusText;
    private ItemsControl OperatorWorkList => Projected.OperatorWorkList;
    private TextBlock BandTasksText => Projected.BandTasksText;
    private ItemsControl BandTaskList => Projected.BandTaskList;
    private Border WorkItemFormScreen => Projected.WorkItemFormScreen;
    private ToggleSwitch WorkKindProjectToggle => Projected.WorkKindProjectToggle;
    private TextBox WorkTitleBox => Projected.WorkTitleBox;
    private TextBox WorkDescriptionBox => Projected.WorkDescriptionBox;
    private TextBox WorkDetailsBox => Projected.WorkDetailsBox;
    private CalendarDatePicker WorkDeadlineDate => Projected.WorkDeadlineDate;
    private TextBox WorkDeadlineTime => Projected.WorkDeadlineTime;
    private NumericUpDown WorkPriorityBox => Projected.WorkPriorityBox;
    private CheckBox WorkNoCheckinCheck => Projected.WorkNoCheckinCheck;
    private CheckBox WorkNeedsPermsCheck => Projected.WorkNeedsPermsCheck;
    private CheckBox WorkOutsideCollabCheck => Projected.WorkOutsideCollabCheck;
    private TextBox WorkPhasesBox => Projected.WorkPhasesBox;
    private TextBox WorkDeliverablesBox => Projected.WorkDeliverablesBox;
    private TextBlock WorkFormStatusText => Projected.WorkFormStatusText;
    private Button WorkSaveButton => Projected.WorkSaveButton;
    private Border CalendarScreen => Projected.CalendarScreen;
    private TextBlock CalendarWeekText => Projected.CalendarWeekText;
    private UniformGrid CalendarDaysPanel => Projected.CalendarDaysPanel;
    private TextBox AgendaTitleBox => Projected.AgendaTitleBox;
    private ComboBox AgendaWeekdayCombo => Projected.AgendaWeekdayCombo;
    private TextBox AgendaTimeBox => Projected.AgendaTimeBox;
    private TextBox AgendaNotesBox => Projected.AgendaNotesBox;
    private TextBlock CalendarStatusText => Projected.CalendarStatusText;
}
