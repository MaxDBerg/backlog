using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Backlog;

/// <summary>The window: one WebView2 showing ui\index.html, which asks for everything through Api.</summary>
sealed class MainWindow : Form
{
    const string Home = "https://app.backlog/"; // not a real address: answered from the files inside the exe
    readonly Store store;
    readonly Api api;
    readonly string dir;
    readonly System.Windows.Forms.Timer watch = new() { Interval = 1000 };
    WebView2? web;
    CoreWebView2Environment? env;
    long seen;
    bool saved;

    // The Git copy: some seconds after the last change, so a burst of changes becomes one commit.
    readonly GitCopy git;
    DateTime? changed, firstChange, retry;
    bool syncing;

    public MainWindow(Store store)
    {
        this.store = store;
        api = new Api(store);
        dir = Path.GetDirectoryName(store.FilePath)!;
        git = new GitCopy(store.FilePath);
        retry = DateTime.Now; // changes from while the window was closed
        Text = "Backlog";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        var dark = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        Theme(dark);
        MinimumSize = new Size(Dpi(720), Dpi(480));
        RestorePlace();
        Load += async (_, _) =>
        {
            try { await Start(); }
            catch (Exception e)
            {
                MessageBox.Show(this, e is WebView2RuntimeNotFoundException ? "Microsoft's WebView2 Runtime is missing. Get it from https://go.microsoft.com/fwlink/p/?LinkId=2124703" : e.Message, "Backlog", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Close();
            }
        };
        watch.Tick += (_, _) => { LookForChanges(); GitWhenDue(); };
        FormClosing += OnClosing;
        FormClosed += (_, e) => { watch.Stop(); if (e.CloseReason != CloseReason.WindowsShutDown) SyncAfterClosing(); };
    }

    int Dpi(int v) => v * DeviceDpi / 96;

    async Task Start()
    {
        var port = Environment.GetEnvironmentVariable("BACKLOG_DEBUG_PORT"); // automated tests only
        env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(dir, "WebView2"), new CoreWebView2EnvironmentOptions(port is null ? "" : $"--remote-debugging-port={port}"));
        web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
        Controls.Add(web);
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.AreDevToolsEnabled = port != null;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.AddWebResourceRequestedFilter(Home + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            var name = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
            var file = typeof(MainWindow).Assembly.GetManifestResourceStream("ui/" + name);
            var type = Path.GetExtension(name) switch { ".html" => "text/html", ".js" => "text/javascript", ".css" => "text/css", _ => "application/octet-stream" };
            e.Response = env.CreateWebResourceResponse(file, file == null ? 404 : 200, file == null ? "Not found" : "OK", $"Content-Type: {type}; charset=utf-8\nCache-Control: no-store");
        };
        // Links in descriptions open in the normal browser; this window only ever shows our own page.
        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenLink(e.Uri); };
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(Home)) e.Cancel = true; };
        core.ProcessFailed += (_, e) => { if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) core.Reload(); };
        core.WebMessageReceived += (_, e) => _ = OnMessage(e.WebMessageAsJson);
        seen = store.OutsideChanges();
        core.Navigate(Home + "index.html");
        web.Focus();
        watch.Start();
        try { store.BackupDaily(); }
        catch (Exception e) { Send(new { @event = "warning", text = "Today's backup failed: " + e.Message }); }
    }

    static void OpenLink(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") Process.Start(new ProcessStartInfo(u!.AbsoluteUri) { UseShellExecute = true });
    }

    async Task OnMessage(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var m = doc.RootElement;
        var id = m.GetProperty("id").GetInt32();
        var args = m.GetProperty("args");
        try
        {
            object? result = null;
            switch (m.GetProperty("method").GetString()!)
            {
                case "theme": Theme(args.GetProperty("dark").GetBoolean()); break;
                case "title": Text = args.GetProperty("text").GetString() is { Length: > 0 } t ? t + " - Backlog" : "Backlog"; break;
                case "git": result = GitNow(); break;
                case "saveGit":
                    git.Save(args.Deserialize<GitSettings>(Api.Json)!);
                    await SyncGit(ask: true);
                    result = GitNow();
                    break;
                case var method:
                    result = api.Call(method, args);
                    if (method is not ("profiles" or "board")) Changed();
                    break;
            }
            Send(new { id, result });
        }
        catch (Exception e)
        {
            Send(new { id, error = e is BacklogException ? e.Message : "Something went wrong: " + e.Message, conflict = e is ConflictException });
        }
    }

    void Send(object o)
    {
        if (web is { IsDisposed: false, CoreWebView2: { } core }) core.PostWebMessageAsJson(JsonSerializer.Serialize(o, Api.Json));
    }

    /// <summary>The command line (or another program) changed something: tell the page to load again.</summary>
    void LookForChanges()
    {
        long now;
        try { now = store.OutsideChanges(); } catch (Microsoft.Data.Sqlite.SqliteException) { return; } // busy: next second
        if (now == seen) return;
        seen = now;
        Changed();
        Send(new { @event = "changed" });
    }

    // ---- the Git copy ----

    object GitNow() { var (s, now) = (git.Settings, git.Status); return new { s.On, s.Remote, now.Saved, now.Error, Busy = syncing }; }

    void Changed() { changed = DateTime.Now; firstChange ??= changed; }

    void GitWhenDue()
    {
        if (syncing) return;
        var now = DateTime.Now;
        if (now - changed > TimeSpan.FromSeconds(15) || now - firstChange > TimeSpan.FromMinutes(2) || now >= retry) _ = SyncGit(ask: false);
    }

    async Task SyncGit(bool ask)
    {
        while (syncing) await Task.Delay(100);
        syncing = true;
        changed = firstChange = retry = null;
        try
        {
            if (!git.Settings.On) return;
            Send(new { @event = "git", git = GitNow() });
            var status = await Task.Run(() => git.Sync(ask));
            if (status.Error != null) retry = DateTime.Now.AddMinutes(10);
        }
        finally { syncing = false; Send(new { @event = "git", git = GitNow() }); }
    }

    /// <summary>The window is gone, but the last changes still have to go out: a second, invisible start does that.</summary>
    void SyncAfterClosing()
    {
        if (changed == null && !syncing || !git.Settings.On) return;
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--git-sync") { UseShellExecute = false }); }
        catch (System.ComponentModel.Win32Exception) { } // the next start catches up
    }

    public void ComeForward()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    void Theme(bool dark)
    {
        BackColor = dark ? Color.FromArgb(0x15, 0x19, 0x1b) : Color.FromArgb(0xee, 0xf0, 0xee);
        if (web != null) web.DefaultBackgroundColor = BackColor;
        var on = dark ? 1 : 0;
        DwmSetWindowAttribute(Handle, 20, ref on, sizeof(int)); // dark title bar
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    // ---- closing, and the window's place on the screen ----

    async void OnClosing(object? sender, FormClosingEventArgs e)
    {
        SavePlace();
        if (saved || web?.CoreWebView2 == null || e.CloseReason == CloseReason.WindowsShutDown) return;
        e.Cancel = true; // let the page save a half-typed description first
        saved = true;
        try { await Task.WhenAny(web.ExecuteScriptAsync("window.flush && window.flush()"), Task.Delay(1500)); await Task.Delay(100); }
        catch (Exception) { /* the page is gone: nothing left to save */ }
        Close();
    }

    sealed record Place(int X, int Y, int Width, int Height, bool Maximized);
    string PlaceFile => Path.Combine(dir, "window.json");

    void SavePlace()
    {
        var r = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        try { File.WriteAllText(PlaceFile, JsonSerializer.Serialize(new Place(r.X, r.Y, r.Width, r.Height, WindowState == FormWindowState.Maximized))); }
        catch (IOException) { }
    }

    void RestorePlace()
    {
        Place? p = null;
        try { p = JsonSerializer.Deserialize<Place>(File.ReadAllText(PlaceFile)); } catch (Exception e) when (e is IOException or JsonException) { }
        var r = p == null ? Rectangle.Empty : new Rectangle(p.X, p.Y, p.Width, p.Height);
        if (p != null && Screen.AllScreens.Any(s => Rectangle.Intersect(s.WorkingArea, r) is { Width: > 100, Height: > 100 }))
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = r;
            if (p.Maximized) WindowState = FormWindowState.Maximized;
            return;
        }
        var area = Screen.PrimaryScreen!.WorkingArea;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(Math.Min(Dpi(1440), area.Width * 9 / 10), Math.Min(Dpi(900), area.Height * 9 / 10));
    }
}
