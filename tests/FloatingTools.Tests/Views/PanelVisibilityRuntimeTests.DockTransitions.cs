using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FloatingTools.App.Controls;
using FloatingTools.App.Models;
using FloatingTools.App.Platform.Windows;
using FloatingTools.App.Services;
using FloatingTools.App.ViewModels;
using FloatingTools.App.Views;

namespace FloatingTools.Tests.Views;

public sealed partial class PanelVisibilityRuntimeTests
{
    // A dock gesture starts with a press on the cube, so the toolbar takes the keyboard from
    // whatever had it before the gesture is known. These tests press first, then dock.

    [Theory]
    [InlineData(ApplicationLanguageMode.English, PanelSizePreset.Standard)]
    [InlineData(ApplicationLanguageMode.English, PanelSizePreset.Large)]
    [InlineData(ApplicationLanguageMode.Hebrew, PanelSizePreset.Standard)]
    [InlineData(ApplicationLanguageMode.Hebrew, PanelSizePreset.Large)]
    public void DockTransition_FromTheCube_ReturnsKeyboardCaretAndDraft(
        ApplicationLanguageMode language, PanelSizePreset size)
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null, topDockLanguage: language);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            harness.Panel.ShowActivated = true; // the production setting; the fixture turns it off
            if (size != PanelSizePreset.Standard) harness.ViewModel.SelectPanelSizeCommand.Execute(size);
            DrainDispatcher();
            var view = (FrameworkElement)harness.Fixture.HostContent(ToolId.Translation)!;
            var composer = (TextBox)view.FindName("ComposerTextBox");
            harness.Panel.Activate();
            composer.Focus();
            composer.Text = "unsent draft text";
            composer.Select(3, 5);
            DrainDispatcher();
            var state = harness.ViewModel.PanelState;

            var preferred = language == ApplicationLanguageMode.Hebrew ? DockSide.Right : DockSide.Left;
            var opposite = preferred == DockSide.Left ? DockSide.Right : DockSide.Left;
            foreach (var (click, expected) in new[]
                     {
                         (DockShortcutClick.Double, preferred), (DockShortcutClick.Double, DockSide.Top),
                         (DockShortcutClick.Triple, opposite), (DockShortcutClick.Triple, preferred),
                         (DockShortcutClick.Double, DockSide.Top)
                     })
            {
                PressCubeAndDock(harness, click);
                var step = $"{language}/{size} {click} -> {expected}";
                Assert.True(expected == harness.Settings.WindowPlacement!.DockSide, step);
                Assert.True(harness.Panel.IsActive, step);
                Assert.Same(composer, Keyboard.FocusedElement);
                Assert.Equal((3, 5), (composer.SelectionStart, composer.SelectionLength));
                Assert.Equal("unsent draft text", composer.Text);
                Assert.Same(view, harness.Fixture.HostContent(ToolId.Translation));
                Assert.Equal((ToolId.Translation, state), (harness.ViewModel.ActiveTool, harness.ViewModel.PanelState));
                AssertPanelInsideWorkArea(harness, step);
            }
        });

    [Fact]
    public void DockTransition_DoesNotMoveTheKeyboardIntoAPanelThatDidNotHaveIt()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null,
                topDockLanguage: ApplicationLanguageMode.English);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            harness.Panel.ShowActivated = true; // the production setting; the fixture turns it off
            // Stands in for wherever the user was before reaching for the cube.
            var elsewhere = new Window { Width = 120, Height = 80, Left = -9000, Top = -9000, ShowInTaskbar = false };
            try
            {
                elsewhere.Show();
                elsewhere.Activate();
                DrainDispatcher();

                PressCubeAndDock(harness, DockShortcutClick.Double);

                Assert.Equal(DockSide.Left, harness.Settings.WindowPlacement!.DockSide);
                Assert.True(harness.Panel.IsVisible);
                Assert.False(harness.Panel.IsActive);
                Assert.True(harness.Toolbar.IsActive);
            }
            finally
            {
                elsewhere.Close();
            }
        });

    [Fact]
    public void DockTransition_KeepsUnfinishedNoteEditsAndReflowsTheImageForEachSize()
        => WpfTestApplication.Run(() =>
        {
            RunWithImageNote((harness, view, note, image) =>
            {
            var notes = harness.Fixture.Notes;
            harness.Panel.Activate();

            double ImageWidth(string step)
            {
                Settle(harness);
                var picture = RichDescendants(view).OfType<Image>().Single(item => item.Name == "NoteImage");
                var page = (ScrollViewer)view.FindName("NotePageScrollViewer");
                Assert.True(picture.ActualWidth > 0 && picture.ActualWidth <= page.ViewportWidth + 0.5,
                    $"{step}: image {picture.ActualWidth} in page {page.ViewportWidth}");
                return picture.ActualWidth;
            }

            // A caret selection in the text after the image, across every dock and both sizes.
            var editor = RichDescendants(view).OfType<TextBoxBase>()
                .Where(item => item.Name == "TextBlockEditor").Last();
            var text = (INoteTextEditor)editor;
            editor.Focus();
            text.Select(6, 3);
            var widths = new Dictionary<PanelSizePreset, double>();
            foreach (var size in new[] { PanelSizePreset.Standard, PanelSizePreset.Large })
            {
                harness.ViewModel.SelectPanelSizeCommand.Execute(size);
                DrainDispatcher();
                foreach (var click in new[] { DockShortcutClick.Double, DockShortcutClick.Double, DockShortcutClick.Triple })
                {
                    PressCubeAndDock(harness, click);
                    var step = $"{size} {click} -> {harness.Settings.WindowPlacement!.DockSide}";
                    widths[size] = ImageWidth(step);
                    Assert.Same(editor, Keyboard.FocusedElement);
                    Assert.Equal((6, 3), (text.SelectionStart, text.SelectionLength));
                    AssertPanelInsideWorkArea(harness, step);
                }
            }
            Assert.True(widths[PanelSizePreset.Large] > widths[PanelSizePreset.Standard]);
            Assert.Equal(["before the image", "after the image"],
                notes.ActiveBlocks.OfType<TextNoteBlock>().Select(block => block.Text));
            Assert.Same(image, notes.ActiveBlocks.OfType<ImageNoteBlock>().Single());

            // A half-typed image title survives the cube press and the move, caret included.
            view.BeginImageRename(image);
            Settle(harness);
            var title = Assert.IsAssignableFrom<TextBox>(Keyboard.FocusedElement);
            title.Text = "Diagram draf";
            title.Select(2, 0);
            PressCubeAndDock(harness, DockShortcutClick.Double);
            Assert.True(image.IsRenamingTitle);
            Assert.Same(title, Keyboard.FocusedElement);
            Assert.Equal(("Diagram draf", 2, 0), (image.TitleDraft, title.SelectionStart, title.SelectionLength));
            title.Text = "Diagram draft";
            title.Select(title.Text.Length, 0);
            view.CommitImageRenameAsync().GetAwaiter().GetResult();
            Settle(harness);
            Assert.False(image.IsRenamingTitle);
            Assert.Equal("Diagram draft", image.Title);

            // So does a half-typed note title.
            notes.IsMenuOpen = true;
            Settle(harness);
            notes.BeginRenameCommand.Execute(notes.ActiveNote);
            Settle(harness);
            var rename = Assert.IsAssignableFrom<TextBox>(Keyboard.FocusedElement);
            rename.Text = "Docking pla";
            rename.Select(4, 2);
            PressCubeAndDock(harness, DockShortcutClick.Double);
            Assert.NotNull(notes.RenamingNote);
            Assert.Same(rename, Keyboard.FocusedElement);
            Assert.Equal(("Docking pla", 4, 2), (rename.Text, rename.SelectionStart, rename.SelectionLength));
            Assert.Equal("Docking", notes.ActiveNote!.Title);
            rename.Text = "Docking plan";
            notes.SaveRenameCommand.Execute(null);
            Settle(harness);
            Assert.Null(notes.RenamingNote);
            Assert.Equal("Docking plan", notes.ActiveNote!.Title);
            });
        });

    [Fact]
    public void DockTransition_KeepsTheCalendarEventDraftCaret()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Calendar, null,
                topDockLanguage: ApplicationLanguageMode.English);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            harness.Panel.ShowActivated = true; // the production setting; the fixture turns it off
            DrainDispatcher();
            var view = (CalendarToolView)harness.Fixture.HostContent(ToolId.Calendar)!;
            var calendar = (CalendarToolViewModel)view.DataContext;
            harness.Panel.Activate();
            calendar.SelectDateCommand.Execute(new DateOnly(2026, 9, 17));
            calendar.BeginAddEventCommand.Execute(null);
            Settle(harness);
            var editor = (TextBox)view.FindName("EventEditorTextBox");
            editor.Focus();
            editor.Text = "Dentist at nine";
            editor.Select(8, 2);

            PressCubeAndDock(harness, DockShortcutClick.Double);
            PressCubeAndDock(harness, DockShortcutClick.Double);
            Settle(harness);

            Assert.True(calendar.IsAddingEvent);
            Assert.Same(editor, Keyboard.FocusedElement);
            Assert.Equal(("Dentist at nine", 8, 2), (editor.Text, editor.SelectionStart, editor.SelectionLength));
        });

    [Fact]
    public void DockTransition_LeavesTheControllerKeyboardWhereItWas()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Controller, null,
                topDockLanguage: ApplicationLanguageMode.English);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            harness.Panel.ShowActivated = true; // the production setting; the fixture turns it off
            DrainDispatcher();
            var view = (ControllerToolView)harness.Fixture.HostContent(ToolId.Controller)!;
            var retry = (Button)view.FindName("RetryButton");
            var composer = (TextBox)view.FindName("ComposerTextBox");
            composer.Text = "unsent command";
            harness.Panel.Activate();
            retry.Focus();
            DrainDispatcher();
            Assert.Same(retry, Keyboard.FocusedElement);

            PressCubeAndDock(harness, DockShortcutClick.Double);
            DrainDispatcher();

            Assert.Same(retry, Keyboard.FocusedElement);
            Assert.Equal("unsent command", composer.Text);
        });

    [Fact]
    public void DockTransition_ByDraggingTheCube_ReturnsKeyboardAndDraft()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null,
                topDockLanguage: ApplicationLanguageMode.English);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            harness.Panel.ShowActivated = true; // the production setting; the fixture turns it off
            DrainDispatcher();
            var composer = (TextBox)((FrameworkElement)harness.Fixture.HostContent(ToolId.Translation)!)
                .FindName("ComposerTextBox");
            harness.Panel.Activate();
            composer.Focus();
            composer.Text = "unsent draft text";
            composer.Select(3, 5);

            foreach (var side in new[] { DockSide.Left, DockSide.Right, DockSide.Top })
            {
                harness.Toolbar.Activate();
                ((Button)harness.Toolbar.FindName("MainTileButton")).Focus();
                DrainDispatcher();
                PrepareDrop(harness, side);
                harness.Toolbar.CompletePendingDrag();
                DrainDispatcher();

                Assert.Equal(side, harness.Settings.WindowPlacement!.DockSide);
                Assert.Same(composer, Keyboard.FocusedElement);
                Assert.Equal(("unsent draft text", 3, 5),
                    (composer.Text, composer.SelectionStart, composer.SelectionLength));
                AssertPanelInsideWorkArea(harness, side.ToString());
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosingThePanelWithAToolbarClick_CancelsAnUnfinishedRename_AndReopeningShowsNone(bool imageRename)
        => WpfTestApplication.Run(() => RunWithImageNote((harness, view, note, image) =>
        {
            var notes = harness.Fixture.Notes;
            harness.Panel.Activate();
            var title = note.Title;
            if (imageRename)
            {
                view.BeginImageRename(image);
            }
            else
            {
                notes.IsMenuOpen = true;
                Settle(harness);
                notes.BeginRenameCommand.Execute(note);
            }

            Settle(harness);
            var box = Assert.IsAssignableFrom<TextBox>(Keyboard.FocusedElement);
            box.Text = "Never saved";

            ClickCubeOnce(harness); // closes the panel
            Assert.False(harness.Panel.IsVisible);
            Assert.False(image.IsRenamingTitle);
            Assert.Null(notes.RenamingNote);

            ClickCubeOnce(harness); // opens it again
            Settle(harness);
            Assert.True(harness.Panel.IsVisible);
            Assert.True(harness.Panel.IsActive, "An explicit open still activates the panel.");
            Assert.False(image.IsRenamingTitle);
            Assert.Null(notes.RenamingNote);
            Assert.Empty(RichDescendants(view).OfType<TextBox>().Where(item =>
                item.IsVisible && item.Name is "ImageTitleEditor" or "RenameTextBox"));
            Assert.Equal("Diagram", image.Title);
            Assert.Equal(title, note.Title);
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClosingThePanelWhileADragHidesIt_CancelsAnUnfinishedRename_AndReopeningShowsNone(bool imageRename)
        => WpfTestApplication.Run(() => RunWithImageNote((harness, view, note, image) =>
        {
            var notes = harness.Fixture.Notes;
            harness.Panel.Activate();
            var title = note.Title;
            if (imageRename)
            {
                view.BeginImageRename(image);
            }
            else
            {
                notes.IsMenuOpen = true;
                Settle(harness);
                notes.BeginRenameCommand.Execute(note);
            }

            Settle(harness);
            Assert.IsAssignableFrom<TextBox>(Keyboard.FocusedElement).Text = "Never saved";
            harness.Toolbar.Activate();
            DrainDispatcher();
            PrepareDrop(harness, DockSide.Left);
            Assert.False(harness.Panel.IsVisible); // hidden by the drag, so closing hides nothing

            harness.ViewModel.ClosePanelCommand.Execute(null);
            DrainDispatcher();
            harness.Toolbar.CompletePendingDrag();
            DrainDispatcher();
            Assert.False(harness.Panel.IsVisible);
            Assert.False(image.IsRenamingTitle);
            Assert.Null(notes.RenamingNote);

            ClickCubeOnce(harness); // opens it again
            Settle(harness);
            Assert.True(harness.Panel.IsVisible);
            Assert.False(image.IsRenamingTitle);
            Assert.Null(notes.RenamingNote);
            Assert.Empty(RichDescendants(view).OfType<TextBox>().Where(item =>
                item.IsVisible && item.Name is "ImageTitleEditor" or "RenameTextBox"));
            Assert.Equal("Diagram", image.Title);
            Assert.Equal(title, note.Title);
        }));

    [Fact]
    public void DockDrop_WhileAnotherWindowOwnsTheKeyboard_ShowsThePanelWithoutActivatingIt()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null,
                topDockLanguage: ApplicationLanguageMode.English);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            harness.Panel.ShowActivated = true; // the production setting; the fixture turns it off
            var elsewhere = new Window { Width = 120, Height = 80, Left = -9000, Top = -9000, ShowInTaskbar = false };
            try
            {
                var composer = (TextBox)((FrameworkElement)harness.Fixture.HostContent(ToolId.Translation)!)
                    .FindName("ComposerTextBox");
                harness.Panel.Activate();
                composer.Focus();
                harness.Toolbar.Activate();
                DrainDispatcher();
                PrepareDrop(harness, DockSide.Left);
                Assert.False(harness.Panel.IsVisible);

                // Focus leaves FloatingTools while the cube is still being dragged.
                elsewhere.Show();
                elsewhere.Activate();
                DrainDispatcher();
                Assert.True(elsewhere.IsActive);

                harness.Toolbar.CompletePendingDrag();
                DrainDispatcher();

                Assert.Equal(DockSide.Left, harness.Settings.WindowPlacement!.DockSide);
                Assert.True(harness.Panel.IsVisible);
                Assert.False(harness.Panel.IsActive, "The panel took the foreground from another window.");
                Assert.False(harness.Toolbar.IsActive);
                Assert.True(elsewhere.IsActive);
                Assert.True(harness.Panel.ShowActivated, "The production setting is left as it was.");
            }
            finally
            {
                elsewhere.Close();
            }
        });

    [Fact]
    public void DockCommand_WhileAnotherWindowOwnsTheKeyboard_ShowsThePanelWithoutActivatingIt()
        => WpfTestApplication.Run(() =>
        {
            using var harness = ShortcutHarness.Create(ToolId.Translation, null,
                topDockLanguage: ApplicationLanguageMode.English);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            harness.Panel.ShowActivated = true; // the production setting; the fixture turns it off
            var elsewhere = new Window { Width = 120, Height = 80, Left = -9000, Top = -9000, ShowInTaskbar = false };
            try
            {
                elsewhere.Show();
                elsewhere.Activate();
                DrainDispatcher();

                harness.Coordinator.DockTo(DockSide.Left);
                DrainDispatcher();

                Assert.Equal(DockSide.Left, harness.Settings.WindowPlacement!.DockSide);
                Assert.True(harness.Panel.IsVisible);
                Assert.False(harness.Panel.IsActive);
                Assert.True(elsewhere.IsActive);
            }
            finally
            {
                elsewhere.Close();
            }
        });

    private static void RunWithImageNote(
        Action<ShortcutHarness, NotesToolView, NoteDocument, ImageNoteBlock> body)
    {
        var assets = Path.Combine(Path.GetTempPath(), $"ft04-{Guid.NewGuid():N}");
        Directory.CreateDirectory(assets);
        var asset = $"{Guid.NewGuid():N}.png";
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(900, 500, 96, 96, PixelFormats.Bgr32, null,
            new byte[900 * 500 * 4], 900 * 4)));
        using (var file = File.Create(Path.Combine(assets, asset))) encoder.Save(file);
        var note = new NoteDocument { Title = "Docking", HasManualTitle = true };
        note.Blocks.Add(new TextNoteBlock { Text = "before the image" });
        note.Blocks.Add(new ImageNoteBlock
        {
            AssetFileName = asset, Title = "Diagram", NaturalWidth = 900, NaturalHeight = 500
        });
        note.Blocks.Add(new TextNoteBlock { Text = "after the image" });
        PanelFixture.NotesOverride = () => new NotesToolViewModel(
            new FixedNotesStore(new NotesStorageState { Notes = [note], LastOpenedNoteId = note.Id }),
            TimeSpan.FromHours(1), imageStore: new LocalNotesImageStore(assets));
        try
        {
            using var harness = ShortcutHarness.Create(ToolId.Notes, null,
                topDockLanguage: ApplicationLanguageMode.English);
            harness.Panel.Reveal.AnimationsEnabled = () => false;
            harness.Panel.ShowActivated = true; // the production setting; the fixture turns it off
            DrainDispatcher();
            var view = (NotesToolView)harness.Fixture.HostContent(ToolId.Notes)!;
            body(harness, view, note, harness.Fixture.Notes.ActiveBlocks.OfType<ImageNoteBlock>().Single());
        }
        finally
        {
            PanelFixture.NotesOverride = null;
            if (Directory.Exists(assets)) Directory.Delete(assets, recursive: true);
        }
    }

    /// <summary>A single click on the cube: it opens or closes the panel once the click is settled.</summary>
    private static void ClickCubeOnce(ShortcutHarness harness)
    {
        harness.Toolbar.Activate();
        var cube = (Button)harness.Toolbar.FindName("MainTileButton");
        cube.Focus();
        DrainDispatcher();
        cube.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); // synchronous, unlike an automation Invoke
        harness.Toolbar.CompletePendingMainClick();
        DrainDispatcher();
        DrainDispatcher();
    }

    private static void PressCubeAndDock(ShortcutHarness harness, DockShortcutClick click)
    {
        harness.Toolbar.Activate();
        ((Button)harness.Toolbar.FindName("MainTileButton")).Focus();
        DrainDispatcher();
        Assert.True(harness.Toolbar.IsActive && !harness.Panel.IsActive, "The cube did not take the keyboard.");
        harness.Toolbar.RequestDockShortcut(click);
        DrainDispatcher();
        DrainDispatcher();
    }

    private static void AssertPanelInsideWorkArea(ShortcutHarness harness, string step)
    {
        harness.Panel.UpdateLayout();
        var host = (FrameworkElement)harness.Panel.FindName("VisiblePanelHost");
        var from = host.PointToScreen(new Point());
        var to = host.PointToScreen(new Point(host.ActualWidth, host.ActualHeight));
        var placement = new WindowPlacementService();
        var work = WindowPlacementCalculator.SelectMonitor(
            placement.GetWindowBounds(new WindowInteropHelper(harness.Toolbar).Handle), placement.GetMonitors()).WorkArea;
        Assert.True(Math.Min(from.X, to.X) >= work.Left - 1 && Math.Max(from.X, to.X) <= work.Right + 1
                    && from.Y >= work.Top - 1 && to.Y <= work.Bottom + 1,
            $"{step}: panel {from}..{to} outside {work}");
    }
}
