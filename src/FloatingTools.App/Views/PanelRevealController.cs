using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using FloatingTools.App.Services;

namespace FloatingTools.App.Views;

/// <summary>
/// A quiet visual reveal for a panel restored after a dock change: a fade plus a
/// small slide from the toolbar. It animates only Opacity and a RenderTransform of the
/// target visual, so no layout, window bounds or text reflow is involved.
/// </summary>
/// <remarks>
/// Lifecycle: <see cref="Prepare"/> (before the window is shown) →
/// <see cref="StartAfterFirstFrame"/> (right after) → <see cref="Start"/> once
/// the first frame of the prepared state has been rendered → completion or
/// <see cref="Cancel"/>. Both end states are the same: opacity 1, identity transform,
/// no animation clock attached.
/// </remarks>
internal sealed class PanelRevealController
{
    internal const double SlideDistance = 6;
    internal static readonly TimeSpan Duration = TimeSpan.FromMilliseconds(140);

    // CompositionTarget.Rendering is raised as each render pass begins. The first pass
    // after Show lays out and renders the new dock layout in the prepared state, which
    // is the expensive one; the second begins only after it completed. Starting the
    // clock there keeps the reveal from elapsing while that first frame is produced.
    private const int FramesBeforeStart = 2;

    private readonly UIElement _target;
    private readonly TranslateTransform _translate = new();
    private Vector _start;
    private int _generation;
    private Action? _stopWaitingForFrames;
    private int _framesSeen;

    internal PanelRevealController(UIElement target)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _target.RenderTransform = _translate;
    }

    /// <summary>Whether animation is allowed; false honours the system's reduced-motion setting.</summary>
    internal Func<bool> AnimationsEnabled { get; set; } = () => SystemParameters.ClientAreaAnimation;

    /// <summary>
    /// Subscribes to the per-frame render callback and returns the unsubscribe action.
    /// Tests replace it to drive frames deterministically.
    /// </summary>
    internal Func<EventHandler, Action> SubscribeToFrames { get; set; } = handler =>
    {
        CompositionTarget.Rendering += handler;
        return () => CompositionTarget.Rendering -= handler;
    };

    /// <summary>A reveal is prepared and waits for its first frame to be rendered.</summary>
    internal bool IsWaitingForFirstFrame => _stopWaitingForFrames is not null;

    /// <summary>A reveal has been prepared or is running.</summary>
    internal bool IsActive { get; private set; }

    /// <summary>True while animation clocks are attached to the target.</summary>
    internal bool IsAnimating { get; private set; }

    /// <summary>Increments for every prepared and every cancelled reveal.</summary>
    internal int Generation => _generation;

    internal Vector StartOffset => _start;

    /// <summary>
    /// The slide starts toward the toolbar. The toolbar edge the panel attaches to faces
    /// away from the toolbar's body, so the panel starts displaced opposite to that edge's
    /// outward direction.
    /// </summary>
    internal static Vector StartOffsetFor(BlockEdge toolbarContactEdge) => toolbarContactEdge switch
    {
        BlockEdge.Left => new Vector(SlideDistance, 0),
        BlockEdge.Right => new Vector(-SlideDistance, 0),
        BlockEdge.Top => new Vector(0, SlideDistance),
        _ => new Vector(0, -SlideDistance)
    };

    /// <summary>
    /// Puts the target in its hidden initial state. Returns false, leaving it untouched,
    /// when animation is disabled; the caller then shows the panel normally.
    /// </summary>
    internal bool Prepare(BlockEdge toolbarContactEdge)
    {
        Cancel();
        if (!AnimationsEnabled()) return false;

        _generation++;
        _start = StartOffsetFor(toolbarContactEdge);
        _target.Opacity = 0;
        _translate.X = _start.X;
        _translate.Y = _start.Y;
        IsActive = true;
        return true;
    }

    /// <summary>
    /// Starts the animation once the shown window has rendered the prepared state, so the
    /// whole reveal is on screen rather than elapsing while the first frame is produced.
    /// </summary>
    internal void StartAfterFirstFrame()
    {
        if (!IsActive || IsAnimating || _stopWaitingForFrames is not null) return;

        var generation = _generation;
        _framesSeen = 0;
        _stopWaitingForFrames = SubscribeToFrames(OnFrame);

        void OnFrame(object? sender, EventArgs e)
        {
            if (generation != _generation)
            {
                StopWaitingForFrames();
                return;
            }

            if (++_framesSeen < FramesBeforeStart) return;
            StopWaitingForFrames();
            Start();
        }
    }

    /// <summary>Begins the animation of a prepared reveal.</summary>
    internal void Start()
    {
        StopWaitingForFrames();
        if (!IsActive || IsAnimating) return;

        var generation = _generation;
        var opacity = new DoubleAnimation(0, 1, Duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd
        };
        opacity.Completed += (_, _) =>
        {
            if (generation == _generation) Finish();
        };
        IsAnimating = true;
        _target.BeginAnimation(UIElement.OpacityProperty, opacity);
        Slide(TranslateTransform.XProperty, _start.X);
        Slide(TranslateTransform.YProperty, _start.Y);
    }

    /// <summary>Ends any reveal at once, leaving the panel fully shown.</summary>
    internal void Cancel()
    {
        if (!IsActive && !IsAnimating) return;
        _generation++;
        Finish();
    }

    /// <summary>Completes a prepared or running reveal immediately.</summary>
    internal void CompleteNow() => Cancel();

    private void Slide(DependencyProperty property, double from)
    {
        if (from == 0) return;
        _translate.BeginAnimation(property, new DoubleAnimation(from, 0, Duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.HoldEnd
        });
    }

    private void StopWaitingForFrames()
    {
        var stop = _stopWaitingForFrames;
        _stopWaitingForFrames = null;
        stop?.Invoke();
    }

    // Set the final values first, then detach the clocks, so the target never shows a
    // value other than the final one while the animation is released.
    private void Finish()
    {
        StopWaitingForFrames();
        _target.Opacity = 1;
        _translate.X = 0;
        _translate.Y = 0;
        _target.BeginAnimation(UIElement.OpacityProperty, null);
        _translate.BeginAnimation(TranslateTransform.XProperty, null);
        _translate.BeginAnimation(TranslateTransform.YProperty, null);
        IsActive = false;
        IsAnimating = false;
        _start = default;
    }
}
