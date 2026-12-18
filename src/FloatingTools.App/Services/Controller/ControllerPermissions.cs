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
///
/// FloatingTools itself has no way to turn content disclosure on: no setting, environment
/// variable or data folder does. Only a synthetic test composition, through the internal
/// constructor, can build permissions with it available.
/// </summary>
public sealed class ControllerPermissions
{
    private readonly ControllerSettings _settings;
    private readonly Action _save;

    /// <summary>FloatingTools' permissions: content disclosure is unavailable.</summary>
    public ControllerPermissions(ControllerSettings settings, Action save)
        : this(settings, save, contentDisclosureAvailable: false)
    {
    }

    /// <summary>Synthetic test compositions only (internal: FloatingTools.Tests).</summary>
    internal ControllerPermissions(ControllerSettings settings, Action save, bool contentDisclosureAvailable)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _save = save ?? throw new ArgumentNullException(nameof(save));
        ContentDisclosureAvailable = contentDisclosureAvailable;
    }

    /// <summary>The stage gate for content disclosure (false in FloatingTools; only synthetic test compositions set it).</summary>
    public bool ContentDisclosureAvailable { get; }



    public event EventHandler? Changed;

    /// <summary>
    /// Moves on every change of a policy or of the bound AI Menu. A request authorized under one
    /// revision stops before its next step when the revision has moved since: a change never
    /// carries an earlier authorization into new steps, whichever way it went.
    /// </summary>
    public long Revision { get; private set; }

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
        Revision++;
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
        Revision++;
        _save();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Every category back to its default (Settings → Reset permissions); the bound AI Menu is forgotten.</summary>
    public void ResetAll()
    {
        if (_settings.Permissions is null && _settings.AlwaysAllowClientPath is null) return;
        _settings.Permissions = null;
        _settings.AlwaysAllowClientPath = null;
        Revision++;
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
    /// <summary>The most named-note lookups one instruction may make (each tells AI Menu whether such a note exists).</summary>
    public const int MaximumNoteLookups = 3;

    private readonly object _gate = new();
    private int _depth;
    private int _serverProcessId;
    private string? _serverPath;
    private long _generation;
    private int _noteLookups;
    private int _permissionDenials;
    private CancellationTokenSource _ended = new();

    public IDisposable Begin()
    {
        CancellationTokenSource? superseded = null;
        lock (_gate)
        {
            // A new instruction while one still runs replaces it: work authorized for the old one
            // is cancelled now, not only refused at its next step (Codex closure review H2).
            if (_depth > 0 && !_ended.IsCancellationRequested) superseded = _ended;
            _depth++;
            _generation++;
            _serverProcessId = 0;
            _serverPath = null;
            _noteLookups = 0;
            _permissionDenials = 0;
            if (superseded is not null || _ended.IsCancellationRequested) _ended = new CancellationTokenSource();
        }

        superseded?.Cancel();
        return new End(this);
    }


    /// <summary>Which instruction this is: moves with every new instruction, so work authorized for one never runs in another.</summary>
    public long Generation
    {
        get { lock (_gate) return _generation; }
    }

    /// <summary>Cancelled when the owner's instruction ends (Stop in the Controller tool, or it finished).</summary>
    public CancellationToken Token
    {
        get { lock (_gate) return _depth > 0 ? _ended.Token : new CancellationToken(canceled: true); }
    }

    /// <summary>Counts one named-note lookup; false once the instruction has used <see cref="MaximumNoteLookups"/>.</summary>
    public bool TryCountNoteLookup()
    {
        lock (_gate)
        {
            if (_depth == 0 || _noteLookups >= MaximumNoteLookups) return false;
            _noteLookups++;
            return true;
        }
    }

    /// <summary>
    /// How many steps of the current (or last) instruction the owner's permissions refused, so the
    /// Controller tool can point to them. A count only; nothing about the steps is kept.
    /// </summary>
    public int PermissionDenials
    {
        get { lock (_gate) return _permissionDenials; }
    }

    /// <summary>Counts a step of the running instruction refused by a permission set to Deny.</summary>
    public void CountPermissionDenial()
    {
        lock (_gate)
        {
            if (_depth > 0) _permissionDenials++;
        }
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
            CancellationTokenSource? ended = null;
            lock (scope._gate)
            {
                scope._depth = Math.Max(0, scope._depth - 1);
                if (scope._depth == 0)
                {
                    scope._serverProcessId = 0;
                    scope._serverPath = null;
                    ended = scope._ended;
                }
            }

            // Outside the lock: whatever runs for the instruction stops at its next cancellation point.
            ended?.Cancel();
        }
    }
}

/// <summary>
/// One operation waiting for the owner's approval, described in FloatingTools' own words.
/// <see cref="Detail"/> is what the operation uses: in full for anything sent to an AI provider;
/// for local copies possibly a preview, and then <see cref="DetailLength"/> says how long the whole is.
/// </summary>
public sealed record ControllerApprovalItem(ControllerPermissionCategory Category, string Operation, string English, string Hebrew, string? Detail,
    int DetailLength = 0)
{
    /// <summary>True when <see cref="Detail"/> is only the start of what will be used.</summary>
    public bool IsPreview => Detail is not null && DetailLength > Detail.Length;
}

/// <summary>
/// What an approval was asked for, beyond its items: the request, the AI Menu process asking, the
/// owner's instruction and the permissions as they were. After the owner answers, the answer
/// counts only while all of them still hold (checked before "Always allow" is saved and before
/// anything runs).
/// </summary>
public sealed record ControllerApprovalBinding(string? RequestId, int PeerProcessId, string? PeerPath, long InstructionGeneration, long PermissionsRevision);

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

    /// <summary>What this approval is bound to (null: tests that ask directly).</summary>
    public ControllerApprovalBinding? Binding { get; init; }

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

    /// <summary>A note for the owner only, shown in the Controller tool (English, Hebrew); never sent to AI Menu.</summary>
    public event Action<string, string>? Noticed;

    /// <summary>Tells the owner something in the Controller tool that AI Menu is not told (for example why a note was not found).</summary>
    public void Notify(string english, string hebrew) => Noticed?.Invoke(english, hebrew);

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
