using System.Windows;
using FloatingTools.App.Controls;

namespace FloatingTools.Tests.Controls;

public sealed class NoteDirectionalTextHistoryTests
{
    [Theory]
    [InlineData("English line\nsecond line")]
    [InlineData("שלום עולם")]
    [InlineData("שלום WPF 123\nhttps://example.test")]
    public void NativeUndoRedo_RestoresTextAndKeepsTheSameEditor(string replacement)
    {
        WpfTestApplication.Run(() =>
        {
            var editor = new NoteDirectionalTextBox { Text = "before" };
            var window = new Window
            {
                Content = editor, Width = 200, Height = 100,
                ShowActivated = false, ShowInTaskbar = false,
                Left = -10000, Top = -10000
            };
            try
            {
                window.Show();
                editor.Focus();
                editor.SelectAll();
                editor.SelectedText = replacement;
                Assert.Same(editor, window.Content);
                Assert.True(editor.CanUndo);

                editor.Undo();
                Assert.Equal("before", editor.Text);
                Assert.True(editor.CanRedo);
                editor.Redo();
                Assert.Equal(replacement, editor.Text);

                editor.Undo();
                editor.SelectAll();
                editor.SelectedText = "new branch";
                Assert.False(editor.CanRedo);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
