using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MotionLockStudio.Services.Experimental;

/// <summary>
/// Real WPF XAML Image target backed by a single reusable WriteableBitmap (bounded memory).
/// Supports SmartFill (UniformToFill), Fit (Uniform), Stretch (Fill), and original-source restoration.
/// </summary>
public sealed class WpfWriteableBitmapXamlTarget : IXamlBackgroundTarget
{
    private readonly Image _targetImage;
    private ImageSource? _originalSource;
    private Stretch _originalStretch;
    private bool _capturedOriginal;
    private WriteableBitmap? _writeableBitmap;
    private int _bitmapWidth;
    private int _bitmapHeight;

    public bool IsAttached { get; private set; }
    public bool SimulateDeviceLoss { get; set; }
    public long FramesApplied { get; private set; }
    public Stretch ActiveStretch => _targetImage.Stretch;

    public WpfWriteableBitmapXamlTarget(Image targetImage)
    {
        _targetImage = targetImage ?? throw new ArgumentNullException(nameof(targetImage));
    }

    public bool CaptureOriginalState()
    {
        if (SimulateDeviceLoss) return false;

        _originalSource = _targetImage.Source;
        _originalStretch = _targetImage.Stretch;
        _capturedOriginal = true;
        IsAttached = true;
        return true;
    }

    public void ApplyScalingMode(VideoScalingMode scalingMode)
    {
        _targetImage.Stretch = scalingMode switch
        {
            VideoScalingMode.Uniform => Stretch.Uniform,
            VideoScalingMode.Fill => Stretch.Fill,
            _ => Stretch.UniformToFill // SmartFill
        };
    }

    public bool ApplyFrame(int width, int height, ReadOnlySpan<byte> bgraPixels)
    {
        if (!IsAttached || SimulateDeviceLoss || width <= 0 || height <= 0)
            return false;

        int required = checked(width * height * 4);
        if (bgraPixels.Length < required)
            return false;

        try
        {
            if (_writeableBitmap is null || _bitmapWidth != width || _bitmapHeight != height)
            {
                _writeableBitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgra32, null);
                _bitmapWidth = width;
                _bitmapHeight = height;
                _targetImage.Source = _writeableBitmap;
            }

            _writeableBitmap.Lock();
            try
            {
                unsafe
                {
                    fixed (byte* srcPtr = bgraPixels)
                    {
                        var backPtr = (byte*)_writeableBitmap.BackBuffer;
                        int stride = _writeableBitmap.BackBufferStride;
                        int srcStride = width * 4;
                        if (stride == srcStride)
                        {
                            Buffer.MemoryCopy(srcPtr, backPtr, required, required);
                        }
                        else
                        {
                            for (int y = 0; y < height; y++)
                            {
                                Buffer.MemoryCopy(
                                    srcPtr + (y * srcStride),
                                    backPtr + (y * stride),
                                    stride,
                                    srcStride);
                            }
                        }
                    }
                }
                _writeableBitmap.AddDirtyRect(new Int32Rect(0, 0, width, height));
            }
            finally
            {
                _writeableBitmap.Unlock();
            }

            if (!ReferenceEquals(_targetImage.Source, _writeableBitmap))
                _targetImage.Source = _writeableBitmap;

            FramesApplied++;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool RestoreOriginalState()
    {
        IsAttached = false;
        if (_capturedOriginal)
        {
            _targetImage.Source = _originalSource;
            _targetImage.Stretch = _originalStretch;
        }
        _writeableBitmap = null;
        _bitmapWidth = 0;
        _bitmapHeight = 0;
        return true;
    }
}
