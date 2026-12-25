using System.Runtime.InteropServices;

namespace Backlog;

static class Program
{
    /// <summary>
    /// Backlog.exe
    /// Backlog.exe --install | --uninstall [--quiet]
    /// </summary>
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (Installer.Handle(args)) return;
        var file = Path.GetFullPath(Store.DefaultPath());
        // One window per database. Starting it again brings that window to the front.
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, Signal(file, "show"), out var first);
        if (!first) { AllowSetForegroundWindow(-1); show.Set(); return; }
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, Signal(file, "quit"));
        try
        {
            using var store = new Store(file);
            using var window = new MainWindow(store);
            On(show, window, window.ComeForward);
            On(quit, window, window.Close);
            Application.Run(window);
        }
        catch (Exception e)
        {
            MessageBox.Show($"Backlog can't open its database:\n{file}\n\n{e.Message}", "Backlog", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    static string Signal(string file, string what) =>
        "Backlog-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(file).ToLowerInvariant())))[..16] + "-" + what;

    static void On(EventWaitHandle signal, Form window, Action action) =>
        ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => { try { window.BeginInvoke(action); } catch (InvalidOperationException) { } }, null, -1, false);

    /// <summary>Closes the window on this database, if there is one, and waits until it has saved and is gone.</summary>
    public static void CloseRunning(string file)
    {
        if (!EventWaitHandle.TryOpenExisting(Signal(file, "quit"), out var quit)) return;
        using (quit) quit.Set();
        for (var i = 0; i < 40 && EventWaitHandle.TryOpenExisting(Signal(file, "show"), out var there); i++) { there.Dispose(); Thread.Sleep(250); }
    }

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
}
