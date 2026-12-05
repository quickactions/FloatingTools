using FloatingTools.App.Models;

namespace FloatingTools.App.Services.Controller;

/// <summary>The process on the other end of a Controller connection, as Windows reports it (0 when unknown).</summary>
public sealed record ControllerPeer(int ProcessId, string? ImagePath)
{
    public static ControllerPeer Unknown { get; } = new(0, null);
}

/// <summary>
/// The owner's policy for each kind of Controller operation (docs/controller-permissions.md),
/// saved with FloatingTools' settings and changed only from FloatingTools' own UI: Settings →
/// AI Menu control, or the owner's answer to an approval in the Controller tool. Nothing that
/// arrives over the pipe can change it.
///
/// Content disclosure (giving note or calendar text to AI Menu, and so to its AI provider) stays
/// unavailable until its real-provider evaluation has passed; destructive operations are never
/// available from the Controller. Sending text to a provider can be allowed per request only.
/// </summary>
public sealed class ControllerPermissions
{
    private readonly ControllerSettings _settings;
    private readonly Action _save;

    public ControllerPermissions(ControllerSettings settings, Action save, bool contentDisclosureAvailable = false)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _save = save ?? throw new ArgumentNullException(nameof(save));
        ContentDisclosureAvailable = contentDisclosureAvailable;
    }

    /// <summary>The stage gate for content disclosure (only isolated test fixtures turn it on).</summary>
    public bool ContentDisclosureAvailable { get; }

    /// <summary>Environment switch for synthetic fixtures; never set by FloatingTools itself.</summary>
    public const string StageVariable = "FLOATINGTOOLS_CONTROLLER_STAGE";

    public static bool StageAllowsContentDisclosure() =>
        string.Equals(Environment.GetEnvironmentVariable(StageVariable), "content-preview", StringComparison.Ordinal);

    public event EventHandler? Changed;

    public static IReadOnlyList<ControllerPermissionCategory> Categories { get; } = Enum.GetValues<ControllerPermissionCategory>();

    /// <summary>Operations of these categories run only during the owner's own instruction from the Controller tool.</summary>
    public static bool NeedsInstruction(ControllerPermissionCategory category) =>
        category is ControllerPermissionCategory.LocalContent or ControllerPermissionCategory.ItemCreate
            or ControllerPermissionCategory.ExternalSend or ControllerPermissionCategory.ContentDisclosure
            or ControllerPermissionCategory.Destructive;

    public static ControllerPermissionPolicy Default(ControllerPermissionCategory category) => category switch
    {
        ControllerPermissionCategory.AppControl or ControllerPermissionCategory.SettingsRead
            or ControllerPermissionCategory.SettingsChange or ControllerPermissionCategory.LocalContent => ControllerPermissionPolicy.Allow,
        ControllerPermissionCategory.Destructive => ControllerPermissionPolicy.Unavailable,
        _ => ControllerPermissionPolicy.Ask,
    };

    /// <summary>The policies the owner can choose for a category (empty: it cannot be changed).</summary>
    public IReadOnlyList<ControllerPermissionPolicy> Choices(ControllerPermissionCategory category) => category switch
    {
        ControllerPermissionCategory.Destructive => [],
        ControllerPermissionCategory.ContentDisclosure when !ContentDisclosureAvailable => [],
        // Every send is approved on its own until the real-provider evaluation has passed.
        ControllerPermissionCategory.ExternalSend => [ControllerPermissionPolicy.Ask, ControllerPermissionPolicy.Deny],
        ControllerPermissionCategory.ContentDisclosure => [ControllerPermissionPolicy.Ask, ControllerPermissionPolicy.Deny],
        _ => [ControllerPermissionPolicy.Allow, ControllerPermissionPolicy.Ask, ControllerPermissionPolicy.Deny],
    };

    /// <summary>Whether "Always allow" may be offered for the category in an approval.</summary>
    public bool CanAlwaysAllow(ControllerPermissionCategory category) => Choices(category).Contains(ControllerPermissionPolicy.Allow);

    /// <summary>The policy in force: the owner's choice when it is one of the category's choices, else its default.</summary>
    public ControllerPermissionPolicy PolicyFor(ControllerPermissionCategory category)
    {
        var choices = Choices(category);
        if (choices.Count == 0) return ControllerPermissionPolicy.Unavailable;
        return _settings.Permissions is { } saved && saved.TryGetValue(Key(category), out var text)
               && Enum.TryParse<ControllerPermissionPolicy>(text, ignoreCase: false, out var policy) && choices.Contains(policy)
            ? policy
            : choices.Contains(Default(category)) ? Default(category) : choices[0];
    }

    /// <summary>
    /// Whether an operation of the category may run now without asking. Always-allow for an
    /// instruction-bound category belongs to the AI Menu program it was granted to: another
    /// program (another path) is asked again.
    /// </summary>
    public bool AllowsWithoutAsking(ControllerPermissionCategory category, string? clientPath)
    {
        if (PolicyFor(category) != ControllerPermissionPolicy.Allow) return false;
        if (!NeedsInstruction(category)) return true;
        return _settings.AlwaysAllowClientPath is not { } bound
               || clientPath is not null && string.Equals(bound, clientPath, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The owner's choice in Settings. False when the category does not offer it.</summary>
    public bool Set(ControllerPermissionCategory category, ControllerPermissionPolicy policy)
    {
        if (!Choices(category).Contains(policy)) return false;
        if (PolicyFor(category) == policy) return true;
        var next = new Dictionary<string, string>(_settings.Permissions ?? [], StringComparer.Ordinal) { [Key(category)] = policy.ToString() };
        _settings.Permissions = next;
        _save();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>The owner's "Always allow" in an approval: the categories, for this AI Menu program.</summary>
    public void AlwaysAllow(IEnumerable<ControllerPermissionCategory> categories, string? clientPath)
    {
        var next = new Dictionary<string, string>(_settings.Permissions ?? [], StringComparer.Ordinal);
        var any = false;
        foreach (var category in categories.Distinct().Where(CanAlwaysAllow))
        {
            next[Key(category)] = nameof(ControllerPermissionPolicy.Allow);
            any = true;
        }

        if (!any) return;
        _settings.Permissions = next;
        if (clientPath is not null) _settings.AlwaysAllowClientPath = clientPath;
        _save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Every category back to its default (Settings → Reset permissions); the bound AI Menu is forgotten.</summary>
    public void ResetAll()
    {
        if (_settings.Permissions is null && _settings.AlwaysAllowClientPath is null) return;
        _settings.Permissions = null;
        _settings.AlwaysAllowClientPath = null;
        _save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The AI Menu program always-allowed categories belong to (null: the first one used).</summary>
    public string? BoundClientPath => _settings.AlwaysAllowClientPath;

    private static string Key(ControllerPermissionCategory category) => category.ToString();
}

/// <summary>
/// Whether the owner's own instruction is being carried out right now, and by which AI Menu
/// process. The Controller tool begins it when the owner sends an instruction (typed or chosen
/// in FloatingTools' own UI); the assistant client names the process that answers that
/// instruction, as Windows reports the pipe server. Instruction-bound operations run only for
/// a request from that same process while the instruction lasts.
/// </summary>
public sealed class ControllerInstructionScope
{
    private readonly object _gate = new();
    private int _depth;
    private int _serverProcessId;
    private string? _serverPath;

    public IDisposable Begin()
    {
        lock (_gate)
        {
            _depth++;
            _serverProcessId = 0;
            _serverPath = null;
        }

        return new End(this);
    }

    /// <summary>Called by the assistant client once it is connected for the instruction (first identity wins).</summary>
    public void IdentifyServer(int processId, string? imagePath)
    {
        lock (_gate)
        {
            if (_depth == 0 || _serverProcessId != 0 || processId <= 0) return;
            _serverProcessId = processId;
            _serverPath = imagePath;
        }
    }

    public bool IsActive
    {
        get { lock (_gate) return _depth > 0; }
    }

    /// <summary>The AI Menu program carrying out the instruction (null when none or unknown).</summary>
    public string? ServerPath
    {
        get { lock (_gate) return _depth > 0 ? _serverPath : null; }
    }

    /// <summary>Whether a request from <paramref name="peer"/> belongs to the owner's running instruction.</summary>
    public bool Covers(ControllerPeer? peer)
    {
        lock (_gate) return _depth > 0 && _serverProcessId > 0 && peer is { ProcessId: > 0 } && peer.ProcessId == _serverProcessId;
    }

    private sealed class End(ControllerInstructionScope scope) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            lock (scope._gate)
            {
                scope._depth = Math.Max(0, scope._depth - 1);
                if (scope._depth == 0)
                {
                    scope._serverProcessId = 0;
                    scope._serverPath = null;
                }
            }
        }
    }
}

/// <summary>One operation waiting for the owner's approval, described in FloatingTools' own words.</summary>
public sealed record ControllerApprovalItem(ControllerPermissionCategory Category, string Operation, string English, string Hebrew, string? Detail);

public enum ControllerApprovalAnswer { AllowOnce, AlwaysAllow, Deny }

/// <summary>An approval shown in the Controller tool. Answered once, by the owner's click there.</summary>
public sealed class ControllerApprovalRequest
{
    private readonly TaskCompletionSource<ControllerApprovalAnswer> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ControllerApprovalRequest(IReadOnlyList<ControllerApprovalItem> items, bool canAlwaysAllow, string? clientPath)
    {
        Items = items;
        CanAlwaysAllow = canAlwaysAllow;
        ClientPath = clientPath;
    }

    public IReadOnlyList<ControllerApprovalItem> Items { get; }
    public bool CanAlwaysAllow { get; }

    /// <summary>The AI Menu program asking, as Windows reported it (shown with "Always allow").</summary>
    public string? ClientPath { get; }

    public Task<ControllerApprovalAnswer> Answer => _answer.Task;

    public bool IsAnswered => _answer.Task.IsCompleted;

    /// <summary>Raised when the request ends without the owner (timed out or the instruction stopped).</summary>
    public event EventHandler? Expired;

    public bool TryAnswer(ControllerApprovalAnswer answer)
    {
        if (answer == ControllerApprovalAnswer.AlwaysAllow && !CanAlwaysAllow) return false;
        return _answer.TrySetResult(answer);
    }

    internal void Expire()
    {
        if (_answer.TrySetResult(ControllerApprovalAnswer.Deny)) Expired?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>
/// Asks the owner, in the Controller tool, before operations whose policy is Ask. The answer can
/// come only from that UI (its buttons accept real mouse and keyboard input only); nothing in a
/// request, an AI Menu answer or a model's text can answer it.
/// </summary>
public sealed class ControllerApprovals
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    /// <summary>The Controller tool shows the request. Without a listener nothing can be approved.</summary>
    public event Action<ControllerApprovalRequest>? Requested;

    /// <summary>
    /// Brings the Controller tool forward so the owner sees the question; the callback it returns
    /// puts the owner's view back once the question is answered, before anything runs (null:
    /// nothing to put back).
    /// </summary>
    public Func<Task<Func<Task>?>>? Reveal { get; set; }

    /// <summary>The owner's answer; null when no Controller tool can show it; Deny when it expired unanswered.</summary>
    public async Task<(ControllerApprovalAnswer? Answer, bool TimedOut)> AskAsync(ControllerApprovalRequest request)
    {
        if (Requested is not { } show) return (null, false);
        var restore = Reveal is { } reveal ? await reveal().ConfigureAwait(true) : null;
        try
        {
            show(request);
            var finished = await Task.WhenAny(request.Answer, Task.Delay(Timeout)).ConfigureAwait(true);
            if (finished != request.Answer)
            {
                request.Expire();
                return (ControllerApprovalAnswer.Deny, true);
            }

            return (await request.Answer.ConfigureAwait(true), false);
        }
        finally
        {
            if (restore is not null) await restore().ConfigureAwait(true);
        }
    }
}
