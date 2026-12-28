using Hwans.Wpf.Controls;
using NetThrottle.App.Localization;

namespace NetThrottle.App;

/// <summary>Base of this app's windows: the shared themed window with translated names for the
/// caption buttons (read by screen readers and shown as tooltips).</summary>
public class AppWindow : ThemedWindow
{
    public AppWindow()
    {
        SetResourceReference(StyleProperty, "ThemedWindowStyle");
        FontSize = 13;
        UpdateCaptionNames();
        LocalizationService.Instance.LanguageChanged += UpdateCaptionNames;
    }

    protected override void OnClosed(EventArgs e)
    {
        LocalizationService.Instance.LanguageChanged -= UpdateCaptionNames;
        base.OnClosed(e);
    }

    private void UpdateCaptionNames()
    {
        foreach (string name in (string[])["Minimize", "Maximize", "Restore", "Close"])
            Resources[$"Win_{name}Text"] = LocalizationService.Instance[$"Window.{name}"];
    }
}
