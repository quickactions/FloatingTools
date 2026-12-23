using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.Services.Operations;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>
/// Private-content canaries against the Controller endpoint (what AI Menu, and so its AI provider,
/// can receive from FloatingTools). Every note body, other note title, calendar entry, conversation
/// message and credential in the workspace is a synthetic canary; no answer to any read, discovery,
/// local action or plan may carry one, a standing "Always allow" never opens content, and the
/// content reads stay unavailable. Synthetic data only.
/// </summary>
public sealed partial class ControllerDispatcherTests
{
    private const string NoteBodyCanary = "CANARY-note-body-7f3a";
    private const string OtherTitleCanary = "CANARY-other-note-title-51c2";
    private const string CalendarCanary = "CANARY-calendar-entry-a9d0";
    private const string TranscriptCanary = "CANARY-controller-transcript-2b77";
    private const string KeyCanary = "sk-CANARY-key-0e61";

    private static readonly string[] Canaries = [NoteBodyCanary, OtherTitleCanary, CalendarCanary, TranscriptCanary, KeyCanary];

    private static void AssertNoCanary(ControllerResponse response, string what)
    {
        var json = JsonSerializer.Serialize(response, ControllerProtocol.Json);
        foreach (var canary in Canaries) Assert.False(json.Contains(canary, StringComparison.Ordinal), $"{what} disclosed {canary}: {json}");
    }

    [Fact]
    public async Task StateDiscoveryAndSettingsReads_NeverCarryPrivateContent()
    {
        var workspace = new CanaryWorkspace();
        var world = new World { Workspace = workspace };

        foreach (var (operation, arguments) in new (string, object)[]
        {
            (ControllerOperations.Hello, new EmptyArguments()),
            (ControllerOperations.StateRead, new EmptyArguments()),
            (ControllerOperations.CapabilitiesRead, new EmptyArguments()),
            (ControllerOperations.SettingsRead, new SettingsReadArguments(ControllerSettingsTopic.Languages)),
            (ControllerOperations.SettingsRead, new SettingsReadArguments(ControllerSettingsTopic.Shortcuts)),
            (ControllerOperations.SettingsRead, new SettingsReadArguments(ControllerSettingsTopic.AiModels)),
        })
        {
            AssertNoCanary(await world.Run(operation, arguments, AiMenu), operation);
        }

        Assert.Equal(0, workspace.ContentReads);
    }

    /// <summary>Opening a note, the calendar or a chat shows it in FloatingTools; nothing of it is answered.</summary>
    [Fact]
    public async Task OpeningAToolOrAnItem_DisclosesNothingOfItsContent()
    {
        var workspace = new CanaryWorkspace();
        var world = new World { Workspace = workspace };
        using var instruction = OwnerInstruction(world);

        foreach (var (operation, arguments) in new (string, object)[]
        {
            (ControllerOperations.Activate, new ActivateArguments(ControllerTool.Notes)),
            (ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.Title, "Plan")),
            (ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.LastOpened)),
            (ControllerOperations.Activate, new ActivateArguments(ControllerTool.Calendar)),
            (ControllerOperations.CalendarShowDate, new DateArguments("2026-12-07")),
            (ControllerOperations.Activate, new ActivateArguments(ControllerTool.QuickChat)),
            (ControllerOperations.Activate, new ActivateArguments(ControllerTool.Translation)),
            // A title that matches several notes, and one that matches none: neither names a title.
            (ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.Title, "CANARY")),
            (ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.Title, "missing")),
            // Copying the conversation stays on this computer (the clipboard); the answer has no text.
            (ControllerOperations.ConversationCopy, new ConversationArguments(ControllerConversationScope.All)),
        })
        {
            AssertNoCanary(await world.Run(operation, arguments, AiMenu), operation);
        }

        Assert.Equal(PlanNote, workspace.Opened);
        Assert.Equal(0, workspace.ContentReads);
    }

    /// <summary>
    /// notes.read and calendar.read stay unavailable: refused before anything is read, whatever the
    /// owner's standing choices, inside the owner's own instruction or in a plan.
    /// </summary>
    [Fact]
    public async Task ContentReads_StayUnavailable_EvenWithStandingPermissions_AndInsideAPlan()
    {
        var workspace = new CanaryWorkspace();
        var world = new World { Workspace = workspace };
        // Every category the owner can set to Allow, set to Allow, and always-allowed for this AI Menu.
        foreach (var category in ControllerPermissions.Categories.Where(world.Permissions.CanAlwaysAllow))
            world.Permissions.Set(category, ControllerPermissionPolicy.Allow);
        world.Permissions.AlwaysAllow(ControllerPermissions.Categories, AiMenu.ImagePath);
        Assert.False(world.Permissions.Set(ControllerPermissionCategory.ContentDisclosure, ControllerPermissionPolicy.Allow));
        using var instruction = OwnerInstruction(world);
        AnswerApprovals(world, ControllerApprovalAnswer.AllowOnce);

        var note = await world.Run(ControllerOperations.NotesRead, new NoteTargetArguments(ControllerNoteTarget.LastOpened), AiMenu);
        var calendar = await world.Run(ControllerOperations.CalendarRead, new CalendarRangeArguments("2026-12-01", "2026-12-31"), AiMenu);
        var plan = await world.RunBatch(new ParsedBatch(
            [new ParsedControllerRequest("plan-1", ControllerOperations.NotesRead, new NoteTargetArguments(ControllerNoteTarget.LastOpened))], null), AiMenu);

        Assert.Equal(ControllerStatus.Denied, note.Status);
        Assert.Equal(ControllerStatus.Denied, calendar.Status);
        Assert.NotEqual(ControllerStatus.Succeeded, plan.Status);
        foreach (var response in new[] { note, calendar, plan }) AssertNoCanary(response, response.Code ?? "?");
        Assert.Equal(0, workspace.ContentReads);
    }

    [Fact]
    public async Task WithoutTheOwnersInstruction_EvenLocalContentOperationsAreRefused()
    {
        var workspace = new CanaryWorkspace();
        var world = new World { Workspace = workspace };

        var open = await world.Run(ControllerOperations.NotesOpen, new NoteTargetArguments(ControllerNoteTarget.LastOpened), AiMenu);
        var copy = await world.Run(ControllerOperations.ConversationCopy, new ConversationArguments(ControllerConversationScope.All), AiMenu);

        Assert.Equal(ControllerStatus.Denied, open.Status);
        Assert.Equal(ControllerStatus.Denied, copy.Status);
        Assert.Null(workspace.Opened);
        Assert.Empty(workspace.Copied);
        AssertNoCanary(open, "notes.open");
        AssertNoCanary(copy, "conversation.copy");
    }

    /// <summary>
    /// Codex review H1: a data-root override is not data isolation (it can name the owner's own
    /// folder), so nothing in production may turn content disclosure on. The permissions FloatingTools
    /// builds offer no content disclosure, and the reads are refused before any note is looked up.
    /// </summary>
    [Fact]
    public async Task ProductionPermissions_NeverMakeNoteOrCalendarReadingAvailable()
    {
        var permissions = new ControllerPermissions(new ControllerSettings(), () => { });
        Assert.False(permissions.ContentDisclosureAvailable);
        Assert.Equal(ControllerPermissionPolicy.Unavailable, permissions.PolicyFor(ControllerPermissionCategory.ContentDisclosure));
        Assert.Empty(permissions.Choices(ControllerPermissionCategory.ContentDisclosure));
        Assert.False(permissions.Set(ControllerPermissionCategory.ContentDisclosure, ControllerPermissionPolicy.Ask));
        permissions.AlwaysAllow([ControllerPermissionCategory.ContentDisclosure], @"C:\AiMenu\AiMenu.App.exe");
        Assert.Equal(ControllerPermissionPolicy.Unavailable, permissions.PolicyFor(ControllerPermissionCategory.ContentDisclosure));

        var workspace = new CanaryWorkspace();
        var world = new World { Workspace = workspace };
        using var instruction = world.Instruction.Begin();
        world.Instruction.IdentifyServer(AiMenu.ProcessId, AiMenu.ImagePath);
        var note = await world.Run(ControllerOperations.NotesRead, new NoteTargetArguments(ControllerNoteTarget.Title, "Canary plan"), AiMenu);
        var calendar = await world.Run(ControllerOperations.CalendarRead, new CalendarRangeArguments("2026-12-01", "2026-12-07"), AiMenu);

        Assert.Equal("stage_gated", note.Code);
        Assert.Equal("stage_gated", calendar.Code);
        Assert.Equal(0, workspace.ContentReads);
        AssertNoCanary(note, "notes.read");
        AssertNoCanary(calendar, "calendar.read");
    }

    /// <summary>No setting, environment variable or data folder can reach the stage gate: only the internal constructor (tests).</summary>
    [Fact]
    public void NothingInFloatingTools_CanTurnContentDisclosureOn()
    {
        var constructors = typeof(ControllerPermissions).GetConstructors();
        var only = Assert.Single(constructors);
        Assert.Equal([typeof(ControllerSettings), typeof(Action)], only.GetParameters().Select(parameter => parameter.ParameterType));

        var source = Path.Combine(RepositoryRootForContentGate(), "src");
        foreach (var file in Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
                     .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("FLOATINGTOOLS_CONTROLLER_STAGE", text, StringComparison.Ordinal);
            Assert.DoesNotContain("content-preview", text, StringComparison.Ordinal);
            Assert.DoesNotContain("contentDisclosureAvailable: true", text, StringComparison.Ordinal);
        }

        var app = File.ReadAllText(Path.Combine(source, "FloatingTools.App", "App.xaml.cs"));
        Assert.Contains("new ControllerPermissions(settings.Controller, coordinator.RequestSettingsSave);", app, StringComparison.Ordinal);
    }

    private static string RepositoryRootForContentGate()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FloatingTools.slnx")) && !Directory.Exists(Path.Combine(directory.FullName, ".git")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    private static readonly Guid PlanNote = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    private sealed class CanaryWorkspace : IControllerWorkspace
    {
        private readonly (Guid Id, string Title)[] _notes =
        [
            (PlanNote, "Plan"),
            (Guid.NewGuid(), OtherTitleCanary + " one"),
            (Guid.NewGuid(), OtherTitleCanary + " two"),
        ];

        public int ContentReads { get; private set; }
        public Guid? Opened { get; private set; }
        public List<string> Copied { get; } = [];

        public Task<OperationResult<bool>> OpenPageAsync(ControllerPage page, ControllerStepAuthority authority) => Task.FromResult(OperationResult<bool>.Success(true));
        public ControllerLanguagesData Languages() => new(ControllerLanguage.English, "he", "en", "he", false, true);
        public IReadOnlyList<ControllerShortcutData> Shortcuts() => [new("tool.notes", "tools", "global", "Open Notes", "Ctrl+Alt+1", false, false, true)];

        public ControllerAiData AiModels() => new(
            [new ControllerAiRouteData("translation", "openai", "gpt-6-luna", true)],
            [new ControllerAiProviderData("openai", "OpenAI", HasKey: KeyCanary.Length > 0)]);

        public string? ShortcutKeys(string id) => id == "tool.notes" ? "Ctrl+Alt+1" : null;
        public OperationResult<bool> SetShortcut(string id, string? keys) => OperationResult<bool>.Success(true);

        public OperationResult<NoteHandoffTarget> FindNote(ControllerNoteTarget target, string? title) => target == ControllerNoteTarget.LastOpened
            ? OperationResult<NoteHandoffTarget>.Success(new NoteHandoffTarget(PlanNote, "Plan"))
            : ControllerNoteMatch.Find(_notes, title ?? string.Empty);

        public Task<OperationResult<bool>> OpenNoteAsync(Guid id, ControllerStepAuthority authority)
        {
            Opened = id;
            return Task.FromResult(OperationResult<bool>.Success(true));
        }

        public Task<OperationResult<Guid>> CreateNoteAsync(string? text, ControllerStepAuthority authority) => Task.FromResult(OperationResult<Guid>.Success(Guid.NewGuid()));
        public Task<OperationResult<Guid>> AppendToNoteAsync(Guid id, string text, ControllerStepAuthority authority) => Task.FromResult(OperationResult<Guid>.Success(id));

        public ControllerNoteData ReadNote(Guid id, int maximumCharacters)
        {
            ContentReads++;
            return new ControllerNoteData("Plan", NoteBodyCanary, false);
        }

        public Task<OperationResult<bool>> ShowCalendarDateAsync(DateOnly date, ControllerStepAuthority authority) => Task.FromResult(OperationResult<bool>.Success(true));
        public ControllerPage? CurrentPage() => null;
        public Task<OperationResult<ControllerAddedItem>> AddCalendarEventAsync(DateOnly date, string text, ControllerStepAuthority authority) =>
            Task.FromResult(OperationResult<ControllerAddedItem>.Success(new ControllerAddedItem(Guid.NewGuid(), null)));

        public ControllerCalendarData ReadCalendar
(DateOnly from, DateOnly to, int maximumEvents)
        {
            ContentReads++;
            return new ControllerCalendarData([new ControllerEventData("2026-12-07", CalendarCanary)], false);
        }

        public Task<OperationResult<Guid>> NewChatAsync(ControllerStepAuthority authority) => Task.FromResult(OperationResult<Guid>.Success(Guid.NewGuid()));
        public bool IsComposerFloating() => false;
        public Task<OperationResult<bool>> FloatComposerAsync(ControllerStepAuthority authority) => Task.FromResult(OperationResult<bool>.Success(true));
        public Task<OperationResult<bool>> DraftChatAsync(string text, ControllerStepAuthority authority) => Task.FromResult(OperationResult<bool>.Success(true));
        public Task<OperationResult<bool>> PrepareTranslationAsync(string text, ControllerStepAuthority authority) => Task.FromResult(OperationResult<bool>.Success(true));
        public Task<OperationResult<ControllerTranslation>> TranslateAsync(string text, string? language, ControllerRouteBinding? approvedRoute, ControllerStepAuthority authority) =>
            Task.FromResult(OperationResult<ControllerTranslation>.Success(new ControllerTranslation("x")));

        public OperationResult<bool> StartTextCapture() => OperationResult<bool>.Success(true);

        public ControllerTranscript? Transcript(ControllerConversationScope scope) =>
            new(2, "Me: " + TranscriptCanary, "**Me:** " + TranscriptCanary);

        public OperationResult<bool> CopyTranscript(ControllerTranscript transcript)
        {
            Copied.Add(transcript.PlainText);
            return OperationResult<bool>.Success(true);
        }

        public Task<OperationResult<Guid>> TranscriptToNoteAsync(ControllerTranscript transcript, Guid? noteId, ControllerStepAuthority authority) =>
            Task.FromResult(OperationResult<Guid>.Success(noteId ?? Guid.NewGuid()));
    }
}
