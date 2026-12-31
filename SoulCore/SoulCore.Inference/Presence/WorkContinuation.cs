using System.Text.RegularExpressions;
using SoulCore.Inference.Clients;
using SoulCore.Memory;

namespace SoulCore.Inference.Presence;

/// <summary>
/// Decides when a chat turn should keep going without waiting for Kayleigh,
/// and the short status line Presence shows while that happens.
/// </summary>
public static class WorkContinuation
{
    /// <summary>
    /// Extra model passes after the first. gemma4 often ends each tool round blank;
    /// a budget of 3 made Kayleigh Continue every few steps on real desk work.
    /// </summary>
    public const int MaxExtraPasses = 16;

    public const string Nudge =
        "Continue the unfinished task from where you left off. Take the next concrete step. " +
        "Do not wait to be told to go.";

    public const string ContinuingLine =
        "Still working. That tool round filled up, so I'm continuing.";

    public const string PausedLine =
        "I paused because the tool round filled up. Say something and I'll pick it back up.";

    /// <summary>
    /// Fallback when the model ends a tool round with blank text (gemma4 habit).
    /// Keeps the outer WorkContinuation pass alive instead of throwing empty.
    /// </summary>
    public const string EmptyAfterToolsLine =
        "That step finished. Continuing from where I left off.";

    public const string WaitingLine = "Waiting on you";

    public const string PausedActivity = "Paused — say something to send her again";

    public const string NoAssignmentPhrase = "No open assignment";

    /// <summary>Desktop chat history key. Background work uses the same session as Presence.</summary>
    public const string PresenceSessionId = "presence-local";

    private static readonly Regex UserStop = new(
        @"^(?:stop|wait|pause|hold on)\b|\bhands off\b|\bdon'?t (?:click|type|continue|touch)\b|(?<!(?:don'?t|do not)\s)\bstop\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Kayleigh closed the current course (BE103). A finished earlier class such as
    /// BE102 does not close the live course.
    /// </summary>
    private static readonly Regex CourseClosed = new(
        @"\b(?:no(?:\s+more)?\s+(?:lessons?|classwork|coursework)|(?:course|class|be-?103)\s+is\s+(?:finished|done|complete|over)|(?:finished|completed|done)\s+(?:with\s+)?(?:that\s+|the\s+|this\s+)?(?:course|class|be-?103)|leave\s+maestro\s+alone|don'?t\s+(?:go\s+(?:back\s+)?to|open|touch)\s+maestro)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>BE102 is a finished earlier class, not the live course.</summary>
    private static readonly Regex PriorCourseOnly = new(
        @"\bbe-?102\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex PriorCourseFinished = new(
        @"\bbe-?102\b[\s\S]{0,80}\b(?:finished|done|complete|over)\b|" +
        @"\b(?:finished|done|complete|over)\b[\s\S]{0,40}\bbe-?102\b|" +
        @"\bbe-?102 and maestro classwork are finished\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex CurrentCourseCue = new(
        @"\b(?:be-?103|sql|databases?|select|authors|maestro|classwork|coursework|lessons?|learn\s+tab)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex Handoff = new(
        @"\b(?:standing by|hands off|waiting on you|your call|say the word|what do you want|i(?:'m| am) stopped)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsWorkTool(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        return name.StartsWith("desktop_", StringComparison.Ordinal)
               || name.StartsWith("browser_", StringComparison.Ordinal)
               || name.StartsWith("guest_", StringComparison.Ordinal)
               || name.StartsWith("email_", StringComparison.Ordinal)
               || name is "list_desktop_windows" or "focus_desktop_window";
    }

    public static bool IsUserStop(string? userText)
        => !string.IsNullOrWhiteSpace(userText) && UserStop.IsMatch(userText.Trim());

    public static bool IsCourseClosed(string? userText)
        => !string.IsNullOrWhiteSpace(userText) && CourseClosed.IsMatch(userText);

    private static readonly Regex CourseAsk = new(
        @"\b(?:maestro|be-?103|lessons?|classwork|coursework|sql(?:\s+lesson)?|databases?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>She is being asked to do the course, not told that it is finished.</summary>
    public static bool IsCourseAsk(string? userText)
        => !IsCourseClosed(userText)
           && !string.IsNullOrWhiteSpace(userText)
           && !IsPriorCourseOnly(userText)
           && CourseAsk.IsMatch(userText);

    private static readonly Regex LessonWork = new(
        @"\b(?:classwork|coursework|maestro|be-?103|learn\s+tab|sql(?:\s+lesson)?|databases?)\b|" +
        @"\b(?:do|start|continue|complete|finish|work\s+on)\b[\s\S]{0,40}\b(?:the\s+|this\s+|current\s+)?(?:lesson|classwork|coursework)\b|" +
        @"\b(?:lesson|classwork)\s+(?:is\s+|was\s+)?(?:started|open|pulled\s+up|ready)\b|" +
        @"\b(?:the\s+)?(?:vm|virtual\s*box|ksdevice)\s+is\s+open\b|" +
        @"\blesson\s+is\s+started\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Kayleigh started classwork, said the VM is open, or asked her to do the lesson.
    /// A BE102-only mention is the finished earlier class, not current work.
    /// </summary>
    public static bool IsLessonWork(string? userText)
        => !IsCourseClosed(userText)
           && !string.IsNullOrWhiteSpace(userText)
           && !IsPriorCourseOnly(userText)
           && (LessonWork.IsMatch(userText) || IsCourseAsk(userText));

    /// <summary>
    /// True when the line is only about finished BE102, with no current-course cue.
    /// </summary>
    public static bool IsPriorCourseOnly(string? text)
        => !string.IsNullOrWhiteSpace(text)
           && PriorCourseOnly.IsMatch(text)
           && !CurrentCourseCue.IsMatch(text);

    /// <summary>
    /// Durable transcript or episodic text from the live BE103 / SQL / Maestro lesson.
    /// </summary>
    public static bool LooksLikeCurrentLessonThread(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)
            || IsPriorCourseOnly(text)
            || PriorCourseFinished.IsMatch(text)
            || IsCourseClosed(text)
            || IsLessonInstructionNag(text))
            return false;
        return CurrentCourseCue.IsMatch(text) || LessonWork.IsMatch(text);
    }

    private static readonly Regex MailCleanup = new(
        @"\b(?:clean(?:\s+up)?|tidy|purge|sweep|empty)\b[\s\S]{0,40}\b(?:e-?mails?|inbox|mail|junk)\b|" +
        @"\b(?:inbox|e-?mail|mail)\b[\s\S]{0,32}\b(?:clean(?:\s+up)?|tidy|purge|junk)\b|" +
        @"\bemail_purge\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsMailCleanup(string? userText)
        => !string.IsNullOrWhiteSpace(userText) && MailCleanup.IsMatch(userText);

    private static readonly Regex LessonNag = new(
        @"\b(?:name|tell\s+me|what(?:'s| is))\b[\s\S]{0,40}\b(?:first\s+)?(?:exercise|lesson)\b|" +
        @"\bwhich\s+lesson\b|" +
        @"\bwhat\s+(?:should|do)\s+i\s+(?:start|do)\s+(?:with|on)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Proactive nag asking Kayleigh to name the open lesson.</summary>
    public static bool IsLessonInstructionNag(string? text)
        => !string.IsNullOrWhiteSpace(text) && LessonNag.IsMatch(text);

    /// <summary>
    /// Recent Presence turns still show an open lesson. A later course-closed
    /// line wins.
    /// </summary>
    public static bool LooksLikeOpenLesson(IEnumerable<string?> recentTexts)
    {
        if (recentTexts is null)
            return false;
        var open = false;
        foreach (var raw in recentTexts)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            if (IsCourseClosed(raw))
                open = false;
            else if (IsLessonWork(raw) || LooksLikeCurrentLessonThread(raw))
                open = true;
        }

        return open;
    }

    /// <summary>Stop, or the course she was assigned is finished. Either one ends the live pass.</summary>
    public static bool IsHandsOff(string? userText)
        => IsUserStop(userText) || IsCourseClosed(userText);

    public static bool IsHandoff(string? reply)
        => !string.IsNullOrWhiteSpace(reply) && Handoff.IsMatch(reply);

    private static readonly Regex Assignment = new(
        @"\b(?:continue|complete|finish|lesson|lessons|keep working|go ahead|work on|research)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex CheckIn = new(
        @"\b(?:both|the two|two) lessons (?:are|were) (?:now )?(?:done|finished|complete)\b|\bfinished both lessons\b|\bready for (?:the )?review\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex FutureCheckIn = new(
        @"\b(?:when|until|once) both lessons\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex NeedsHer = new(
        @"\b(?:need you to decide|blocked until you)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool LooksLikeAssignment(string? userText)
        => !IsUserStop(userText)
           && !string.IsNullOrWhiteSpace(userText)
           && Assignment.IsMatch(userText);

    private static readonly Regex GreenLight = new(
        @"\b(?:go ahead|keep working|keep going|you can start|start working|get started)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ExplicitNewTodo = new(
        @"\b(?:add|create|make|remember|put) (?:this |a |an |the )?(?:task|to-?do)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ChatLead = new(
        @"^(?:great\b|why don'?t\b|that is probably\b|those dates\b|baby[, ])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Permission to start work already on the list. Not a new to-do.
    /// </summary>
    public static bool IsGreenLight(string? userText)
        => !string.IsNullOrWhiteSpace(userText)
           && !IsUserStop(userText)
           && !ExplicitNewTodo.IsMatch(userText)
           && GreenLight.IsMatch(userText);

    /// <summary>
    /// True when a proposed title is Kayleigh's chat, not a to-do.
    /// </summary>
    public static bool IsChatLoggedAsTask(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return true;
        var t = title.Trim();
        if (IsGreenLight(t) || ChatLead.IsMatch(t))
            return true;
        var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 12
               && t.Contains(" you ", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Next real to-do: an in-progress row, else the oldest todo, else the oldest suspended row.
    /// Parked and done rows stay put.
    /// </summary>
    public static VictoriaTask? NextOpenTask(IReadOnlyList<VictoriaTask> rows)
    {
        static VictoriaTask? Oldest(IEnumerable<VictoriaTask> src) =>
            src.OrderBy(t => t.Id).FirstOrDefault();

        return Oldest(rows.Where(t => string.Equals(t.Status, "in_progress", StringComparison.OrdinalIgnoreCase)))
               ?? Oldest(rows.Where(t => string.Equals(t.Status, "todo", StringComparison.OrdinalIgnoreCase)))
               ?? Oldest(rows.Where(t => string.Equals(t.Status, "suspended", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// She is done with the assignment and handing it back. A promise to check in later does not count.
    /// </summary>
    public static bool IsCheckIn(string? reply)
        => !string.IsNullOrWhiteSpace(reply)
           && !FutureCheckIn.IsMatch(reply)
           && CheckIn.IsMatch(reply);

    public static bool NeedsKayleigh(string? reply)
        => !string.IsNullOrWhiteSpace(reply) && NeedsHer.IsMatch(reply);

    public static string ActivityFor(string assignment)
    {
        var t = (assignment ?? "").Trim().Replace('\n', ' ');
        if (t.Length > 70)
            t = t[..67].TrimEnd() + "...";
        return t.Length == 0 ? "Working" : "Working — " + t;
    }

    public static string AssignmentPrompt(string assignment, int noToolStreak)
    {
        var extra = noToolStreak > 0
            ? " Your last pass did not use a tool. Use one now and take the next concrete step."
            : "";
        return "Open assignment from Kayleigh, still in force while she is away: "
               + (assignment ?? "").Trim()
               + ". Keep working until that assignment is actually finished. "
               + "Do not stop just because she has not typed."
               + extra;
    }

    public static bool HitToolCap(string? reply)
        => !string.IsNullOrWhiteSpace(reply)
           && reply.Contains(OllamaInferenceClient.IterationCapMarker, StringComparison.Ordinal);

    /// <summary>
    /// True when the model (or Host fallback) ended a tool round with the empty-after-tools
    /// continue line — treat like a tool-cap so outer WorkContinuation keeps going even if
    /// <paramref name="usedWorkTools"/> was not recorded on the Host trace.
    /// </summary>
    public static bool HitEmptyAfterTools(string? reply)
        => !string.IsNullOrWhiteSpace(reply)
           && (reply.Contains(EmptyAfterToolsLine, StringComparison.Ordinal)
               || reply.Contains(OllamaInferenceClient.EmptyAfterToolsMarker, StringComparison.Ordinal));

    /// <summary>
    /// True when she was in the middle of desktop or browser work and did not
    /// hand the turn back. Social replies with no work tools do not continue.
    /// </summary>
    public static bool ShouldKeepGoing(string? userText, string? reply, bool usedWorkTools)
    {
        if (IsUserStop(userText) || IsCourseClosed(userText))
            return false;
        if (HitToolCap(reply) || HitEmptyAfterTools(reply))
            return true;

        var assignedWork = IsLessonWork(userText) || IsMailCleanup(userText);
        if (assignedWork)
        {
            if (!usedWorkTools)
                return true;
            return !IsHandoff(reply);
        }

        if (!usedWorkTools)
            return false;
        if (IsHandoff(reply))
            return false;
        return true;
    }

    public static string PhraseForTool(string? name)
    {
        var n = (name ?? "").Trim();
        return n switch
        {
            "desktop_screenshot" or "browser_capture_tab" or "browser_snapshot" => "Looking at the screen",
            "desktop_click" or "browser_click" or "browser_click_text" => "Clicking",
            "desktop_type" or "browser_type" or "browser_fill" => "Typing",
            "desktop_key" or "browser_key" => "Pressing keys",
            "desktop_scroll" or "browser_scroll" => "Scrolling",
            "guest_read_file" => "Reading a file",
            "guest_write_file" => "Writing a file",
            "guest_list_dir" => "Looking through files",
            "guest_shell" => "Running a command",
            "vscode_open" => "Opening in VS Code",
            "desktop_open_app" => "Opening an app",
            "browser_navigate" => "Opening a page",
            _ when n.StartsWith("guest_", StringComparison.Ordinal) => "Working in the project",
            _ when n.StartsWith("browser_", StringComparison.Ordinal) => "In the browser",
            _ when n.StartsWith("desktop_", StringComparison.Ordinal) => "Using the desktop",
            _ when n.Length == 0 => "Working",
            _ => "Working — " + n
        };
    }

    public static string VisibleText(string reply, bool continuing)
    {
        if (HitToolCap(reply))
            return continuing ? ContinuingLine : PausedLine;
        if (HitEmptyAfterTools(reply))
            return continuing ? ContinuingLine : reply;
        return reply;
    }
}
