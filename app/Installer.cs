using System.Diagnostics;
using Microsoft.Win32;

namespace Backlog;

/// <summary>Installs for the current user, without admin rights: Backlog.exe, bl.exe, a Start menu entry and an entry in Settings > Apps.</summary>
static class Installer
{
    const string Name = "Backlog", UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Backlog";

    static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Backlog");
    static string Exe => Path.Combine(Folder, "Backlog.exe");
    static string CommandLine => Path.Combine(Folder, "bl.exe");
    static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name + ".lnk");
    static string Me => Environment.ProcessPath!;
    static string Database => Path.Combine(Store.UserFolder, "backlog.db");
    static bool IsInstalled => File.Exists(Exe);
    static bool IsInstalledCopy => string.Equals(Path.GetFullPath(Me), Path.GetFullPath(Exe), StringComparison.OrdinalIgnoreCase);

    /// <summary>The download is one file. A build from source has loose files next to it, and copying only the exe would break it.</summary>
#pragma warning disable IL3000 // an empty location is exactly what we look for
    static bool IsDownload => typeof(Installer).Assembly.Location == "";
#pragma warning restore IL3000

    static Version Version(string exe) => System.Version.TryParse(FileVersionInfo.GetVersionInfo(exe).FileVersion, out var v) ? v : new Version(0, 0);
    static string Show(string exe) => Version(exe).ToString(3);

    /// <summary>Install, update or uninstall if that's what this start is for. True: done, don't start the program.</summary>
    public static bool Handle(string[] args)
    {
        var quiet = args.Contains("--quiet");
        if (args.Contains("--uninstall")) { Uninstall(quiet); return true; }
        if (args.Contains("--install")) { Install(quiet); return true; }
        if (IsInstalledCopy) Tidy();
        // Started for a database of its own, or beside a "portable" file: just run.
        if (!IsDownload || IsInstalledCopy || !string.Equals(Path.GetFullPath(Store.DefaultPath()), Database, StringComparison.OrdinalIgnoreCase)) return false;

        if (IsInstalled)
        {
            if (Version(Me) <= Version(Exe)) { Run(); return true; } // an old download was opened again
            var update = new TaskDialogButton("Update");
            if (Ask($"Update to version {Show(Me)}?", $"Version {Show(Exe)} is installed. Your profiles and items stay as they are.", null, update) == update) Install(quiet);
            return true;
        }
        if (File.Exists(Database)) return false; // chose "Just run it" before

        TaskDialogButton install = new("Install"), run = new("Just run it");
        var answer = Ask("Install Backlog?", "It is installed for you only, without admin rights. You can remove it under Settings > Apps.", null, install, run);
        if (answer == run) return false;
        if (answer == install) Install(quiet);
        return true;
    }

    static TaskDialogButton Ask(string heading, string text, TaskDialogVerificationCheckBox? box, params TaskDialogButton[] buttons)
    {
        var page = new TaskDialogPage { Caption = Name, Heading = heading, Text = text, Verification = box, AllowCancel = true, Icon = new TaskDialogIcon(Icon.ExtractAssociatedIcon(Me)!) };
        foreach (var b in buttons) page.Buttons.Add(b);
        page.Buttons.Add(TaskDialogButton.Cancel);
        page.DefaultButton = buttons[0];
        return TaskDialog.ShowDialog(page, TaskDialogStartupLocation.CenterScreen);
    }

    static void Run() => Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = true });

    static void Install(bool quiet)
    {
        try
        {
            if (!IsDownload) throw new InvalidOperationException("This is a build from source. Run build.ps1 and install release\\Backlog.exe.");
            Program.CloseRunning(Database);
            Directory.CreateDirectory(Folder);
            if (!IsInstalledCopy) Replace(Exe, to => File.Copy(Me, to, true));
            Replace(CommandLine, to =>
            {
                using var from = typeof(Installer).Assembly.GetManifestResourceStream("bl.exe") ?? throw new InvalidOperationException("bl.exe is missing from this build.");
                using var file = File.Create(to);
                from.CopyTo(file);
            });
            MakeShortcut();
            using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", Name);
                k.SetValue("DisplayVersion", Show(Exe));
                k.SetValue("Publisher", "MaxDBerg");
                k.SetValue("DisplayIcon", Exe);
                k.SetValue("InstallLocation", Folder);
                k.SetValue("UninstallString", $"\"{Exe}\" --uninstall");
                k.SetValue("QuietUninstallString", $"\"{Exe}\" --uninstall --quiet");
                k.SetValue("NoModify", 1);
                k.SetValue("NoRepair", 1);
                k.SetValue("EstimatedSize", (int)((new FileInfo(Exe).Length + new FileInfo(CommandLine).Length) / 1024));
            }
            if (!quiet) Run();
        }
        catch (Exception e)
        {
            if (quiet) { Environment.ExitCode = 1; Console.Error.WriteLine(e.Message); }
            else MessageBox.Show("Couldn't install:\n" + e.Message, Name);
        }
    }

    /// <summary>
    /// A file that is still in use can't be overwritten, but it can be moved aside. The first start of the new version removes it.
    /// </summary>
    static void Replace(string file, Action<string> write)
    {
        var old = file + ".old";
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (File.Exists(file)) File.Move(file, old, true);
                try { write(file); }
                catch { if (File.Exists(old)) File.Move(old, file, true); throw; } // never leave them without a program
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 40) { Thread.Sleep(250); }
        }
    }

    /// <summary>What an update moved aside. Still held: next time.</summary>
    static void Tidy()
    {
        foreach (var file in new[] { Exe, CommandLine })
        {
            try { File.Delete(file + ".old"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static void MakeShortcut()
    {
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        var link = shell.CreateShortcut(Shortcut);
        link.TargetPath = Exe;
        link.WorkingDirectory = Folder;
        link.Description = Name;
        link.Save();
    }

    static void Uninstall(bool quiet)
    {
        var wipe = new TaskDialogVerificationCheckBox("Also delete all my profiles, items and backups");
        var remove = new TaskDialogButton("Uninstall");
        if (!quiet && Ask("Uninstall Backlog?", $"Your items stay in {Store.UserFolder} unless you tick the box.", wipe, remove) != remove) return;
        Program.CloseRunning(Database);
        if (File.Exists(Database)) new GitCopy(Database).Sync(); // also waits for one the window left running
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        File.Delete(Shortcut);
        if (!quiet && wipe.Checked) Delete(Store.UserFolder);
        if (!File.Exists(Exe)) return;
        if (!IsInstalledCopy) { Delete(Folder); return; }
        // A running exe can't delete itself: cmd does it a moment after we're gone. Only our own files, and the folder if it's empty then.
        Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c ping -n 4 127.0.0.1 >nul & del /q \"{Exe}\" \"{Exe}.old\" \"{CommandLine}\" \"{CommandLine}.old\" & rmdir \"{Folder}\"") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
    }

    static void Delete(string folder)
    {
        for (var attempt = 1; Directory.Exists(folder); attempt++)
        {
            try
            {
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories)) if (file.IsReadOnly) file.IsReadOnly = false; // Git's own files are
                Directory.Delete(folder, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == 20) { MessageBox.Show($"Couldn't delete {folder}. You can remove it yourself.", Name); return; }
                Thread.Sleep(250); // the browser part closes a little later
            }
        }
    }
}
