namespace DshSelectionHelper.Services;

internal enum CaptureStatus
{
    Success,
    Failed,
    Password,
    Cancelled
}

internal sealed record CaptureResult(
    CaptureStatus Status,
    string? Text = null,
    string? ErrorMessage = null,
    string? ClipboardWarning = null)
{
    public static CaptureResult Success(string text, string? clipboardWarning = null)
    {
        return new CaptureResult(CaptureStatus.Success, text, null, clipboardWarning);
    }

    public static CaptureResult Failed(string message, string? clipboardWarning = null)
    {
        return new CaptureResult(CaptureStatus.Failed, null, message, clipboardWarning);
    }

    public static CaptureResult Password()
    {
        return new CaptureResult(CaptureStatus.Password, null, "无法读取密码框中的内容");
    }

    public static CaptureResult Cancelled()
    {
        return new CaptureResult(CaptureStatus.Cancelled);
    }
}
