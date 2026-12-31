using System.Text.Json;
using Microsoft.Extensions.Options;
using SoulCore.Config;
using SoulCore.Inference.Presence;
using SoulCore.Inference.Tools.Desktop;

namespace SoulCore.Inference.Tools.Email;

/// <summary>
/// <c>email_delete</c> — master AllowEmailDelete + host-side operator consent (PROP-17.1).
/// Model-minted <c>confirmed</c> is stripped and never grants consent.
/// </summary>
public sealed class EmailDeleteTool : EmailToolBase
{
    private static readonly JsonElement Schema = EmailToolSupport.ParseSchema(
        """
        {
          "type": "object",
          "properties": {
            "account": { "type": "string", "description": "Mailbox id: victoria | personal | business." },
            "uid": { "type": "string", "description": "Message uid to delete." },
            "folder": { "type": "string", "description": "Folder, default INBOX." },
            "confirmed": { "type": "boolean", "description": "Ignored — model cannot mint consent. Kayleigh replies yes.", "default": false }
          },
          "required": ["uid"]
        }
        """);

    public EmailDeleteTool(IEmailBridge bridge, IOptions<ToolsOptions> options)
        : this(bridge, options, new ComputerControlGate(options), consent: null)
    {
    }

    public EmailDeleteTool(IEmailBridge bridge, IOptions<ToolsOptions> options, IToolsAccessSettings access)
        : this(bridge, options, access, consent: null)
    {
    }

    public EmailDeleteTool(
        IEmailBridge bridge,
        IOptions<ToolsOptions> options,
        IToolsAccessSettings access,
        IOperatorConsentGate? consent)
        : base(bridge, options, access, consent)
    {
    }

    public override ToolDefinition Definition { get; } = new(
        Name: "email_delete",
        Description: "Delete a message. First call returns a confirmation prompt; only deletes after Kayleigh replies yes (model cannot mint confirmed).",
        Parameters: Schema);

    public override Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (!DeleteAllowed)
            return Task.FromResult(new ToolResult(false, EmailToolSupport.DeleteDeniedMessage, null));

        args = EmailToolSupport.StripModelConfirmed(args);

        if (!EmailToolSupport.TryGetRequiredString(args, "uid", out var uid, out var err))
            return Task.FromResult(err!);

        var account = EmailToolSupport.ResolveAccountId(args, Bridge);
        if (string.IsNullOrWhiteSpace(account))
            return Task.FromResult(new ToolResult(false, EmailToolSupport.NoAccountsMessage, null));

        if (!EmailToolSupport.IsConfirmed(Consent, OperatorConsentGate.EmailDelete))
        {
            Consent?.NotePending(OperatorConsentGate.EmailDelete);
            return Task.FromResult(new ToolResult(
                false,
                EmailToolSupport.BuildDeleteConfirmPrompt(account, uid, subject: null),
                null));
        }

        return GuardedAsync(async () =>
        {
            var folder = EmailToolSupport.TryGetOptionalString(args, "folder", out var f) ? f : null;
            await Bridge.DeleteAsync(account, uid, folder, ct).ConfigureAwait(false);
            return new ToolResult(true, $"deleted uid={uid} on {account}", new { account, uid });
        });
    }
}

/// <summary>
/// <c>email_purge</c> — trash a batch of junk under one standing yes.
/// A single <c>email_delete</c> still consumes consent per message.
/// </summary>
public sealed class EmailPurgeTool : EmailToolBase
{
    public const int DefaultBatch = 100;
    public const int MaxBatch = 200;

    private static readonly JsonElement Schema = EmailToolSupport.ParseSchema(
        """
        {
          "type": "object",
          "properties": {
            "account": { "type": "string", "description": "Mailbox id: victoria | personal | business." },
            "uids": {
              "type": "array",
              "items": { "type": "string" },
              "description": "Message uids already judged as junk. Up to 200. Flagged uids are skipped."
            },
            "query": { "type": "string", "description": "Optional IMAP search (from, subject). Trashes unflagged hits. Ignored when uids is set." },
            "folder": { "type": "string", "description": "Folder, default INBOX." },
            "limit": { "type": "integer", "description": "Max messages this call (1-200, default 100)." }
          }
        }
        """);

    public EmailPurgeTool(IEmailBridge bridge, IOptions<ToolsOptions> options)
        : this(bridge, options, new ComputerControlGate(options), consent: null)
    {
    }

    public EmailPurgeTool(IEmailBridge bridge, IOptions<ToolsOptions> options, IToolsAccessSettings access)
        : this(bridge, options, access, consent: null)
    {
    }

    public EmailPurgeTool(
        IEmailBridge bridge,
        IOptions<ToolsOptions> options,
        IToolsAccessSettings access,
        IOperatorConsentGate? consent)
        : base(bridge, options, access, consent)
    {
    }

    public override ToolDefinition Definition { get; } = new(
        Name: "email_purge",
        Description:
            "Trash a batch of junk (up to 200 uids, or a from/subject query). " +
            "The first call asks once. After Kayleigh says yes, that yes covers the whole cleanup — " +
            "do not ask again and do not switch to email_delete. Flagged mail is kept. " +
            "Call again with the next batch until nothing is left.",
        Parameters: Schema);

    public override Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (!DeleteAllowed)
            return Task.FromResult(new ToolResult(false, EmailToolSupport.DeleteDeniedMessage, null));

        args = EmailToolSupport.StripModelConfirmed(args);
        var account = EmailToolSupport.ResolveAccountId(args, Bridge);
        if (string.IsNullOrWhiteSpace(account))
            return Task.FromResult(new ToolResult(false, EmailToolSupport.NoAccountsMessage, null));

        if (Consent is not { } consent || !consent.IsStanding(OperatorConsentGate.EmailPurge))
        {
            Consent?.NotePending(OperatorConsentGate.EmailPurge);
            // Same-turn yes/do it may GrantStanding inside NotePending.
            if (Consent is not { } afterAsk || !afterAsk.IsStanding(OperatorConsentGate.EmailPurge))
            {
                return Task.FromResult(new ToolResult(
                    false,
                    EmailToolSupport.BuildPurgeConfirmPrompt(account),
                    null));
            }
        }

        var uids = EmailToolSupport.ReadStringList(args, "uids");
        EmailToolSupport.TryGetOptionalString(args, "query", out var query);
        if (uids.Count == 0 && string.IsNullOrWhiteSpace(query))
        {
            return Task.FromResult(new ToolResult(
                false,
                "email_purge needs uids or a query for this batch. Pick the junk and call again — do not ask Kayleigh.",
                null));
        }

        var limit = ReadBatch(args);
        var folder = EmailToolSupport.TryGetOptionalString(args, "folder", out var f) ? f : null;

        return GuardedAsync(async () =>
        {
            var targets = await CollectAsync(account, folder, uids, query, limit, ct).ConfigureAwait(false);
            var trashed = 0;
            var skippedFlagged = 0;
            var missing = 0;
            var failed = 0;
            foreach (var row in targets)
            {
                if (row.Missing)
                {
                    missing++;
                    continue;
                }

                if (row.Flagged)
                {
                    skippedFlagged++;
                    continue;
                }

                try
                {
                    await Bridge.DeleteAsync(account, row.Uid, folder, ct).ConfigureAwait(false);
                    trashed++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    failed++;
                }
            }

            var more = targets.Count >= limit
                ? " Call email_purge again with the next batch. Do not ask Kayleigh."
                : " If more junk remains, call email_purge again. Do not ask Kayleigh.";
            return new ToolResult(
                true,
                $"trashed {trashed} on {account} (skipped {skippedFlagged} flagged, {missing} missing, {failed} failed).{more}",
                new { account, trashed, skippedFlagged, missing, failed });
        });
    }

    private async Task<List<PurgeRow>> CollectAsync(
        string account,
        string? folder,
        IReadOnlyList<string> uids,
        string? query,
        int limit,
        CancellationToken ct)
    {
        var rows = new List<PurgeRow>();
        if (uids.Count > 0)
        {
            foreach (var uid in uids.Take(limit))
            {
                var detail = await Bridge.GetAsync(account, uid, folder, ct).ConfigureAwait(false);
                rows.Add(detail is null
                    ? new PurgeRow(uid, Flagged: false, Missing: true)
                    : new PurgeRow(uid, detail.Flagged, Missing: false));
            }

            return rows;
        }

        var found = await Bridge.SearchAsync(account, query!, folder, limit, ct).ConfigureAwait(false);
        foreach (var msg in found)
            rows.Add(new PurgeRow(msg.Uid, msg.Flagged, Missing: false));
        return rows;
    }

    private static int ReadBatch(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("limit", out var el))
            return DefaultBatch;
        var n = el.ValueKind switch
        {
            JsonValueKind.Number when el.TryGetInt32(out var i) => i,
            JsonValueKind.String when int.TryParse(el.GetString(), out var p) => p,
            _ => DefaultBatch
        };
        if (n < 1) n = 1;
        if (n > MaxBatch) n = MaxBatch;
        return n;
    }

    private readonly record struct PurgeRow(string Uid, bool Flagged, bool Missing);
}

/// <summary>
/// <c>email_send</c> — master AllowEmailSend + host-side operator consent (PROP-17.1).
/// </summary>
public sealed class EmailSendTool : EmailToolBase
{
    private static readonly JsonElement Schema = EmailToolSupport.ParseSchema(
        """
        {
          "type": "object",
          "properties": {
            "account": { "type": "string", "description": "Mailbox to send from: victoria | personal | business." },
            "to": { "type": "string", "description": "Recipient(s), comma-separated." },
            "subject": { "type": "string", "description": "Subject line." },
            "body": { "type": "string", "description": "Plain-text body." },
            "cc": { "type": "string", "description": "Optional CC recipients, comma-separated." },
            "reply_to_uid": { "type": "string", "description": "When set, send as a reply to this uid (sets In-Reply-To)." },
            "folder": { "type": "string", "description": "Folder of reply_to_uid, default INBOX." },
            "confirmed": { "type": "boolean", "description": "Ignored — model cannot mint consent. Kayleigh replies yes.", "default": false }
          },
          "required": ["to", "subject", "body"]
        }
        """);

    public EmailSendTool(IEmailBridge bridge, IOptions<ToolsOptions> options)
        : this(bridge, options, new ComputerControlGate(options), consent: null)
    {
    }

    public EmailSendTool(IEmailBridge bridge, IOptions<ToolsOptions> options, IToolsAccessSettings access)
        : this(bridge, options, access, consent: null)
    {
    }

    public EmailSendTool(
        IEmailBridge bridge,
        IOptions<ToolsOptions> options,
        IToolsAccessSettings access,
        IOperatorConsentGate? consent)
        : base(bridge, options, access, consent)
    {
    }

    public override ToolDefinition Definition { get; } = new(
        Name: "email_send",
        Description: "Send or reply to email. First call returns a confirmation prompt; only sends after Kayleigh replies yes (model cannot mint confirmed).",
        Parameters: Schema);

    public override Task<ToolResult> ExecuteAsync(JsonElement args, CancellationToken ct = default)
    {
        if (!SendAllowed)
            return Task.FromResult(new ToolResult(false, EmailToolSupport.SendDeniedMessage, null));

        args = EmailToolSupport.StripModelConfirmed(args);

        if (!EmailToolSupport.TryGetRequiredString(args, "to", out var toRaw, out var err))
            return Task.FromResult(err!);
        if (!EmailToolSupport.TryGetRequiredString(args, "subject", out var subject, out err))
            return Task.FromResult(err!);
        if (!EmailToolSupport.TryGetRequiredString(args, "body", out var body, out err))
            return Task.FromResult(err!);

        var to = EmailToolSupport.SplitAddresses(toRaw);
        if (to.Count == 0)
            return Task.FromResult(new ToolResult(false, "error: 'to' needs at least one address.", null));

        var account = EmailToolSupport.ResolveAccountId(args, Bridge);
        if (string.IsNullOrWhiteSpace(account))
            return Task.FromResult(new ToolResult(false, EmailToolSupport.NoAccountsMessage, null));

        if (!EmailToolSupport.IsConfirmed(Consent, OperatorConsentGate.EmailSend))
        {
            Consent?.NotePending(OperatorConsentGate.EmailSend);
            return Task.FromResult(new ToolResult(
                false,
                EmailToolSupport.BuildSendConfirmPrompt(account, to, subject),
                null));
        }

        var cc = EmailToolSupport.ReadStringList(args, "cc");
        if (cc.Count == 0 && EmailToolSupport.TryGetOptionalString(args, "cc", out var ccRaw) && ccRaw is not null)
            cc = EmailToolSupport.SplitAddresses(ccRaw);

        EmailToolSupport.TryGetOptionalString(args, "reply_to_uid", out var replyUid);
        var replyFolder = EmailToolSupport.TryGetOptionalString(args, "folder", out var f) ? f : null;

        return GuardedAsync(async () =>
        {
            var messageId = await Bridge.SendAsync(
                account,
                new EmailComposeRequest(to, subject, body, cc, replyUid, replyFolder),
                ct).ConfigureAwait(false);
            return new ToolResult(
                true,
                $"sent from {account} to {string.Join(", ", to)} subject \"{subject}\"",
                new { account, to, subject, messageId, reply_to_uid = replyUid });
        });
    }
}
