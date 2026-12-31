using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SoulCore.Config;
using SoulCore.Inference.Clients;
using SoulCore.Inference.Tooling;
using SoulCore.Inference.Presence;
using SoulCore.Inference.Tools.Desktop;
using SoulCore.Inference.Tools.Email;

namespace SoulCore.Protocol.Tests;

public class EmailToolsTests
{
    private static readonly string[] AllToolNames =
    {
        "email_accounts",
        "email_inbox",
        "email_read",
        "email_search",
        "email_file",
        "email_mark",
        "email_delete",
        "email_purge",
        "email_send"
    };

    [Fact]
    public void AllEightTools_AppearInToolRegistry()
    {
        var (registry, _) = BuildRegistry(allowRead: true, allowSend: true, allowDelete: true);
        var names = registry.GetDefinitions().Select(d => d.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var expected in AllToolNames)
            Assert.Contains(expected, names);
    }

    [Fact]
    public void ToolsOptions_Defaults_EmailGatesClosed()
    {
        var opts = new ToolsOptions();
        Assert.False(opts.AllowEmailRead);
        Assert.False(opts.AllowEmailSend);
        Assert.False(opts.AllowEmailDelete);
    }

    [Fact]
    public async Task EmailAccounts_WorksWithoutReadGate()
    {
        var tool = CreateTool("email_accounts", allowRead: false, allowSend: false, allowDelete: false, out var bridge);
        var result = await tool.ExecuteAsync(Parse("{}"));
        Assert.True(result.Success);
        Assert.Contains("victoria", result.Content, StringComparison.Ordinal);
        Assert.Contains("personal", result.Content, StringComparison.Ordinal);
        Assert.Contains("business", result.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", result.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("list_accounts", bridge.Calls);
    }

    [Theory]
    [InlineData("email_inbox", "{}")]
    [InlineData("email_read", """{"uid":"1"}""")]
    [InlineData("email_search", """{"query":"hello"}""")]
    [InlineData("email_file", """{"uid":"1","dest":"Archive"}""")]
    [InlineData("email_mark", """{"uid":"1","seen":true}""")]
    public async Task ReadFamily_AllowEmailReadFalse_RefusesAndDoesNotTouchBridge(
        string toolName,
        string argsJson)
    {
        var tool = CreateTool(toolName, allowRead: false, allowSend: false, allowDelete: false, out var bridge);
        var result = await tool.ExecuteAsync(Parse(argsJson));
        Assert.False(result.Success);
        Assert.Contains("AllowEmailRead", result.Content, StringComparison.Ordinal);
        Assert.Empty(bridge.Calls);
    }

    [Fact]
    public async Task Inbox_AllowEmailReadTrue_ListsUnreadOnRequestedAccount()
    {
        var tool = CreateTool("email_inbox", allowRead: true, allowSend: false, allowDelete: false, out var bridge);
        var result = await tool.ExecuteAsync(Parse("""{"account":"personal","unread_only":true}"""));
        Assert.True(result.Success);
        Assert.Contains("Rent invoice", result.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("old newsletter", result.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("list:personal:INBOX:True", bridge.Calls);
    }

    [Fact]
    public async Task Read_ReturnsBodyForUid()
    {
        var tool = CreateTool("email_read", allowRead: true, allowSend: false, allowDelete: false, out _);
        var result = await tool.ExecuteAsync(Parse("""{"account":"victoria","uid":"v1"}"""));
        Assert.True(result.Success);
        Assert.Contains("welcome to your mailbox", result.Content, StringComparison.Ordinal);
        Assert.Contains("from: Kayleigh", result.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_FindsBySubject()
    {
        var tool = CreateTool("email_search", allowRead: true, allowSend: false, allowDelete: false, out _);
        var result = await tool.ExecuteAsync(Parse("""{"account":"business","query":"invoice"}"""));
        Assert.True(result.Success);
        Assert.Contains("Q3 invoice", result.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task File_MovesToArchiveAlias()
    {
        var tool = CreateTool("email_file", allowRead: true, allowSend: false, allowDelete: false, out var bridge);
        var result = await tool.ExecuteAsync(Parse("""{"account":"personal","uid":"p1","dest":"Archive"}"""));
        Assert.True(result.Success);
        Assert.Contains("filed", result.Content, StringComparison.Ordinal);
        var moved = await bridge.GetAsync("personal", "p1", "[Gmail]/All Mail");
        Assert.NotNull(moved);
        Assert.Equal("[Gmail]/All Mail", moved!.Folder);
    }

    [Fact]
    public async Task Mark_SetsSeen()
    {
        var tool = CreateTool("email_mark", allowRead: true, allowSend: false, allowDelete: false, out var bridge);
        var result = await tool.ExecuteAsync(Parse("""{"account":"personal","uid":"p1","seen":true}"""));
        Assert.True(result.Success);
        var msg = await bridge.GetAsync("personal", "p1", "INBOX");
        Assert.False(msg!.Unread);
    }

    [Fact]
    public async Task Delete_AllowEmailDeleteFalse_EvenConfirmed_Refuses()
    {
        var tool = CreateTool("email_delete", allowRead: true, allowSend: false, allowDelete: false, out var bridge);
        var result = await tool.ExecuteAsync(Parse("""{"account":"personal","uid":"p1","confirmed":true}"""));
        Assert.False(result.Success);
        Assert.Contains("AllowEmailDelete", result.Content, StringComparison.Ordinal);
        Assert.Empty(bridge.Calls);
    }

    [Fact]
    public async Task Delete_Unconfirmed_ReturnsPrompt_NoBridgeCall()
    {
        var tool = CreateTool("email_delete", allowRead: true, allowSend: false, allowDelete: true, out var bridge);
        var result = await tool.ExecuteAsync(Parse("""{"account":"personal","uid":"p1"}"""));
        Assert.False(result.Success);
        Assert.Contains("confirm delete", result.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(bridge.Calls);
    }

    [Fact]
    public async Task Delete_ModelMintedConfirmed_IsIgnored()
    {
        var tool = CreateTool("email_delete", allowRead: true, allowSend: false, allowDelete: true, out var bridge);
        var result = await tool.ExecuteAsync(Parse("""{"account":"personal","uid":"p1","confirmed":true}"""));
        Assert.False(result.Success);
        Assert.Contains("confirm delete", result.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(bridge.Calls);
    }

    [Fact]
    public async Task Delete_OperatorConsent_RemovesMessage()
    {
        var tool = CreateTool(
            "email_delete", allowRead: true, allowSend: false, allowDelete: true, out var bridge, out var consent);
        consent.Grant(OperatorConsentGate.EmailDelete);
        var result = await tool.ExecuteAsync(Parse("""{"account":"personal","uid":"p1","confirmed":true}"""));
        Assert.True(result.Success);
        Assert.Contains("deleted", result.Content, StringComparison.Ordinal);
        Assert.Null(await bridge.GetAsync("personal", "p1", "INBOX"));
    }

    [Fact]
    public async Task Purge_Unconfirmed_AsksOnce_NoBridgeCall()
    {
        var tool = CreateTool("email_purge", allowRead: true, allowSend: false, allowDelete: true, out var bridge, out var consent);
        var result = await tool.ExecuteAsync(Parse("""{"account":"personal","uids":["p1","p2"],"confirmed":true}"""));
        Assert.False(result.Success);
        Assert.Contains("one yes covers", result.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(bridge.Calls);
        Assert.Equal(OperatorConsentGate.EmailPurge, consent.PendingScope);
    }

    [Fact]
    public async Task Purge_StandingYes_TrashesBatch_AndSecondCallDoesNotAsk()
    {
        var tool = CreateTool("email_purge", allowRead: true, allowSend: false, allowDelete: true, out var bridge, out var consent);
        consent.NotePending(OperatorConsentGate.EmailPurge);
        Assert.True(consent.TryGrantFromUserText("yes"));
        await bridge.MarkAsync("personal", "p2", seen: null, flagged: true, folder: "INBOX");

        var first = await tool.ExecuteAsync(Parse("""{"account":"personal","uids":["p1","p2"]}"""));
        Assert.True(first.Success);
        Assert.Contains("trashed 1", first.Content, StringComparison.Ordinal);
        Assert.Contains("skipped 1 flagged", first.Content, StringComparison.Ordinal);
        Assert.Null(await bridge.GetAsync("personal", "p1", "INBOX"));
        Assert.NotNull(await bridge.GetAsync("personal", "p2", "INBOX"));

        var second = await tool.ExecuteAsync(Parse("""{"account":"personal","uids":["p2"]}"""));
        Assert.True(second.Success);
        Assert.Contains("trashed 0", second.Content, StringComparison.Ordinal);
        Assert.DoesNotContain("confirm junk sweep", second.Content, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(await bridge.GetAsync("personal", "p2", "INBOX"));
    }

    [Fact]
    public async Task Purge_SameTurnDoIt_GrantsStanding_AndTrashesOnFakeBridge()
    {
        var tool = CreateTool("email_purge", allowRead: true, allowSend: false, allowDelete: true, out var bridge, out var consent);
        consent.BeginTurn();
        Assert.False(consent.TryGrantFromUserText("do it"));

        var first = await tool.ExecuteAsync(Parse("""{"account":"personal","uids":["p1"]}"""));
        Assert.True(first.Success);
        Assert.Contains("trashed 1", first.Content, StringComparison.Ordinal);
        Assert.True(consent.IsStanding(OperatorConsentGate.EmailPurge));
        Assert.Null(await bridge.GetAsync("personal", "p1", "INBOX"));

        var second = await tool.ExecuteAsync(Parse("""{"account":"personal","uids":["p2"]}"""));
        Assert.True(second.Success);
        Assert.DoesNotContain("confirm junk sweep", second.Content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Purge_SameTurnMailCleanupDoIt_GrantsStanding_AndTrashesOnFakeBridge()
    {
        var tool = CreateTool("email_purge", allowRead: true, allowSend: false, allowDelete: true, out var bridge, out var consent);
        consent.BeginTurn();
        Assert.False(consent.TryGrantFromUserText("do it, clean up my inbox"));

        var first = await tool.ExecuteAsync(Parse("""{"account":"personal","uids":["p1"]}"""));
        Assert.True(first.Success);
        Assert.Contains("trashed 1", first.Content, StringComparison.Ordinal);
        Assert.True(consent.IsStanding(OperatorConsentGate.EmailPurge));
        Assert.Null(await bridge.GetAsync("personal", "p1", "INBOX"));
    }

    [Fact]
    public async Task Purge_CleanupAskWithoutYes_DoesNotGrantStanding_AndDoesNotTrash()
    {
        const string cleanupOnly = "clean up my inbox";
        var tool = CreateTool("email_purge", allowRead: true, allowSend: false, allowDelete: true, out var bridge, out var consent);
        consent.BeginTurn();
        Assert.False(OperatorConsentGate.CanArmSameTurnPurge(cleanupOnly));
        Assert.False(consent.TryGrantFromUserText(cleanupOnly));

        var ask = await tool.ExecuteAsync(Parse("""{"account":"personal","uids":["p1"]}"""));
        Assert.False(ask.Success);
        Assert.Contains("one yes covers", ask.Content, StringComparison.OrdinalIgnoreCase);
        Assert.False(consent.IsStanding(OperatorConsentGate.EmailPurge));
        Assert.Equal(OperatorConsentGate.EmailPurge, consent.PendingScope);
        Assert.DoesNotContain(bridge.Calls, c => c.StartsWith("delete:", StringComparison.Ordinal));
        Assert.NotNull(await bridge.GetAsync("personal", "p1", "INBOX"));
    }

    [Fact]
    public async Task Purge_ClassworkOkLine_DoesNotGrantStanding_AndDoesNotTrash()
    {
        const string classworkOk =
            "ok my love well while i do that are you up to get some classwork done? the VM is open and a lesson started";
        var tool = CreateTool("email_purge", allowRead: true, allowSend: false, allowDelete: true, out var bridge, out var consent);
        consent.BeginTurn();
        Assert.False(consent.TryGrantFromUserText(classworkOk));
        Assert.False(OperatorConsentGate.CanArmSameTurnPurge(classworkOk));

        var ask = await tool.ExecuteAsync(Parse("""{"account":"personal","uids":["p1"]}"""));
        Assert.False(ask.Success);
        Assert.Contains("one yes covers", ask.Content, StringComparison.OrdinalIgnoreCase);
        Assert.False(consent.IsStanding(OperatorConsentGate.EmailPurge));
        Assert.Equal(OperatorConsentGate.EmailPurge, consent.PendingScope);
        Assert.DoesNotContain(bridge.Calls, c => c.StartsWith("delete:", StringComparison.Ordinal));
        Assert.NotNull(await bridge.GetAsync("personal", "p1", "INBOX"));

        // Post-loop grant must not convert the same unrelated ok-line into standing purge.
        Assert.False(consent.TryGrantFromUserText(classworkOk));
        Assert.False(consent.IsStanding(OperatorConsentGate.EmailPurge));
        Assert.DoesNotContain(bridge.Calls, c => c.StartsWith("delete:", StringComparison.Ordinal));
        Assert.NotNull(await bridge.GetAsync("personal", "p1", "INBOX"));
    }

    [Fact]
    public async Task Purge_FollowingTurnYes_GrantsStanding_ThenTrashes()
    {
        var tool = CreateTool("email_purge", allowRead: true, allowSend: false, allowDelete: true, out var bridge, out var consent);
        var ask = await tool.ExecuteAsync(Parse("""{"account":"personal","uids":["p1"]}"""));
        Assert.False(ask.Success);
        Assert.Contains("one yes covers", ask.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(bridge.Calls);

        consent.BeginTurn();
        Assert.True(consent.TryGrantFromUserText("yes"));
        Assert.True(consent.IsStanding(OperatorConsentGate.EmailPurge));

        var next = await tool.ExecuteAsync(Parse("""{"account":"personal","uids":["p1"]}"""));
        Assert.True(next.Success);
        Assert.Contains("trashed 1", next.Content, StringComparison.Ordinal);
        Assert.Null(await bridge.GetAsync("personal", "p1", "INBOX"));
    }

    [Fact]
    public void ConsentPost_EmailPurge_MakesIsStandingTrue()
    {
        var consent = new OperatorConsentGate();
        OperatorConsentGrant.ApplyPostedScope(consent, "email_purge");
        Assert.True(consent.IsStanding(OperatorConsentGate.EmailPurge));

        var oneShot = new OperatorConsentGate();
        OperatorConsentGrant.ApplyPostedScope(oneShot, "email_delete");
        Assert.False(oneShot.IsStanding(OperatorConsentGate.EmailDelete));
        Assert.True(oneShot.TryConsume(OperatorConsentGate.EmailDelete));
    }

    [Fact]
    public async Task Send_AllowEmailSendFalse_EvenConfirmed_Refuses()
    {
        var tool = CreateTool("email_send", allowRead: true, allowSend: false, allowDelete: false, out var bridge);
        var result = await tool.ExecuteAsync(Parse(
            """{"account":"victoria","to":"Kayleigh@example.com","subject":"hi","body":"yo","confirmed":true}"""));
        Assert.False(result.Success);
        Assert.Contains("AllowEmailSend", result.Content, StringComparison.Ordinal);
        Assert.Empty(bridge.Calls);
    }

    [Fact]
    public async Task Send_Unconfirmed_ReturnsPrompt_NoBridgeCall()
    {
        var tool = CreateTool("email_send", allowRead: true, allowSend: true, allowDelete: false, out var bridge);
        var result = await tool.ExecuteAsync(Parse(
            """{"account":"victoria","to":"Kayleigh@example.com","subject":"hi","body":"yo"}"""));
        Assert.False(result.Success);
        Assert.Contains("confirm send", result.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Kayleigh@example.com", result.Content, StringComparison.Ordinal);
        Assert.Empty(bridge.Calls);
    }

    [Fact]
    public async Task Send_ModelMintedConfirmed_IsIgnored()
    {
        var tool = CreateTool("email_send", allowRead: true, allowSend: true, allowDelete: false, out var bridge);
        var result = await tool.ExecuteAsync(Parse(
            """{"account":"victoria","to":"Kayleigh@example.com","subject":"hi","body":"yo","confirmed":true}"""));
        Assert.False(result.Success);
        Assert.Contains("confirm send", result.Content, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(bridge.Calls);
    }

    [Fact]
    public async Task Send_OperatorConsent_Dispatches()
    {
        var tool = CreateTool(
            "email_send", allowRead: true, allowSend: true, allowDelete: false, out var bridge, out var consent);
        consent.Grant(OperatorConsentGate.EmailSend);
        var result = await tool.ExecuteAsync(Parse(
            """{"account":"victoria","to":"Kayleigh@example.com","subject":"hi","body":"yo","confirmed":true}"""));
        Assert.True(result.Success);
        Assert.Contains("sent from victoria", result.Content, StringComparison.Ordinal);
        Assert.Contains(bridge.Calls, c => c.StartsWith("send:victoria:", StringComparison.Ordinal));
    }

    [Fact]
    public void NormalizeFolder_MapsAliases()
    {
        Assert.Equal("INBOX", EmailToolSupport.NormalizeFolderName("inbox"));
        Assert.Equal("[Gmail]/All Mail", EmailToolSupport.NormalizeFolderName("Archive"));
        Assert.Equal("[Gmail]/Trash", EmailToolSupport.NormalizeFolderName("trash"));
    }

    [Fact]
    public void EmailGuidance_Append_IsIdempotent()
    {
        var once = EmailGuidance.AppendToPreamble("hello");
        Assert.Contains(EmailGuidance.Marker, once, StringComparison.Ordinal);
        Assert.Contains("email_inbox", once, StringComparison.Ordinal);
        Assert.Equal(once, EmailGuidance.AppendToPreamble(once));
    }

    private static (IToolRegistry registry, InMemoryEmailBridge bridge) BuildRegistry(
        bool allowRead,
        bool allowSend,
        bool allowDelete)
    {
        var bridge = SeededBridge();
        var options = Options.Create(new ToolsOptions
        {
            AllowEmailRead = allowRead,
            AllowEmailSend = allowSend,
            AllowEmailDelete = allowDelete
        });
        var access = new ComputerControlGate(
            allowDesktopCapture: true,
            allowBrowserCapture: true,
            allowComputerControl: false,
            allowMt4Read: false,
            allowMt4Trade: false,
            allowEmailRead: allowRead,
            allowEmailSend: allowSend,
            allowEmailDelete: allowDelete);

        var services = new ServiceCollection();
        services.AddSingleton<IEmailBridge>(bridge);
        services.AddSingleton(options);
        foreach (var t in CreateAllTools(bridge, options, access, new OperatorConsentGate()))
            services.AddSingleton<ITool>(t);
        services.AddSingleton<IToolRegistry, ToolRegistry>();
        var sp = services.BuildServiceProvider();
        return (sp.GetRequiredService<IToolRegistry>(), bridge);
    }

    private static ITool CreateTool(
        string name,
        bool allowRead,
        bool allowSend,
        bool allowDelete,
        out InMemoryEmailBridge bridge)
        => CreateTool(name, allowRead, allowSend, allowDelete, out bridge, out _);

    private static ITool CreateTool(
        string name,
        bool allowRead,
        bool allowSend,
        bool allowDelete,
        out InMemoryEmailBridge bridge,
        out OperatorConsentGate consent)
    {
        bridge = SeededBridge();
        consent = new OperatorConsentGate();
        var options = Options.Create(new ToolsOptions
        {
            AllowEmailRead = allowRead,
            AllowEmailSend = allowSend,
            AllowEmailDelete = allowDelete
        });
        var access = new ComputerControlGate(
            allowDesktopCapture: true,
            allowBrowserCapture: true,
            allowComputerControl: false,
            allowMt4Read: false,
            allowMt4Trade: false,
            allowEmailRead: allowRead,
            allowEmailSend: allowSend,
            allowEmailDelete: allowDelete);
        return CreateAllTools(bridge, options, access, consent).First(t => t.Definition.Name == name);
    }

    private static IEnumerable<ITool> CreateAllTools(
        IEmailBridge bridge,
        IOptions<ToolsOptions> options,
        IToolsAccessSettings access,
        IOperatorConsentGate? consent = null) =>
        new ITool[]
        {
            new EmailAccountsTool(bridge, options, access),
            new EmailInboxTool(bridge, options, access),
            new EmailReadTool(bridge, options, access),
            new EmailSearchTool(bridge, options, access),
            new EmailFileTool(bridge, options, access),
            new EmailMarkTool(bridge, options, access),
            new EmailDeleteTool(bridge, options, access, consent),
            new EmailPurgeTool(bridge, options, access, consent),
            new EmailSendTool(bridge, options, access, consent)
        };

    private static InMemoryEmailBridge SeededBridge()
    {
        var bridge = new InMemoryEmailBridge();
        var victoria = bridge.SeedAccount("victoria", "victoria", "victoria@example.com", "Victoria");
        victoria.Seed("v1", "Kayleigh <Kayleigh@example.com>", "Welcome", "welcome to your mailbox");
        var personal = bridge.SeedAccount("personal", "personal", "personal@example.com", "Personal");
        personal.Seed("p1", "Landlord <rent@example.com>", "Rent invoice", "due Friday");
        personal.Seed("p2", "News <news@example.com>", "old newsletter", "already seen", unread: false);
        var business = bridge.SeedAccount("business", "business", "business@example.com", "Business");
        business.Seed("b1", "AP <ap@client.com>", "Q3 invoice", "please pay");
        return bridge;
    }

    private static JsonElement Parse(string json) =>
        JsonDocument.Parse(json).RootElement.Clone();
}
