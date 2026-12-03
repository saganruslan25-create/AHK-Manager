using System.Windows;

namespace AHKManager;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Opacity = 1;
        Opacity = 0;
    }

    public void SetProgress(double percent, string status)
    {
        LoadingStatusText.Text = status;
        LoadingProgressBar.IsIndeterminate = false;
        LoadingProgressBar.Value = Math.Clamp(percent, 0, 100);
        LoadingPercentText.Text = $"{LoadingProgressBar.Value:0}%";
    }
}
