using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NetThrottle.App;

/// <summary>Interaction logic for MainWindow.xaml. All behavior lives in the view model.</summary>
public partial class MainWindow : AppWindow
{
    public MainWindow()
    {
        InitializeComponent();
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        new SettingsWindow { Owner = this, DataContext = DataContext }.ShowDialog();
    }

    /// <summary>Enter applies a limit without leaving its box, Escape brings the old one back.</summary>
    private void OnLimitKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || e.Key is not (Key.Enter or Key.Escape)) return;

        var binding = box.GetBindingExpression(TextBox.TextProperty);
        if (e.Key == Key.Enter) binding?.UpdateSource();
        else binding?.UpdateTarget();
        box.SelectAll();
        e.Handled = true;
    }
}
