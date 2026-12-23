using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FloatingTools.App.Services.Controller;

namespace FloatingTools.App.ViewModels;

/// <summary>Why "Open AI Menu" did not end in a connection.</summary>
public enum AiMenuOpenProblem
{
    NoPath,
    Missing,
    AlreadyRunning,
    Failed,

    /// <summary>It was started, but did not answer in time.</summary>
    NotAnswering,
}

/// <summary>
/// The owner's "Open AI Menu" while AI Menu does not answer. Only this click starts it. Connecting
/// afterwards is the ordinary check (pairing, access, version); nothing typed is sent by itself.
/// </summary>
public sealed partial class ControllerToolViewModel
{
    private string? _openPath;
    private string? _openError;

    /// <summary>Starts the paired AI Menu (null: the action is not offered).</summary>
    public IAiMenuLauncher? Launcher { get; init; }

    /// <summary>How long a started AI Menu has to answer.</summary>
    public TimeSpan OpenWait { get; init; } = TimeSpan.FromSeconds(30);

    public TimeSpan OpenPoll { get; init; } = TimeSpan.FromMilliseconds(500);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpenAiMenuStatus), nameof(HasOpenAiMenuStatus))]
    [NotifyCanExecuteChangedFor(nameof(OpenAiMenuCommand), nameof(RetryCommand))]
    private bool _isOpeningAiMenu;

    [ObservableProperty]
    private AiMenuOpenProblem? _openProblem;

    public bool ShowsOpenAiMenu => Launcher is not null && Availability == ControllerAvailability.AiMenuNotRunning;

    public string OpenAiMenuText => Hebrew ? "פתיחת AI Menu" : "Open AI Menu";

    public bool HasOpenAiMenuStatus => OpenAiMenuStatus is not null;

    public string? OpenAiMenuStatus => IsOpeningAiMenu
        ? (Hebrew ? "פותח את AI Menu…" : "Opening AI Menu…")
        : OpenProblem switch
        {
            AiMenuOpenProblem.NoPath => Hebrew
                ? "FloatingTools לא יודע היכן AI Menu נמצא. הפעילו אותו בעצמכם, לחצו על נסה שוב, ואז הצמידו אותו בהגדרות ← בקרת AI Menu."
                : "FloatingTools doesn't know where AI Menu is. Start it yourself, select Retry, then pair it in Settings → AI Menu control.",
            AiMenuOpenProblem.Missing => Hebrew
                ? $"AI Menu לא נמצא ב-{Isolated(_openPath)}. אם העברתם או התקנתם אותו מחדש, לחצו על שכחה בהגדרות ← בקרת AI Menu, הפעילו אותו בעצמכם והצמידו שוב."
                : $"AI Menu wasn't found at {Isolated(_openPath)}. If you moved or reinstalled it, select Forget in Settings → AI Menu control, start it yourself and pair it again.",
            AiMenuOpenProblem.AlreadyRunning => Hebrew
                ? "AI Menu כבר פועל. ב-AI Menu הפעילו את הגדרות ← FloatingTools, ואז לחצו על נסה שוב."
                : "AI Menu is already running. In AI Menu, turn on Settings → FloatingTools, then select Retry.",
            AiMenuOpenProblem.Failed => Hebrew
                ? $"לא ניתן היה להפעיל את AI Menu: {Isolated(_openError)} הפעילו אותו בעצמכם ולחצו על נסה שוב."
                : $"AI Menu couldn't be started: {_openError} Start it yourself, then select Retry.",
            AiMenuOpenProblem.NotAnswering => Hebrew
                ? "AI Menu הופעל אך עדיין לא ענה. ודאו שהוא נפתח ושהגדרות ← FloatingTools מופעל בו, ואז לחצו על נסה שוב."
                : "AI Menu was started but hasn't answered. Check that it opened and that Settings → FloatingTools is on there, then select Retry.",
            _ => null,
        };

    // A path or a Windows message inside Hebrew text keeps its own direction.
    private static string Isolated(string? text) => "\u2068" + text + "\u2069";

    private bool CanOpenAiMenu() => ShowsOpenAiMenu && !IsOpeningAiMenu && !IsWorking;

    [RelayCommand(CanExecute = nameof(CanOpenAiMenu))]
    private async Task OpenAiMenuAsync()
    {
        if (Launcher is not { } launcher) return;
        IsOpeningAiMenu = true;
        OpenProblem = null;
        try
        {
            // It may have been started by hand since the last check.
            await CheckAsync();
            if (Availability != ControllerAvailability.AiMenuNotRunning) return;

            var launch = await Task.Run(launcher.Open);
            if (launch.Status != AiMenuLaunchStatus.Started)
            {
                (_openPath, _openError) = (launch.Path, launch.Error);
                OpenProblem = launch.Status switch
                {
                    AiMenuLaunchStatus.NoPath => AiMenuOpenProblem.NoPath,
                    AiMenuLaunchStatus.Missing => AiMenuOpenProblem.Missing,
                    AiMenuLaunchStatus.AlreadyRunning => AiMenuOpenProblem.AlreadyRunning,
                    _ => AiMenuOpenProblem.Failed,
                };
                return;
            }

            var waited = Stopwatch.StartNew();
            do
            {
                await Task.Delay(OpenPoll);
                await CheckAsync();
                if (Availability is not (ControllerAvailability.AiMenuNotRunning or ControllerAvailability.AiMenuNotReady)) return;
            }
            while (waited.Elapsed < OpenWait);
            OpenProblem = AiMenuOpenProblem.NotAnswering;
        }
        finally
        {
            IsOpeningAiMenu = false;
        }
    }

    partial void OnOpenProblemChanged(AiMenuOpenProblem? value)
    {
        OnPropertyChanged(nameof(OpenAiMenuStatus));
        OnPropertyChanged(nameof(HasOpenAiMenuStatus));
        NotifySettingsLink();
    }
}
