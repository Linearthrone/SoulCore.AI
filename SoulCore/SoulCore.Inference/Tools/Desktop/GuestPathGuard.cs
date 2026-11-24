using System.Text.RegularExpressions;

namespace SoulCore.Inference.Tools.Desktop;

/// <summary>
/// Keeps guest file and shell paths inside the Ubuntu user's home.
/// Lexical only — the guest process rechecks <c>realpath</c> before it acts.
/// </summary>
public static class GuestPathGuard
{
    public const int MaxReadChars = 48_000;
    public const int MaxWriteChars = 200_000;
    public const int MaxShellChars = 4_000;
    public const int MaxShellOutputChars = 12_000;
    public const int DefaultShellTimeoutSeconds = 60;
    public const int MaxShellTimeoutSeconds = 180;

    private static readonly Regex SafeUser = new(
        @"^[A-Za-z0-9_-]{1,32}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex DeniedShell = new(
        @"(?:^|[;&|`\n])\s*(sudo|pkexec|su|passwd|doas)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Package managers — blocked unless Allow guest sudo is on (then NOPASSWD apt works).
    /// </summary>
    private static readonly Regex DeniedPackageInstall = new(
        @"\b(?:apt(?:-get)?|aptitude|snap|flatpak)\b.*\b(?:install|download|add|update|upgrade|remove|purge)\b" +
        @"|\b(?:install|download|add|update|upgrade|remove|purge)\b.*\b(?:apt(?:-get)?|aptitude|snap|flatpak)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Pipe-to-bash stays refused in every mode (curl|sh / wget|bash).
    /// </summary>
    private static readonly Regex DeniedPipeBash = new(
        @"\b(?:wget|curl)\b[^|;]*\|\s*(?:ba)?sh\b" +
        @"|\b(?:wget|curl)\b[^;\n]*\s\|\s*(?:/bin/)?(?:ba)?sh\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Browser package installs stay refused even with sudo — keep the CUA Firefox stack stable.
    /// </summary>
    private static readonly Regex DeniedBrowserInstall = new(
        @"\b(?:apt(?:-get)?|snap|flatpak)\b.*\b(?:firefox|chrome|chromium|brave|opera|vivaldi|microsoft-edge|google-chrome)\b" +
        @"|\b(?:firefox|chrome|chromium|brave)\b.*\b(?:install)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool TryHome(string? username, out string home, out string error)
    {
        var user = (username ?? "").Trim();
        if (user.Length == 0)
            user = "victoria";
        if (!SafeUser.IsMatch(user))
        {
            home = "";
            error = "guest username is not a safe home path";
            return false;
        }

        home = "/home/" + user;
        error = "";
        return true;
    }

    public static bool TryResolve(string? path, string home, out string resolved, out string error)
    {
        resolved = "";
        error = "";
        home = (home ?? "").TrimEnd('/');
        if (home.Length == 0 || !home.StartsWith('/'))
        {
            error = "guest home is not set";
            return false;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            error = "path must be non-empty";
            return false;
        }

        var raw = path.Trim().Replace('\\', '/');
        if (raw.IndexOf('\0') >= 0 || raw.IndexOf('\n') >= 0 || raw.IndexOf('\r') >= 0)
        {
            error = "path contains control characters";
            return false;
        }

        var combined = raw.StartsWith('/')
            ? raw
            : home + "/" + raw.TrimStart('/');

        var stack = new List<string>();
        foreach (var part in combined.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
                continue;
            if (part == "..")
            {
                if (stack.Count == 0)
                {
                    error = "path escapes the guest home";
                    return false;
                }

                stack.RemoveAt(stack.Count - 1);
                continue;
            }

            stack.Add(part);
        }

        var homeParts = home.Trim('/').Split('/');
        if (stack.Count < homeParts.Length)
        {
            error = "path escapes the guest home";
            return false;
        }

        for (var i = 0; i < homeParts.Length; i++)
        {
            if (!string.Equals(stack[i], homeParts[i], StringComparison.Ordinal))
            {
                error = "path escapes the guest home";
                return false;
            }
        }

        resolved = "/" + string.Join('/', stack);
        return true;
    }

    /// <param name="allowElevatedShell">
    /// When true (Settings → Allow guest sudo), allow sudo/su and apt/snap/flatpak
    /// (guest needs NOPASSWD). Pipe-to-bash and browser package installs stay refused.
    /// </param>
    public static bool TryValidateCommand(
        string? command,
        out string error,
        bool allowElevatedShell = false)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            error = "command must be non-empty";
            return false;
        }

        if (command.Length > MaxShellChars)
        {
            error = "command is too long";
            return false;
        }

        if (command.IndexOf('\0') >= 0)
        {
            error = "command contains a NUL";
            return false;
        }

        if (!allowElevatedShell && DeniedShell.IsMatch(command))
        {
            error =
                "guest_shell will not run sudo, su, pkexec, doas, or passwd — " +
                "a password prompt would hang the guest session. " +
                "Enable Allow guest sudo in Settings → Tools & Access (and NOPASSWD in the guest).";
            return false;
        }

        if (DeniedPipeBash.IsMatch(command))
        {
            error =
                "guest_shell refused: pipe-to-bash (curl|sh / wget|bash) is blocked in every mode. " +
                "Use apt via Allow guest sudo, or install packages from the trusted Ubuntu repos.";
            return false;
        }

        if (DeniedBrowserInstall.IsMatch(command))
        {
            error =
                "guest_shell refused: installing browsers (firefox/chrome/chromium/…) is blocked " +
                "so the CUA guest browser stack stays stable. Ask Kayleigh if the guest browser needs a change.";
            return false;
        }

        if (!allowElevatedShell && DeniedPackageInstall.IsMatch(command))
        {
            error =
                "guest_shell refused: package install (apt/snap/flatpak) needs Allow guest sudo " +
                "in Settings → Tools & Access (and NOPASSWD in the guest). " +
                "Compile and test under the guest home stay allowed without sudo.";
            return false;
        }

        error = "";
        return true;
    }

    public static string BashSingleQuote(string value)
        => "'" + (value ?? "").Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
