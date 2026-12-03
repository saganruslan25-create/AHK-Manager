using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AHKManager;

public partial class AvatarCropWindow : Window
{
    private const double PreviewSize = 256;
    private const int OutputSize = 512;

    private readonly BitmapSource _source;
    private Point _dragStart;
    private Point _imageStart;
    private double _displayScale;
    private bool _isReady;

    public AvatarCropWindow(BitmapSource source)
    {
        InitializeComponent();
        _source = source ?? throw new ArgumentNullException(nameof(source));
        CropImage.Source = source;
    }

    public byte[]? CroppedAvatarBytes { get; private set; }

    private void AvatarCropWindow_Loaded(object sender, RoutedEventArgs e)
    {
        _isReady = true;
        UpdateImageLayout(keepCenter: false);
    }

    private void ZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isReady)
        {
            UpdateImageLayout(keepCenter: true);
        }
    }

    private void PreviewViewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragStart = e.GetPosition(PreviewViewport);
        _imageStart = new Point(Canvas.GetLeft(CropImage), Canvas.GetTop(CropImage));
        PreviewViewport.CaptureMouse();
        e.Handled = true;
    }

    private void PreviewViewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!PreviewViewport.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var position = e.GetPosition(PreviewViewport);
        SetImagePosition(
            _imageStart.X + position.X - _dragStart.X,
            _imageStart.Y + position.Y - _dragStart.Y);
    }

    private void PreviewViewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (PreviewViewport.IsMouseCaptured)
        {
            PreviewViewport.ReleaseMouseCapture();
        }
    }

    private void PreviewViewport_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var zoomStep = e.Delta > 0 ? 0.1 : -0.1;
        ZoomSlider.Value = Math.Clamp(
            ZoomSlider.Value + zoomStep,
            ZoomSlider.Minimum,
            ZoomSlider.Maximum);
        e.Handled = true;
    }

    private void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            CroppedAvatarBytes = CreateCroppedAvatar();
            DialogResult = true;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or IOException
            or InvalidOperationException
            or NotSupportedException)
        {
            AppDialogService.Alert(
                this,
                UiPreferences.Get("AvatarCropTitle"),
                $"{UiPreferences.Get("AvatarInvalid")}\n{exception.Message}");
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void UpdateImageLayout(bool keepCenter)
    {
        var center = keepCenter
            ? new Point(
                Canvas.GetLeft(CropImage) + CropImage.Width / 2,
                Canvas.GetTop(CropImage) + CropImage.Height / 2)
            : new Point(PreviewSize / 2, PreviewSize / 2);

        _displayScale = Math.Max(
            PreviewSize / _source.PixelWidth,
            PreviewSize / _source.PixelHeight) * ZoomSlider.Value;
        CropImage.Width = _source.PixelWidth * _displayScale;
        CropImage.Height = _source.PixelHeight * _displayScale;
        SetImagePosition(
            center.X - CropImage.Width / 2,
            center.Y - CropImage.Height / 2);
    }

    private void SetImagePosition(double left, double top)
    {
        var minLeft = Math.Min(PreviewSize - CropImage.Width, 0);
        var minTop = Math.Min(PreviewSize - CropImage.Height, 0);
        Canvas.SetLeft(CropImage, Math.Clamp(left, minLeft, 0));
        Canvas.SetTop(CropImage, Math.Clamp(top, minTop, 0));
    }

    private byte[] CreateCroppedAvatar()
    {
        var cropSize = Math.Clamp(
            (int)Math.Round(PreviewSize / _displayScale),
            1,
            Math.Min(_source.PixelWidth, _source.PixelHeight));
        var left = (int)Math.Round(-Canvas.GetLeft(CropImage) / _displayScale);
        var top = (int)Math.Round(-Canvas.GetTop(CropImage) / _displayScale);
        left = Math.Clamp(left, 0, _source.PixelWidth - cropSize);
        top = Math.Clamp(top, 0, _source.PixelHeight - cropSize);

        var cropped = new CroppedBitmap(
            _source,
            new Int32Rect(left, top, cropSize, cropSize));
        var resized = new TransformedBitmap(
            cropped,
            new ScaleTransform((double)OutputSize / cropSize, (double)OutputSize / cropSize));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(resized));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }
}
