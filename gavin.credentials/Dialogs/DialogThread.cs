using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace Gavin.Credentials.Dialogs;

public static class DialogThread
{
    private static readonly BlockingCollection<Action> Work = [];
    private static readonly Lock StartLock = new();
    private static Thread? _thread;

    public static bool CanShowWindows =>
        OperatingSystem.IsWindows()
        && Environment.UserInteractive
        && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"))
        && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TF_BUILD"));

    public static T Run<T>(Func<T> work)
    {
        EnsureStarted();

        var result = default(T)!;
        Exception? error = null;
        using var done = new ManualResetEventSlim();

        Work.Add(() =>
        {
            try
            {
                result = work();
            }
            catch (Exception exception)
            {
                error = exception;
            }
            finally
            {
                done.Set();
            }
        });

        done.Wait();

        if (error is not null)
            ExceptionDispatchInfo.Throw(error);

        return result;
    }

    public static void RunUntilClosed(Window window)
    {
        using var closed = new CancellationTokenSource();
        window.Closed += (_, _) => closed.Cancel();
        window.Show();
        window.Activate();
        Dispatcher.UIThread.MainLoop(closed.Token);
    }

    private static void EnsureStarted()
    {
        lock (StartLock)
        {
            if (_thread is not null)
                return;

            _thread = new Thread(() =>
            {
                AppBuilder.Configure<Application>().UsePlatformDetect().SetupWithoutStarting();
                Application.Current!.Styles.Add(new FluentTheme());

                foreach (var action in Work.GetConsumingEnumerable())
                    action();
            })
            {
                IsBackground = true,
                Name = "gavin dialogs",
            };

            if (OperatingSystem.IsWindows())
                _thread.SetApartmentState(ApartmentState.STA);

            _thread.Start();
        }
    }
}
