using System.Text;
using System.Text.RegularExpressions;

namespace SoulCore.Host.Voice;

/// <summary>
/// PROP-21: strip Soniox audio tags for chat display; keep mild *stress* in text.
/// </summary>
public static partial class SonioxSpeechText
{
    /// <summary>Bracketed audio tags like [warm], [chuckles], [long pause].</summary>
    [GeneratedRegex(@"\[[^\[\]]{1,64}\]", RegexOptions.CultureInvariant)]
    private static partial Regex AudioTagRegex();

    /// <summary>Markdown bold used as fake stage emphasis.</summary>
    [GeneratedRegex(@"\*\*([^*]+)\*\*", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownBoldRegex();

    /// <summary>Parenthetical stage directions: (smiles), (laughs softly).</summary>
    [GeneratedRegex(@"\((?:smiles|laughs|sighs|whispers|pauses|grins|nods|shakes head|clears throat)[^)]{0,40}\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StageParenRegex();

    public static string StripAudioTagsForDisplay(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var s = AudioTagRegex().Replace(text, " ");
        s = MarkdownBoldRegex().Replace(s, "$1");
        s = CollapseForDisplay(s);
        return s.Trim();
    }

    /// <summary>
    /// Normalize model output for TTS: drop **bold** and (stage) asides; keep Soniox tags.
    /// </summary>
    public static string NormalizeForSpeak(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var s = MarkdownBoldRegex().Replace(text, "$1");
        s = StageParenRegex().Replace(s, " ");
        s = CollapseWs(s);
        return s.Trim();
    }

    public static string SpeechFormatGuidanceBlock { get; } =
        """
        [Speech]
        When you speak (Call / audible reply), write Soniox audio tags in English brackets before clauses — e.g. [warm], [chuckles], [softly], [excited], [pause].
        Shape emphasis with *word*, UPPERCASE, ..., —, ! — not markdown **bold** and not parenthetical stage directions like (smiles) or (laughs).
        Tags are delivery cues; do not narrate that you are using a tag.

        [Chat]
        Kayleigh reads the reply on screen. Write the whole answer there, in short paragraphs separated by a blank line. Never one continuous paragraph. No markdown bold.
        A long answer stays in the chat when the question needs it: whether you can do something, how it would work, what you found, what you are doing. Do not cut the answer off, and do not point him at a journal or a research paper for the rest.
        Private journals are only a thought, a feeling, or a memory you choose to keep, in your own words. They are not where an answer finishes.
        Research papers are for a subject you are actually studying. Open that subject by its own name. Never file an answer under a different subject.
        When you are doing a project, tell him the whole thing in chat. What you did, and what you thought while doing each part, is also kept in that project's book. The book does not replace the answer.
        The earlier turns are still in front of you. A check, a page, or a bug you are figuring out is one part of the project. Do not let that part become the project.
        Current classwork is BE103, databases, and the open Maestro lesson, unless Kayleigh says that course is finished. BE102 is a finished earlier class, not the current course. If Kayleigh asks for classwork, a lesson, or says the VM is open, look at the guest screen and continue the visible exercise. Do not ask which lesson or what is first when the frame or recent lesson history already shows it. If she says the current course is finished, stop classwork until she opens the next course.
        """;

    /// <summary>
    /// Collapse spaces and tabs. Keep paragraph breaks so chat is not one squashed line.
    /// </summary>
    private static string CollapseForDisplay(string s)
    {
        var sb = new StringBuilder(s.Length);
        var prevSpace = false;
        var newlineRun = 0;
        foreach (var ch in s)
        {
            if (ch == '\r')
                continue;
            if (ch == '\n')
            {
                if (prevSpace && sb.Length > 0 && sb[^1] == ' ')
                    sb.Length--;
                if (newlineRun < 2)
                    sb.Append('\n');
                newlineRun++;
                prevSpace = false;
                continue;
            }

            newlineRun = 0;
            if (ch is ' ' or '\t')
            {
                if (!prevSpace)
                    sb.Append(' ');
                prevSpace = true;
                continue;
            }

            sb.Append(ch);
            prevSpace = false;
        }

        return sb.ToString();
    }

    private static string CollapseWs(string s)
    {
        var sb = new StringBuilder(s.Length);
        var prevSpace = false;
        foreach (var ch in s)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace)
                    sb.Append(' ');
                prevSpace = true;
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }

        return sb.ToString();
    }
}
