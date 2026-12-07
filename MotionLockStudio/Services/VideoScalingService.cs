namespace MotionLockStudio.Services;

public enum VideoScalingMode
{
    SmartFill,
    Uniform,
    Fill
}

public sealed record VideoLayoutResult(
    VideoScalingMode Mode,
    double ScaleFactor,
    int CropLeft,
    int CropTop,
    int CropWidth,
    int CropHeight,
    string? LibVlcCropGeometry,
    string? LibVlcAspectRatio,
    bool HasBlackBars,
    bool IsDistorted);

/// <summary>
/// Computes aspect-ratio-preserving SmartFill (uniform cover + symmetric center crop),
/// Uniform (letterbox fit), and Fill (stretch) parameters for LibVLC and WPF containers.
/// </summary>
public static class VideoScalingService
{
    public static VideoScalingMode ParseMode(string? mode) => mode switch
    {
        "Uniform" => VideoScalingMode.Uniform,
        "Fill" => VideoScalingMode.Fill,
        _ => VideoScalingMode.SmartFill
    };

    public static VideoLayoutResult CalculateLayout(
        int videoWidth,
        int videoHeight,
        int targetWidth,
        int targetHeight,
        VideoScalingMode mode)
    {
        if (videoWidth <= 0 || videoHeight <= 0 || targetWidth <= 0 || targetHeight <= 0)
        {
            return new VideoLayoutResult(
                mode, 1.0, 0, 0, Math.Max(0, videoWidth), Math.Max(0, videoHeight),
                null, null, false, false);
        }

        double videoAspect = (double)videoWidth / videoHeight;
        double targetAspect = (double)targetWidth / targetHeight;
        bool aspectsDiffer = Math.Abs(videoAspect - targetAspect) > 0.002;

        if (mode == VideoScalingMode.Uniform)
        {
            double fitScale = Math.Min((double)targetWidth / videoWidth, (double)targetHeight / videoHeight);
            return new VideoLayoutResult(
                VideoScalingMode.Uniform,
                fitScale,
                0, 0, videoWidth, videoHeight,
                LibVlcCropGeometry: null,
                LibVlcAspectRatio: null,
                HasBlackBars: aspectsDiffer,
                IsDistorted: false);
        }

        if (mode == VideoScalingMode.Fill)
        {
            double fillScaleX = (double)targetWidth / videoWidth;
            double fillScaleY = (double)targetHeight / videoHeight;
            return new VideoLayoutResult(
                VideoScalingMode.Fill,
                Math.Max(fillScaleX, fillScaleY),
                0, 0, videoWidth, videoHeight,
                LibVlcCropGeometry: null,
                LibVlcAspectRatio: aspectsDiffer ? $"{targetWidth}:{targetHeight}" : null,
                HasBlackBars: false,
                IsDistorted: aspectsDiffer);
        }

        // SmartFill: scale uniformly until the entire target area is covered,
        // then crop excess edges symmetrically around the center.
        double coverScale = Math.Max((double)targetWidth / videoWidth, (double)targetHeight / videoHeight);

        int cropWidth = videoWidth;
        int cropHeight = videoHeight;
        int cropLeft = 0;
        int cropTop = 0;

        if (videoAspect > targetAspect)
        {
            // Video is wider than target -> crop left & right symmetrically.
            cropWidth = Math.Clamp((int)Math.Round(videoHeight * targetAspect), 1, videoWidth);
            cropLeft = (videoWidth - cropWidth) / 2;
        }
        else if (videoAspect < targetAspect)
        {
            // Video is taller than target -> crop top & bottom symmetrically.
            cropHeight = Math.Clamp((int)Math.Round(videoWidth / targetAspect), 1, videoHeight);
            cropTop = (videoHeight - cropHeight) / 2;
        }

        // Reduce ratio using GCD for clean LibVLC crop geometry string (e.g. "16:10", "21:9").
        string? cropGeometry = null;
        if (aspectsDiffer)
        {
            int g = Gcd(targetWidth, targetHeight);
            cropGeometry = $"{targetWidth / g}:{targetHeight / g}";
        }

        return new VideoLayoutResult(
            VideoScalingMode.SmartFill,
            coverScale,
            cropLeft,
            cropTop,
            cropWidth,
            cropHeight,
            LibVlcCropGeometry: cropGeometry,
            LibVlcAspectRatio: null,
            HasBlackBars: false,
            IsDistorted: false);
    }

    private static int Gcd(int a, int b)
    {
        a = Math.Abs(a);
        b = Math.Abs(b);
        while (b != 0)
        {
            int t = a % b;
            a = b;
            b = t;
        }
        return Math.Max(1, a);
    }
}
