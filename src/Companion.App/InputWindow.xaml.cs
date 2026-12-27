using System.Windows;
using System.Windows.Input;

namespace Companion;

public partial class InputWindow : Window
{
    public string? Text { get; private set; }

    public InputWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Box.Focus();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Text = Box.Text;
            DialogResult = true;
        }
        else if (e.Key == Key.Escape)
        {
            DialogResult = false;
        }
    }
}
