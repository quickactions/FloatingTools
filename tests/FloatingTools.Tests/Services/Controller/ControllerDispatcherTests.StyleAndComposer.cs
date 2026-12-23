using System.Runtime.CompilerServices;
using System.Text.Json;
using FloatingTools.App.Models;
using FloatingTools.App.Services;
using FloatingTools.App.Services.Ai;
using FloatingTools.App.Services.Controller;
using FloatingTools.App.ViewModels;
using FloatingTools.Tests.ViewModels;

namespace FloatingTools.Tests.Services.Controller;

/// <summary>
/// Protocol version 4: the colour style, apart from System, Dark and Light, and Quick Chat's floating
/// composer. The composer runs through the real workspace and the real Quick Chat view model, with a
/// temporary library, synthetic drafts and a provider that only counts.
/// </summary>
public sealed partial class ControllerDispatcherTests
{
    private const string DraftCanary = "synthetic-draft-canary-7431";

    // ------------------------------------------------------------------ the colour style

    [Theory]
    [InlineData(AppAppearanceMode.System)]
    [InlineData(AppAppearanceMode.Dark)]
    [InlineData(AppAppearanceMode.Light)]
    public async Task ColourStyle_ChangesOnlyTheStyle_AndItsInversePutsItBack(AppAppearanceMode mode)
    {
        var world = new World();
        world.Settings.SelectedAppearance = mode;
        var theme = world.AppliedTheme;

        var tint = await world.Run(ControllerOperations.AppearanceSetStyle, new AppearanceStyleArguments(ControllerAppearanceStyle.GraphiteTint));

        Assert.Equal(ControllerStatus.Succeeded, tint.Status);
        Assert.True(tint.Changed);
        Assert.Equal(ControllerPersistence.Saved, tint.Persistence);
        Assert.Equal(ControllerAppearanceStyle.GraphiteTint, tint.State!.AppearanceStyle);
        Assert.Equal(tint.Before! with { AppearanceStyle = ControllerAppearanceStyle.GraphiteTint, ToolOrder = [], History = [] },
            tint.State with { ToolOrder = [], History = [] });
        Assert.Equal(AppAppearanceStyle.GraphiteTint, world.AppSettings.AppearanceStyle);
        Assert.Equal(mode, world.AppSettings.Appearance);
        Assert.Equal(theme, world.AppliedTheme);
        Assert.Equal(new AppearanceStyleArguments(ControllerAppearanceStyle.Slate, ControllerAppearanceStyle.GraphiteTint),
            Arguments<AppearanceStyleArguments>(tint.Inverse!));

        Assert.Equal(ControllerStatus.Succeeded, (await world.RunInverse(tint.Inverse!)).Status);
        Assert.Equal(AppAppearanceStyle.Slate, world.AppSettings.AppearanceStyle);
        Assert.Equal(mode, world.AppSettings.Appearance);
    }

    [Fact]
    public async Task DarkMode_LeavesTheColourStyleAsItIs()
    {
        var world = new World();
        world.Settings.SelectedAppearanceStyle = AppAppearanceStyle.Paper;

        var dark = await world.Run(ControllerOperations.AppearanceSet, new AppearanceArguments(ControllerAppearance.Dark));

        Assert.True(dark.Changed);
        Assert.Equal(ControllerAppearance.Dark, dark.State!.Appearance);
        Assert.Equal(ControllerAppearanceStyle.Paper, dark.State.AppearanceStyle);
        Assert.Equal(AppAppearanceStyle.Paper, world.AppliedStyle);
    }

    [Fact]
    public async Task ColourStyle_ChosenAlready_IsNoChange_AndAStaleInverseIsRefused()
    {
        var world = new World();

        var same = await world.Run(ControllerOperations.AppearanceSetStyle, new AppearanceStyleArguments(ControllerAppearanceStyle.Slate));
        Assert.Equal("no_change", same.Code);
        Assert.False(same.Changed);
        Assert.Null(same.Inverse);

        var tint = await world.Run(ControllerOperations.AppearanceSetStyle, new AppearanceStyleArguments(ControllerAppearanceStyle.GraphiteTint));
        world.Settings.SelectedAppearanceStyle = AppAppearanceStyle.Mono;      // the owner chose another one since
        var stale = await world.RunInverse(tint.Inverse!);
        Assert.Equal(ControllerStatus.Conflict, stale.Status);
        Assert.Equal(AppAppearanceStyle.Mono, world.AppSettings.AppearanceStyle);
    }

    [Fact]
    public async Task ColourStyle_ThatIsNotSaved_OrDoesNotShow_IsNotReportedAsDone()
    {
        var unsaved = new World();
        unsaved.Store.Fail = true;
        var failed = await unsaved.Run(ControllerOperations.AppearanceSetStyle, new AppearanceStyleArguments(ControllerAppearanceStyle.Ink));
        Assert.Equal((ControllerStatus.Failed, "not_saved", false), (failed.Status, failed.Code, failed.Changed));
        Assert.Equal(AppAppearanceStyle.Slate, unsaved.AppliedStyle);

        var unshown = new World { IgnoreStyle = true };
        var notApplied = await unshown.Run(ControllerOperations.AppearanceSetStyle, new AppearanceStyleArguments(ControllerAppearanceStyle.Ink));
        Assert.Equal((ControllerStatus.Failed, "not_applied"), (notApplied.Status, notApplied.Code));
    }

    [Fact]
    public async Task ColourStyle_FollowsTheSettingsPermission()
    {
        var denied = WorkspaceWorld();
        denied.Permissions.Set(ControllerPermissionCategory.SettingsChange, ControllerPermissionPolicy.Deny);
        var refused = await denied.Run(ControllerOperations.AppearanceSetStyle, new AppearanceStyleArguments(ControllerAppearanceStyle.GraphiteTint), AiMenu);
        Assert.Equal((ControllerStatus.Denied, "permission_denied"), (refused.Status, refused.Code));
        Assert.Equal(AppAppearanceStyle.Slate, denied.AppSettings.AppearanceStyle);

        var asks = WorkspaceWorld();
        asks.Permissions.Set(ControllerPermissionCategory.SettingsChange, ControllerPermissionPolicy.Ask);
        var asked = AnswerApprovals(asks, ControllerApprovalAnswer.AllowOnce);
        using (OwnerInstruction(asks))
            Assert.Equal(ControllerStatus.Succeeded,
                (await asks.Run(ControllerOperations.AppearanceSetStyle, new AppearanceStyleArguments(ControllerAppearanceStyle.GraphiteTint), AiMenu)).Status);
        var item = Assert.Single(Assert.Single(asked).Items);
        Assert.Contains("Graphite Tint", item.English);
        Assert.Contains("גרפיט צבעוני", item.Hebrew);
    }

    [Fact]
    public async Task Capabilities_NameEveryColourStyle_AndBothNewOperations()
    {
        var response = await WorkspaceWorld().Run(ControllerOperations.CapabilitiesRead, new EmptyArguments());

        var data = response.Data!.Value.Deserialize<ControllerCapabilitiesData>(ControllerProtocol.Json)!;
        Assert.Equal(["slate", "paper", "ink", "mono", "graphite_tint"],
            response.Data!.Value.GetProperty("appearance_styles").EnumerateArray().Select(style => style.GetString()));
        // Every style Settings offers can be named from here.
        Assert.Equal(new World().Settings.AppearanceStyleChoices.Select(choice => choice.Value.ToString()),
            data.AppearanceStyles.Select(style => style.ToString()));
        Assert.Equal(ControllerPermissionCategory.SettingsChange, data.Operations.Single(o => o.Operation == ControllerOperations.AppearanceSetStyle).Category);
        Assert.Equal(ControllerPermissionCategory.AppControl, data.Operations.Single(o => o.Operation == ControllerOperations.QuickChatFloatComposer).Category);
    }

    // ------------------------------------------------------------------ the floating composer

    [Fact]
    public async Task FloatingComposer_Opens_SendsNothing_AndTheAnswerHasNothingOfTheDraft()
    {
        using var chat = new FloatingChat();
        await chat.ViewModel.InitializeAsync();
        chat.ViewModel.DraftText = DraftCanary;
        var (world, _) = await RealWorkspaceWorldAsync(quickChat: chat.ViewModel, isFloatingComposerShown: () => chat.ViewModel.IsComposerDetached);

        var opened = await world.Run(ControllerOperations.QuickChatFloatComposer, new EmptyArguments(), AiMenu);

        Assert.Equal(ControllerStatus.Succeeded, opened.Status);
        Assert.True(opened.Changed);
        Assert.False(opened.Before!.ComposerFloating);
        Assert.True(opened.State!.ComposerFloating);
        Assert.Equal(ControllerPersistence.NotApplicable, opened.Persistence);
        Assert.Null(opened.Inverse);
        Assert.Equal(DraftCanary, chat.ViewModel.DetachedComposer!.ActiveDraft!.Text);
        Assert.Equal(0, chat.Provider.Calls);
        Assert.Empty(chat.ViewModel.Conversations);
        Assert.DoesNotContain(DraftCanary, JsonSerializer.Serialize(opened, ControllerProtocol.Json));

        var state = await world.Run(ControllerOperations.StateRead, new EmptyArguments(), AiMenu);
        Assert.DoesNotContain(DraftCanary, JsonSerializer.Serialize(state, ControllerProtocol.Json));
    }

    [Fact]
    public async Task FloatingComposer_OpenAlready_IsUnfoldedAndFocused_WithItsDraftsAsTheyWere()
    {
        using var chat = new FloatingChat();
        await chat.ViewModel.InitializeAsync();
        chat.ViewModel.DraftText = DraftCanary;
        var (world, _) = await RealWorkspaceWorldAsync(quickChat: chat.ViewModel, isFloatingComposerShown: () => chat.ViewModel.IsComposerDetached);
        await world.Run(ControllerOperations.QuickChatFloatComposer, new EmptyArguments(), AiMenu);
        var composer = chat.ViewModel.DetachedComposer!;
        var focused = 0;
        composer.FocusRequested += (_, _) => focused++;

        var again = await world.Run(ControllerOperations.QuickChatFloatComposer, new EmptyArguments(), AiMenu);
        Assert.Equal((ControllerStatus.Succeeded, "no_change", false), (again.Status, again.Code, again.Changed));
        Assert.Equal(1, focused);

        composer.ToggleCollapsedCommand.Execute(null);
        await world.Run(ControllerOperations.QuickChatFloatComposer, new EmptyArguments(), AiMenu);
        Assert.False(composer.IsCollapsed);
        Assert.Equal(2, focused);
        Assert.Same(composer, chat.ViewModel.DetachedComposer);
        Assert.Equal(DraftCanary, Assert.Single(composer.Drafts).Text);
        Assert.Equal(0, chat.Provider.Calls);
    }

    [Fact]
    public async Task FloatingComposer_BeforeQuickChatWasEverOpened_LoadsItFirst()
    {
        using var chat = new FloatingChat();
        var (world, _) = await RealWorkspaceWorldAsync(quickChat: chat.ViewModel, isFloatingComposerShown: () => chat.ViewModel.IsComposerDetached);

        var opened = await world.Run(ControllerOperations.QuickChatFloatComposer, new EmptyArguments(), AiMenu);

        Assert.Equal(ControllerStatus.Succeeded, opened.Status);
        Assert.True(chat.ViewModel.IsComposerDetached);
    }

    [Fact]
    public async Task FloatingComposer_WithAnImageAttached_StaysInThePanel_AndSaysWhy()
    {
        using var chat = new FloatingChat();
        await chat.ViewModel.InitializeAsync();
        chat.ViewModel.DraftText = DraftCanary;
        await chat.ViewModel.AttachClipboardImageCommand.ExecuteAsync(null);
        Assert.True(chat.ViewModel.HasPendingAttachments);
        var (world, _) = await RealWorkspaceWorldAsync(quickChat: chat.ViewModel, isFloatingComposerShown: () => chat.ViewModel.IsComposerDetached);

        var refused = await world.Run(ControllerOperations.QuickChatFloatComposer, new EmptyArguments(), AiMenu);

        Assert.Equal((ControllerStatus.Unavailable, "composer_has_images", false), (refused.Status, refused.Code, refused.Changed));
        Assert.False(chat.ViewModel.IsComposerDetached);
        Assert.Equal(DraftCanary, chat.ViewModel.DraftText);
        Assert.Single(chat.ViewModel.PendingAttachments);
        Assert.DoesNotContain(DraftCanary, JsonSerializer.Serialize(refused, ControllerProtocol.Json));
    }

    [Fact]
    public async Task FloatingComposer_WhoseWindowNeverShows_IsNotReportedAsOpen()
    {
        using var chat = new FloatingChat();
        var (world, _) = await RealWorkspaceWorldAsync(quickChat: chat.ViewModel, isFloatingComposerShown: () => false,
            settle: TimeSpan.FromMilliseconds(60));

        var opened = await world.Run(ControllerOperations.QuickChatFloatComposer, new EmptyArguments(), AiMenu);

        Assert.Equal((ControllerStatus.Failed, "not_shown"), (opened.Status, opened.Code));
        Assert.False(opened.State!.ComposerFloating);
    }

    [Fact]
    public async Task FloatingComposer_IsRefused_WhileFloatingToolsIsHidden_OrTheOwnerDeniesAppControl()
    {
        using var chat = new FloatingChat();
        var (world, _) = await RealWorkspaceWorldAsync(quickChat: chat.ViewModel, isFloatingComposerShown: () => chat.ViewModel.IsComposerDetached);
        world.Window.Hidden = true;
        var hidden = await world.Run(ControllerOperations.QuickChatFloatComposer, new EmptyArguments(), AiMenu);
        Assert.Equal((ControllerStatus.Unavailable, "app_hidden"), (hidden.Status, hidden.Code));

        world.Window.Hidden = false;
        world.Permissions.Set(ControllerPermissionCategory.AppControl, ControllerPermissionPolicy.Deny);
        var denied = await world.Run(ControllerOperations.QuickChatFloatComposer, new EmptyArguments(), AiMenu);
        Assert.Equal((ControllerStatus.Denied, "permission_denied"), (denied.Status, denied.Code));
        Assert.False(chat.ViewModel.IsComposerDetached);
    }

    public enum Withdrawn { ControlOff, PermissionDenied, NotWithdrawn }

    /// <summary>
    /// Detaching first saves that the panel's draft is empty. The owner withdraws the permission while that
    /// save waits: the composer must not leave the panel, and nothing of the draft may be lost.
    /// </summary>
    [Theory]
    [InlineData(Withdrawn.ControlOff)]
    [InlineData(Withdrawn.PermissionDenied)]
    [InlineData(Withdrawn.NotWithdrawn)]
    public async Task FloatingComposer_WhenAccessIsWithdrawnWhileTheDraftIsBeingSaved_StaysInThePanel(Withdrawn withdrawn)
    {
        using var chat = new FloatingChat();
        await chat.ViewModel.InitializeAsync();
        chat.ViewModel.DraftText = "Synthetic question";
        await chat.ViewModel.SendCommand.ExecuteAsync(null);
        await chat.Session.SaveDraftAsync(DraftCanary);
        chat.ViewModel.DraftText = DraftCanary;
        var calls = chat.Provider.Calls;
        var detached = 0;
        chat.ViewModel.ComposerDetached += (_, _) => detached++;
        var (world, _) = await RealWorkspaceWorldAsync(quickChat: chat.ViewModel, isFloatingComposerShown: () => chat.ViewModel.IsComposerDetached);
        chat.Library.HoldNextWrite();

        var running = world.Run(ControllerOperations.QuickChatFloatComposer, new EmptyArguments(), AiMenu);
        await chat.Library.Waiting.Task;
        if (withdrawn == Withdrawn.ControlOff) world.Enabled = false;
        if (withdrawn == Withdrawn.PermissionDenied)
            world.Permissions.Set(ControllerPermissionCategory.AppControl, ControllerPermissionPolicy.Deny);
        chat.Library.Release();
        var response = await running;

        Assert.DoesNotContain(DraftCanary, JsonSerializer.Serialize(response, ControllerProtocol.Json));
        Assert.Equal(calls, chat.Provider.Calls);
        if (withdrawn == Withdrawn.NotWithdrawn)
        {
            Assert.Equal((ControllerStatus.Succeeded, true, 1), (response.Status, response.Changed, detached));
            Assert.Equal(DraftCanary, chat.ViewModel.DetachedComposer!.ActiveDraft!.Text);
            return;
        }

        // The answer every step gives when its authority ends while it waits.
        Assert.Equal((ControllerStatus.Failed, "cancelled", false), (response.Status, response.Code, response.Changed));
        Assert.Equal(0, detached);
        Assert.False(chat.ViewModel.IsComposerDetached);
        Assert.Equal(DraftCanary, chat.ViewModel.DraftText);
        Assert.Equal(DraftCanary, chat.Session.CurrentDraft);

        // The owner's own button is not the Controller's to refuse.
        await chat.ViewModel.DetachComposerCommand.ExecuteAsync(null);
        Assert.Equal(1, detached);
        Assert.Equal(DraftCanary, chat.ViewModel.DetachedComposer!.ActiveDraft!.Text);
    }

    [Fact]
    public async Task FloatingComposer_WhoseDraftCannotBeSaved_StaysInThePanel_AndIsNotReportedAsOpen()
    {
        using var chat = new FloatingChat();
        await chat.ViewModel.InitializeAsync();
        chat.ViewModel.DraftText = "Synthetic question";
        await chat.ViewModel.SendCommand.ExecuteAsync(null);
        await chat.Session.SaveDraftAsync(DraftCanary);
        chat.ViewModel.DraftText = DraftCanary;
        var (world, _) = await RealWorkspaceWorldAsync(quickChat: chat.ViewModel, isFloatingComposerShown: () => chat.ViewModel.IsComposerDetached);
        chat.Library.FailIndex = true;

        var refused = await world.Run(ControllerOperations.QuickChatFloatComposer, new EmptyArguments(), AiMenu);

        Assert.Equal((ControllerStatus.Unavailable, "composer_unavailable", false), (refused.Status, refused.Code, refused.Changed));
        Assert.False(chat.ViewModel.IsComposerDetached);
        Assert.Equal(DraftCanary, chat.ViewModel.DraftText);
    }

    /// <summary>The real Quick Chat view model over a temporary library, with a provider that only counts.</summary>
    private sealed class FloatingChat : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "FloatingTools.Tests", Guid.NewGuid().ToString("N"));

        public FloatingChat()
        {
            Directory.CreateDirectory(_directory);
            var images = new LocalQuickChatImageStore(Path.Combine(_directory, "quickchat-assets"));
            Library = new ScriptedQuickChatLibrary(new JsonQuickChatLibrary(Path.Combine(_directory, JsonQuickChatStore.StorageFileName)));
            Session = new ActiveQuickChatConversation(Library, Provider, images, publishInterval: TimeSpan.Zero);
            ViewModel = new QuickChatViewModel(
                Session,
                images,
                clipboardImageProvider: new OneImage(),
                dispatcher: new SameThread());
        }

        public CountingProvider Provider { get; } = new();
        public ScriptedQuickChatLibrary Library { get; }
        public ActiveQuickChatConversation Session { get; }
        public QuickChatViewModel ViewModel { get; }

        public void Dispose()
        {
            try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
        }
    }

    private sealed class OneImage : IClipboardImageProvider
    {
        public byte[]? GetPngImage() => TestImages.Png(24, 12, 1);
    }

    private sealed class SameThread : IUiDispatcher
    {
        public bool CheckAccess() => true;
        public void Invoke(Action action) => action();
    }

    private sealed class CountingProvider : IQuickChatAiService
    {
        public int Calls { get; private set; }

        public async IAsyncEnumerable<QuickChatStreamEvent> StreamResponseAsync(
            QuickChatConversationState conversation, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Calls++;
            await Task.Yield();
            yield return new QuickChatStreamEvent(QuickChatStreamEventKind.Completed);
        }

        public Task<string> GetResponseAsync(QuickChatConversationState conversation, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
