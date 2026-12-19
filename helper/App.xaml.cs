using System.Windows;
using System.Windows.Threading;
using DshSelectionHelper.Core;

namespace DshSelectionHelper;

public partial class App : Application
{
    private AppController? _controller;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        if (!HelperEnvironment.TryRead(out var environment) || environment is null)
        {
            Diagnostics.Log("missing DSH_SELECTION_TRANSLATE_TOKEN");
            Shutdown(2);
            return;
        }

        _controller = new AppController(Dispatcher, environment);
        _ = StartControllerAsync(_controller);
    }

    private static async Task StartControllerAsync(AppController controller)
    {
        try
        {
            await controller.StartAsync();
        }
        catch (OperationCanceledException)
        {
            controller.RequestExit("startup-cancelled");
        }
        catch (Exception exception)
        {
            Diagnostics.LogException("helper startup", exception);
            controller.RequestExit("startup-failed");
        }
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Diagnostics.LogException("ui exception", e.Exception);
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            Diagnostics.LogException("domain exception", exception);
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        Diagnostics.LogException("task exception", e.Exception);
        e.SetObserved();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _controller?.Dispose();
        _controller = null;
        base.OnExit(e);
    }
}
