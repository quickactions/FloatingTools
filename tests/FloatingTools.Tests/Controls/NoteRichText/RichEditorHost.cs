using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FloatingTools.App.Controls.NoteRichText;
using FloatingTools.App.Models;
using FloatingTools.App.Notes.MathInput;

namespace FloatingTools.Tests.Controls.NoteRichText;

/// <summary>A rich text editor bound to one TextNoteBlock in a real window.</summary>
internal sealed class RichEditorHost : IDisposable
{
    public RichEditorHost(TextNoteBlock block, double width = 480)
    {
        Block = block;
        Editor = new NoteRichTextEditor
        {
            FontFamily = new FontFamily("Segoe UI"), FontSize = 15, Padding = new Thickness(16, 5, 16, 5), BorderThickness = new Thickness(0),
            DataContext = block
        };
        Window = new Window
        {
            Content = Editor, Width = width, Height = 400, Left = -10000, Top = -10000,
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false
        };
        Window.Show();
        Window.Activate();
        Editor.Focus();
        Drain();
    }

    public RichEditorHost(string text, List<InlineMathInput>? inputs = null, bool escapes = false, double width = 480)
        : this(new TextNoteBlock { Text = text, MathInputs = inputs, MathEscapes = escapes }, width)
    {
    }

    public TextNoteBlock Block { get; }
    public NoteRichTextEditor Editor { get; }
    public Window Window { get; }

    public IReadOnlyList<InlineFormulaElement> Formulas => Editor.FormulaElements.ToList();

    public void Drain()
    {
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, () => { });
        Window.UpdateLayout();
    }

    public void Focus()
    {
        Window.Activate();
        Editor.Focus();
        Assert.True(ReferenceEquals(Editor, Keyboard.FocusedElement), "the routed input path needs keyboard focus in the editor");
    }

    /// <summary>Types like the keyboard: text compositions, and Space/Enter as key presses.</summary>
    public void Type(string text)
    {
        Focus();
        foreach (var character in text)
        {
            SyntheticTyping.Prepare(Editor);
            if (character == ' ') Key(System.Windows.Input.Key.Space);
            else if (character == '\n') Key(System.Windows.Input.Key.Enter);
            else TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, Editor, character.ToString()));
            Drain();
        }
    }

    /// <summary>A key press through the input manager, with no modifier held.</summary>
    public void Key(Key key)
    {
        Focus();
        SyntheticTyping.Prepare(Editor);
        var source = PresentationSource.FromVisual(Editor)!;
        InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Drain();
    }

    /// <summary>A routed command, as its shortcut would raise it (Ctrl+C, Shift+Right…).</summary>
    public void Execute(RoutedCommand command)
    {
        Focus();
        Assert.True(command.CanExecute(null, Editor), $"{command.Name} cannot execute");
        command.Execute(null, Editor);
        Drain();
    }

    /// <summary>Fast typing: every key is sent before RichTextBox applies any of them.</summary>
    public void TypeFast(string text)
    {
        Focus();
        var source = PresentationSource.FromVisual(Editor)!;
        foreach (var character in text)
        {
            SyntheticTyping.Prepare(Editor);
            if (character == ' ')
                InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Space) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            else TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, Editor, character.ToString()));
        }

        Drain();
    }

    /// <summary>Typing into whatever has keyboard focus (a formula's source box).</summary>
    public void TypeIntoFocused(string text)
    {
        foreach (var character in text)
        {
            SyntheticTyping.Prepare(Keyboard.FocusedElement);
            TextCompositionManager.StartComposition(new TextComposition(InputManager.Current, (IInputElement)Keyboard.FocusedElement, character.ToString()));
            Drain();
        }
    }

    /// <summary>A key press to whatever has keyboard focus.</summary>
    public void KeyToFocused(Key key)
    {
        SyntheticTyping.Prepare(Keyboard.FocusedElement);
        var source = PresentationSource.FromVisual((Visual)Keyboard.FocusedElement)!;
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        InputManager.Current.ProcessInput(args);
        Drain();
    }

    public void Dispose() => Window.Close();
}
