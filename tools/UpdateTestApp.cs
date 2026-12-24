// Windows PowerShell 5.1 regression fixture, compiled solely inside its private temporary installation.
using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

internal static class UpdateTestApp
{
#if CANDIDATE
    const string Edition = "new";
#else
    const string Edition = "old";
#endif
    [STAThread]
    static int Main(string[] args)
    {
        string install = AppDomain.CurrentDomain.BaseDirectory;
        string scenario = Path.GetDirectoryName(install.TrimEnd(Path.DirectorySeparatorChar));
        Guid token;
        if (!Guid.TryParseExact(File.ReadAllText(Path.Combine(install, "fixture.id")), "N", out token))
            return 2;
        string state = Path.Combine(scenario, "state");
        bool update = args.Length != 0;
        using (var sha = SHA256.Create())
        {
            string expected = "--after-update=" + BitConverter.ToString(sha.ComputeHash(
                Encoding.UTF8.GetBytes(Path.GetFullPath(state).ToUpperInvariant()))).Replace("-", "");
            if (update && (args.Length != 1 || args[0] != expected)) return 3;
        }
        int pid = Process.GetCurrentProcess().Id;
        string sid = WindowsIdentity.GetCurrent().User.Value;
        Func<string, EventWaitHandle> signal = kind => new EventWaitHandle(false,
            kind == "Stop" || kind == "Continue" ? EventResetMode.AutoReset : EventResetMode.ManualReset,
            @"Local\DiskHashWatch-Update-" + kind + "-" + sid + "-" + pid);
        Action<string> note = action => File.AppendAllText(Path.Combine(scenario, "events.txt"),
            pid + " " + Edition + " " + action + Environment.NewLine);
        bool created;
        using (var guard = new Mutex(true, @"Local\DHW-Update-Test-" + token.ToString("N"), out created))
        using (var stop = signal("Stop"))
        using (var ready = signal("Ready"))
        using (var resume = signal("Continue"))
        using (var running = signal("Running"))
        using (var form = new Form())
        using (var timer = new System.Windows.Forms.Timer())
        {
            if (!created) return 4;
            form.Text = "DiskHashWatch update regression fixture";
            form.StartPosition = FormStartPosition.Manual;
            form.Left = form.Top = -30000;
            form.Opacity = 0;
            form.Shown += delegate
            {
                string fixture = Path.Combine(state, "collections", "fixture.sqlite3");
                if (update && File.Exists(Path.Combine(scenario, "inject-wal")))
                    File.WriteAllText(fixture + "-wal", "different synthetic WAL");
                if (update && File.Exists(Path.Combine(scenario, "inject-baseline")))
                    File.WriteAllText(fixture, "synthetic modified reference bytes");
                if (update && File.Exists(Path.Combine(scenario, "inject-catalog")))
                {
                    // Same contents, wrong catalog selection.
                    File.Copy(fixture, fixture + ".other");
                    File.Copy(fixture + "-wal", fixture + ".other-wal");
                }
                note(update ? "held" : "started");
                ready.Set();
            };
            timer.Interval = 40;
            timer.Tick += delegate
            {
                if (stop.WaitOne(0))
                {
                    note("stopped");
                    form.Close();
                }
                else if (resume.WaitOne(0))
                {
                    note("continued");
                    running.Set();
                }
            };
            timer.Start();
            Application.Run(form);
        }
        return 0;
    }
}
