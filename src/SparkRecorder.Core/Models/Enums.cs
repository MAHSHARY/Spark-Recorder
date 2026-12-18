namespace SparkRecorder.Core.Models;

public enum RecordingMode
{
    FullScreen,
    SelectArea,
    CustomRegion,
    SpecificWindow,
    ApplicationWindow,
    MultipleDisplay
}

public enum VideoResolutionPreset
{
    Original,
    P480,
    P720,
    P1080,
    P1440,
    Uhd4K
}

public enum VideoContainerFormat
{
    Mp4,
    Mkv,
    Mov,
    Avi
}

public enum VideoCodec
{
    H264,
    H265,
    Av1
}

public enum QualityPreset
{
    Low,
    Medium,
    High,
    Ultra,
    Custom
}

public enum HardwareEncoderType
{
    Auto,
    Nvenc,
    QuickSync,
    Amf,
    MediaFoundation,
    Software
}

public enum CaptureBackendPreference
{
    Auto,
    WindowsGraphicsCapture,
    DesktopDuplication,
    GdiFallback
}

public enum RecordingState
{
    Idle,
    Preparing,
    Recording,
    Paused,
    Finalizing,
    Error
}

public enum AudioCaptureMode
{
    None,
    SystemAudio,
    Microphone,
    SystemAndMicrophone
}

public enum ScreenshotMode
{
    FullScreen,
    SelectedArea,
    ActiveWindow
}

public enum ScreenshotFormat
{
    Png,
    Jpg,
    Bmp
}

public enum AppThemeMode
{
    Dark,
    Light,
    System
}

public enum WebcamShape
{
    RoundedRectangle,
    Circle
}

public enum WebcamCorner
{
    BottomRight,
    BottomLeft,
    TopRight,
    TopLeft,
    Custom
}

public enum AnnotationToolType
{
    None,
    Pen,
    Highlighter,
    Arrow,
    Rectangle,
    Circle,
    Text,
    LaserPointer,
    Eraser
}

public enum RecordingSortField
{
    DateDescending,
    DateAscending,
    NameAscending,
    NameDescending,
    DurationDescending,
    SizeDescending
}

public enum AudioExtractFormat
{
    Mp3,
    Wav,
    Aac,
    Flac
}

public enum LogLevel
{
    Debug,
    Info,
    Warning,
    Error
}
