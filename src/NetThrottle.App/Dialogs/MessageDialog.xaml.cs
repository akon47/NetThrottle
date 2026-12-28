using System.Windows;
using NetThrottle.App.Localization;

namespace NetThrottle.App.Dialogs;

public enum MessageKind { Info, Error, Question }

/// <summary>Themed replacement for the system message box. Question shows
/// Yes/No (returns true on Yes); Info/Error show a single OK.</summary>
public partial class MessageDialog : AppWindow
{
    public MessageDialog(string title, string message, MessageKind kind)
    {
        InitializeComponent();

        var loc = LocalizationService.Instance;
        Title = title;
        MessageText.Text = message;

        // Segoe Fluent Icons: error badge, question, info.
        Glyph.Text = kind switch { MessageKind.Error => "\uEA39", MessageKind.Question => "\uE9CE", _ => "\uE946" };
        Glyph.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty,
            kind == MessageKind.Error ? "DangerBrush" : "AccentTextBrush");

        bool question = kind == MessageKind.Question;
        if (!question) PrimaryButton.IsCancel = true; // Escape closes it too
        PrimaryButton.Content = loc[question ? "Dialog.Yes" : "Dialog.Ok"];
        if (question)
        {
            SecondaryButton.Content = loc["Dialog.No"];
            SecondaryButton.Visibility = Visibility.Visible;
        }
    }

    private void Primary_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Secondary_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
