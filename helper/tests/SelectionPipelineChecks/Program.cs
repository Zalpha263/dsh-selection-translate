using DshSelectionHelper.Native;
using DshSelectionHelper.Services;

var target = new TargetWindowInfo(IntPtr.Zero, IntPtr.Zero, 0, "", "", "", false, new POINT(10, 20));
var failures = 0;

await Check("clipboard text ends the pipeline before UIA", async () =>
{
    var uiaCalls = 0;
    using var service = new SelectionCaptureService(
        (_, _) => Task.FromResult(CaptureResult.Success("from clipboard", "warning")),
        (_, _) => { uiaCalls++; return Task.FromResult(CaptureResult.Success("from uia")); });
    var result = await service.CaptureAsync(target, CancellationToken.None);
    Assert(result.Status == CaptureStatus.Success, "status");
    Assert(result.Text == "from clipboard", "clipboard text should win");
    Assert(result.ClipboardWarning == "warning", "warning should be carried");
    Assert(uiaCalls == 0, "UIA must not run after clipboard text");
});

await Check("clipboard failure falls back to UIA and keeps the wait warning", async () =>
{
    var calls = new List<string>();
    using var service = new SelectionCaptureService(
        (_, _) => { calls.Add("clipboard"); return Task.FromResult(CaptureResult.Failed("no clipboard text", "partial warning")); },
        (_, _) => { calls.Add("uia"); return Task.FromResult(CaptureResult.Success("from uia")); });
    var result = await service.CaptureAsync(target, CancellationToken.None);
    Assert(result.Status == CaptureStatus.Success && result.Text == "from uia", "UIA fallback text");
    Assert(result.ClipboardWarning == "partial warning", "clipboard warning should survive fallback");
    Assert(string.Join(",", calls) == "clipboard,uia", "order " + string.Join(",", calls));
});

await Check("cancelled clipboard result never calls UIA", async () =>
{
    var uiaCalls = 0;
    using var service = new SelectionCaptureService(
        (_, _) => Task.FromResult(CaptureResult.Cancelled()),
        (_, _) => { uiaCalls++; return Task.FromResult(CaptureResult.Success("from uia")); });
    var result = await service.CaptureAsync(target, CancellationToken.None);
    Assert(result.Status == CaptureStatus.Cancelled, "status");
    Assert(uiaCalls == 0, "UIA must not run after cancellation");
});

await Check("password result never falls back to UIA", async () =>
{
    var uiaCalls = 0;
    using var service = new SelectionCaptureService(
        (_, _) => Task.FromResult(CaptureResult.Password()),
        (_, _) => { uiaCalls++; return Task.FromResult(CaptureResult.Success("from uia")); });
    var result = await service.CaptureAsync(target, CancellationToken.None);
    Assert(result.Status == CaptureStatus.Password, "status");
    Assert(uiaCalls == 0, "UIA must not run for a password result");
});

await Check("both routes failing returns the clipboard failure", async () =>
{
    using var service = new SelectionCaptureService(
        (_, _) => Task.FromResult(CaptureResult.Failed("clipboard no text")),
        (_, _) => Task.FromResult(CaptureResult.Failed("uia no text")));
    var result = await service.CaptureAsync(target, CancellationToken.None);
    Assert(result.Status == CaptureStatus.Failed, "status");
    Assert(result.Text is null && result.ErrorMessage == "clipboard no text", "clipboard failure kept");
});

await Check("a pre-cancelled turn does not read any provider", async () =>
{
    var calls = 0;
    using var service = new SelectionCaptureService(
        (_, _) => { calls++; return Task.FromResult(CaptureResult.Success("clipboard")); },
        (_, _) => { calls++; return Task.FromResult(CaptureResult.Success("uia")); });
    using var cts = new CancellationTokenSource();
    cts.Cancel();
    var result = await service.CaptureAsync(target, cts.Token);
    Assert(result.Status == CaptureStatus.Cancelled, "status");
    Assert(calls == 0, "providers must not run");
});

Console.WriteLine(failures == 0 ? "ALL CHECKS PASSED" : $"{failures} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;

async Task Check(string name, Func<Task> check)
{
    try
    {
        await check();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception exception)
    {
        failures++;
        Console.WriteLine($"FAIL {name}: {exception.Message}");
    }
}

static void Assert(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
