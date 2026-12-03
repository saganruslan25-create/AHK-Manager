using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Media;

namespace AHKManager;

public enum NotificationLevel
{
    Information,
    Success,
    Warning,
    Error
}

public sealed record AppNotification(string Title, string Message, NotificationLevel Level);

public static class AppNotificationService
{
    public static event Action<AppNotification>? NotificationRequested;

    public static void Show(
        string message,
        NotificationLevel level = NotificationLevel.Information,
        string? title = null)
    {
        NotificationRequested?.Invoke(new AppNotification(
            title ?? UiPreferences.Get($"Notification{level}"),
            message,
            level));
    }
}

public enum AppDialogChoice
{
    Ok,
    Yes,
    No,
    Cancel
}

public static class AppDialogService
{
    public static void Alert(Window? owner, string title, string message)
    {
        _ = Show(owner, title, message, false, false);
    }

    public static AppDialogChoice Confirm(
        Window? owner,
        string title,
        string message,
        bool allowCancel = false)
    {
        return Show(owner, title, message, true, allowCancel);
    }

    private static AppDialogChoice Show(
        Window? owner,
        string title,
        string message,
        bool isConfirmation,
        bool allowCancel)
    {
        var foreground = FindBrush("Theme.TextPrimary", Brushes.White);
        var secondary = FindBrush("Theme.TextSecondary", Brushes.LightGray);
        var panel = FindBrush("Theme.PanelBackground", new SolidColorBrush(Color.FromRgb(32, 34, 40)));
        var borderBrush = FindBrush("Theme.Border", new SolidColorBrush(Color.FromRgb(65, 68, 75)));
        var accent = FindBrush("Theme.Accent", new SolidColorBrush(Color.FromRgb(110, 92, 230)));
        var accentForeground = FindBrush("Theme.AccentForeground", Brushes.Black);
        var surface = FindBrush("Theme.SurfaceBackground", new SolidColorBrush(Color.FromRgb(43, 45, 52)));
        var dialog = new Window
        {
            Owner = owner,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            MinHeight = 170,
            MaxWidth = 540,
            WindowStartupLocation = owner is null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            Foreground = foreground,
            FontFamily = new FontFamily("Segoe UI"),
            Opacity = 0
        };
        var result = AppDialogChoice.Cancel;
        var layout = new Grid { Margin = new Thickness(22) };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var heading = new TextBlock
        {
            Text = title,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = foreground,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        header.Children.Add(heading);
        var closeButton = new Button
        {
            Content = "×",
            Width = 30,
            Height = 30,
            Margin = new Thickness(12, 0, 0, 0),
            Background = surface,
            Foreground = secondary,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            FontSize = 18,
            Cursor = System.Windows.Input.Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Top,
            Template = CreateButtonTemplate()
        };
        closeButton.Click += (_, _) => dialog.Close();
        Grid.SetColumn(closeButton, 1);
        header.Children.Add(closeButton);
        header.MouseLeftButtonDown += (_, args) =>
        {
            if (args.OriginalSource is not Button
                && args.ButtonState == System.Windows.Input.MouseButtonState.Pressed)
            {
                dialog.DragMove();
            }
        };
        layout.Children.Add(header);

        var body = new TextBlock
        {
            Text = message,
            FontSize = 12,
            Foreground = secondary,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18,
            Margin = new Thickness(0, 0, 0, 22)
        };
        Grid.SetRow(body, 1);
        layout.Children.Add(body);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Grid.SetRow(buttons, 2);
        layout.Children.Add(buttons);

        if (!isConfirmation)
        {
            AddButton(buttons, UiPreferences.Get("DialogOk"), accent, accentForeground, AppDialogChoice.Ok);
            var okButton = buttons.Children.OfType<Button>().Single();
            okButton.IsCancel = true;
            okButton.IsDefault = true;
        }
        else
        {
            AddButton(buttons, UiPreferences.Get("DialogYes"), accent, accentForeground, AppDialogChoice.Yes);
            AddButton(buttons, UiPreferences.Get("DialogNo"), surface, foreground, AppDialogChoice.No);
            if (allowCancel)
            {
                AddButton(buttons, UiPreferences.Get("DialogCancel"), surface, secondary, AppDialogChoice.Cancel);
            }

            if (allowCancel)
            {
                buttons.Children.OfType<Button>().Last().IsCancel = true;
                buttons.Children.OfType<Button>().Last().IsDefault = true;
            }
            else
            {
                var noButton = buttons.Children.OfType<Button>().Last();
                noButton.IsCancel = true;
                noButton.IsDefault = true;
            }
        }

        var frame = new Border
        {
            Background = panel,
            BorderBrush = borderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Child = layout,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                Opacity = 0.28,
                BlurRadius = 24,
                ShadowDepth = 5
            }
        };
        dialog.Content = frame;
        dialog.Loaded += (_, _) => dialog.BeginAnimation(
            UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
        dialog.ShowDialog();
        return result;

        void AddButton(
            Panel parent,
            string label,
            Brush background,
            Brush textBrush,
            AppDialogChoice choice)
        {
            var button = new Button
            {
                Content = label,
                MinWidth = 78,
                Padding = new Thickness(15, 8, 15, 8),
                Margin = new Thickness(8, 0, 0, 0),
                Background = background,
                Foreground = textBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                FontWeight = FontWeights.SemiBold,
                Cursor = System.Windows.Input.Cursors.Hand,
                Template = CreateButtonTemplate()
            };
            button.Click += (_, _) =>
            {
                result = choice;
                dialog.Close();
            };
            parent.Children.Add(button);
        }

        static ControlTemplate CreateButtonTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "ButtonSurface";
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);

            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.82, "ButtonSurface"));
            template.Triggers.Add(hover);
            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(UIElement.OpacityProperty, 0.68, "ButtonSurface"));
            template.Triggers.Add(pressed);
            return template;
        }

        static Brush FindBrush(string key, Brush fallback)
        {
            return Application.Current?.TryFindResource(key) as Brush ?? fallback;
        }
    }
}
