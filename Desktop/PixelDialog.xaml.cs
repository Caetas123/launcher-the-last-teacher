using System.Windows;

namespace LastTeacher.Desktop;

internal partial class PixelDialog : Window
{
    public PixelDialog()
    {
        InitializeComponent();
    }

    private void CloseClicked(object sender, RoutedEventArgs args) => Close();
}
