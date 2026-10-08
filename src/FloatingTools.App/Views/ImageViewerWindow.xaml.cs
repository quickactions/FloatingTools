using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Interop;
using FloatingTools.App.Models;

namespace FloatingTools.App.Views;

public partial class ImageViewerWindow : Window, INotifyPropertyChanged
{
    private static readonly IntPtr TopMostHandle = new(-1);
    private const uint ShowWindowFlag = 0x0040;
    private readonly MonitorWorkArea _monitor;

    private readonly IReadOnlyList<ImageViewerItem> _items;
    private int _currentIndex;

    // Quick Chat keeps its single-image API and has no gallery chrome or path title.
    public ImageViewerWindow(string imagePath, MonitorWorkArea monitor)
        : this([new ImageViewerItem(Guid.Empty, imagePath, string.Empty)], 0, monitor)
    {
    }

    public ImageViewerWindow(IReadOnlyList<ImageViewerItem> items, int initialIndex,
        MonitorWorkArea monitor)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count == 0 || initialIndex < 0 || initialIndex >= items.Count)
            throw new ArgumentOutOfRangeException(nameof(initialIndex));
        _items = Array.AsReadOnly(items.ToArray());
        _currentIndex = initialIndex;
        _monitor = monitor;
        InitializeComponent();
        DataContext = this;
        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) => CloseButton.Focus();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public int CurrentIndex => _currentIndex;
    public string ImagePath => _items[_currentIndex].AssetPath;
    public string DisplayTitle => _items[_currentIndex].DisplayTitle;
    public bool HasTitle => !string.IsNullOrWhiteSpace(DisplayTitle);
    public bool IsGallery => _items.Count > 1;
    public bool CanPrevious => _currentIndex > 0;
    public bool CanNext => _currentIndex < _items.Count - 1;
    public string Counter => $"{_currentIndex + 1} / {_items.Count}";
    public string CounterAutomationName => $"Image {_currentIndex + 1} of {_items.Count}";

    internal void NavigateTo(int index)
    {
        index = Math.Clamp(index, 0, _items.Count - 1);
        if (index == _currentIndex) return;
        _currentIndex = index;
        foreach (var property in new[] { nameof(CurrentIndex), nameof(ImagePath), nameof(DisplayTitle),
            nameof(HasTitle), nameof(CanPrevious), nameof(CanNext), nameof(Counter), nameof(CounterAutomationName) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }

    internal bool HandleNavigationKey(Key key)
    {
        if (!IsGallery) return false;
        switch (key)
        {
            case Key.Left: NavigateTo(_currentIndex - 1); break;
            case Key.Right: NavigateTo(_currentIndex + 1); break;
            case Key.Home: NavigateTo(0); break;
            case Key.End: NavigateTo(_items.Count - 1); break;
            default: return false;
        }
        return true;
    }

    private void PreviousButton_OnClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        NavigateTo(_currentIndex - 1);
    }

    private void NextButton_OnClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        NavigateTo(_currentIndex + 1);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var bounds = _monitor.WorkArea;
        if (!SetWindowPos(
                new WindowInteropHelper(this).Handle,
                TopMostHandle,
                bounds.Left,
                bounds.Top,
                bounds.Width,
                bounds.Height,
                ShowWindowFlag))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    private void Window_OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (HandleNavigationKey(e.Key)) e.Handled = true;
    }

    private void Backdrop_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Even a disabled end button belongs to the viewer controls, not the backdrop.
        for (var source = e.OriginalSource as DependencyObject; source is not null;
             source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source))
            if (source is Button) return;
        Close();
    }

    private void Image_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e) =>
        e.Handled = true;

    private void CloseButton_OnClick(object sender, RoutedEventArgs e) => Close();

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(
        IntPtr windowHandle,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);
}
