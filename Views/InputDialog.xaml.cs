using System.Windows;
using DeskDrawer.Services;

namespace DeskDrawer.Views;

public partial class InputDialog : Window
{
    public InputDialog()
    {
        InitializeComponent();
        WindowTheme.ApplyTitleBar(this);
    }

    public string Value => TxtValue.Text.Trim();

    /// Returns the entered text, or null when cancelled. reference decides which monitor the dialog is centered on.
    public static string? Show(string title, string prompt, string initial, DeskDrawer.Services.Native.POINT reference)
    {
        var dialog = new InputDialog { Title = title };
        dialog.PromptText.Text = prompt;
        dialog.TxtValue.Text = initial;
        DeskDrawer.Services.DialogPlacement.CenterOn(dialog, reference);
        dialog.Loaded += (_, _) =>
        {
            dialog.TxtValue.SelectAll();
            dialog.TxtValue.Focus();
        };
        return dialog.ShowDialog() == true ? dialog.Value : null;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (Value.Length == 0)
        {
            return;
        }
        DialogResult = true;
    }
}
