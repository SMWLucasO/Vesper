using System.Windows;
using System.Windows.Input;

namespace Vesper;

public partial class Prompt : Window
{
    public Prompt(Window? owner, string title, string detail, string confirm, string? initial = null)
    {
        InitializeComponent();
        if (owner != null) Owner = owner;
        // Keep the action buttons visible on short or scaled displays.
        Details.MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height - (initial == null ? 225 : 280), 120, 550);
        Heading.Text = Title = title;
        Detail.Text = detail;
        Confirm.Content = confirm;
        if (initial == null)
        {
            InputBox.Visibility = Visibility.Collapsed;
            Cancel.Visibility = Visibility.Collapsed;
        }
        else
        {
            Input.Text = initial;
            Input.SelectAll();
            Loaded += (_, _) => Input.Focus();
        }
    }

    public string? Ask() => ShowDialog() == true ? Input.Text.Trim() : null;

    private void Move(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    private void Accept(object sender, RoutedEventArgs e) => DialogResult = true;
}
