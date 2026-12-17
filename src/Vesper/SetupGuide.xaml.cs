using System.Windows;
using System.Windows.Input;

namespace Vesper;

public partial class SetupGuide : Window
{
    public SetupGuide()
    {
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        Television.IsChecked = true;
        Loaded += (_, _) => Television.Focus();
    }

    private void ChangePage(object sender, RoutedEventArgs e) => Pages.ScrollToTop();

    private void Move(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}
