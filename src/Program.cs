namespace NoCensor;

internal static class Program
{
    private const string MutexName = "NoCensor.SingleInstance.v1";
    private const string SignalName = "NoCensor.CaptureSignal.v1";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--demo")
        {
            ApplicationConfiguration.Initialize();
            return Demo.Run(args[1]);
        }

        using var mutex = new Mutex(true, MutexName, out bool firstInstance);
        using var signal = new EventWaitHandle(false, EventResetMode.AutoReset, SignalName);

        if (!firstInstance)
        {
            // Already running in the tray: ask that instance to start a capture
            // (not when this is just the Windows login start).
            if (!args.Any(x => x.Equals("--startup", StringComparison.OrdinalIgnoreCase))) signal.Set();
            return 0;
        }

        ApplicationConfiguration.Initialize();
        bool captureNow = args.Any(a => a.Equals("--capture", StringComparison.OrdinalIgnoreCase));
        bool startedWithWindows = args.Any(a => a.Equals("--startup", StringComparison.OrdinalIgnoreCase));
        Application.Run(new TrayContext(signal, captureNow, startedWithWindows));
        GC.KeepAlive(mutex);
        return 0;
    }
}
