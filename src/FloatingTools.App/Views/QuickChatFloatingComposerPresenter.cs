using System.ComponentModel;
using System.Windows;
using FloatingTools.App.ViewModels;

namespace FloatingTools.App.Views;

/// <summary>
/// Shows the floating composer window while a tool's composer (Quick Chat's or the Controller's, one
/// presenter each) is detached and closes it when the composer returns, and makes the panel and the
/// window take turns: once the composer floats the panel closes and the window has the keyboard; a send
/// or a return opens the panel on that tool. The window's place, size and text size are kept for the
/// next time within the session.
/// </summary>
public sealed class QuickChatFloatingComposerPresenter : IDisposable
{
    private readonly IFloatingComposerSource _source;
    private readonly FloatingToolbarViewModel? _toolbar;
    private QuickChatFloatingComposerWindow? _window;
    private Rect? _lastBounds;
    private double? _lastTextSize;

    /// <param name="toolbar">Opens and closes the panel; without it only the window is managed.</param>
    public QuickChatFloatingComposerPresenter(IFloatingComposerSource source, FloatingToolbarViewModel? toolbar = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _toolbar = toolbar;
        _source.PropertyChanged += OnSourcePropertyChanged;
        _source.ComposerDetached += OnComposerDetached;
        _source.ConversationShowRequested += OnConversationShowRequested;
        Synchronize();
    }

    /// <summary>The window while the composer floats; null otherwise.</summary>
    public Window? Window => _window;

    /// <summary>The window is on the screen.</summary>
    public bool IsShown => _window is { IsVisible: true };

    /// <summary>Where the launcher cube is; the first open of the session sits next to it.</summary>
    public Func<FloatingComposerLauncher?>? LauncherProvider { get; set; }

    /// <summary>Tests keep the window off screen (see <see cref="QuickChatFloatingComposerWindow.KeepOnScreen"/>).</summary>
    internal bool KeepWindowOnScreen { get; set; } = true;

    /// <summary>Where the first window opens (tests use an off-screen place); null for the default corner.</summary>
    internal Rect? InitialBounds { get; set; }

    /// <summary>Tests open their windows without taking the keyboard from whoever is working.</summary>
    internal bool ActivateWindow { get; set; } = true;

    /// <summary>The other tool's presenter: a first window does not open exactly on top of its window.</summary>
    public QuickChatFloatingComposerPresenter? Sibling { get; set; }

    private void OnSourcePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IFloatingComposerSource.DetachedComposer)) Synchronize();
    }

    private void OnComposerDetached(object? sender, EventArgs e)
    {
        // The panel steps aside for the floating composer, which takes the keyboard.
        _toolbar?.ClosePanelCommand.Execute(null);
        _window?.FocusComposer();
    }

    private void OnConversationShowRequested(object? sender, EventArgs e)
    {
        _source.PrepareToShow();
        _toolbar?.SelectToolCommand.Execute(_source.Tool);
    }

    private void Synchronize()
    {
        var composer = _source.DetachedComposer;
        if (composer is null)
        {
            Close();
            return;
        }

        if (_window is not null && ReferenceEquals(_window.DataContext, composer)) return;
        Close();
        _window = new QuickChatFloatingComposerWindow(
            composer, _lastBounds ?? InitialBounds, _lastBounds is null && InitialBounds is null ? LauncherProvider?.Invoke() : null, _lastTextSize)
        {
            KeepOnScreen = KeepWindowOnScreen,
            ShowActivated = ActivateWindow
        };
        _window.Show();
        if (_lastBounds is null && Sibling?.Window is { IsVisible: true } other
            && Math.Abs(other.Left - _window.Left) < 16 && Math.Abs(other.Top - _window.Top) < 16)
        {
            _window.Left = other.Left + 28;
            _window.Top = other.Top + 28;
            _window.KeepWithinArea();
        }
    }

    private void Close()
    {
        if (_window is null) return;
        // What the user placed or sized stays for the session; a window they never touched opens next to the cube again.
        if (_window.GeometryChosen) _lastBounds = _window.Bounds;
        _lastTextSize = _window.TextSize;
        var window = _window;
        _window = null;
        window.CloseForReal();
    }

    public void Dispose()
    {
        _source.PropertyChanged -= OnSourcePropertyChanged;
        _source.ComposerDetached -= OnComposerDetached;
        _source.ConversationShowRequested -= OnConversationShowRequested;
        Close();
    }
}
