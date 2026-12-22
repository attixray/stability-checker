// Bootstrap the normal Velopack installer using the .NET Framework included with Windows.
// Only the optional, machine-wide service step runs elevated.
using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;

static class Setup
{
    const string Title = "Stability Checker Setup";
    internal static Stream Resource(string name)
    {
        return typeof(Setup).Assembly.GetManifestResourceStream(name);
    }

    [STAThread]
    static int Main(string[] args)
    {
        bool silent = args.Length == 1 && args[0] == "--silent";
        try
        {
            if (args.Length == 1 && args[0] == "--verify-package")
            {
                ServiceSetup.VerifyPayload();
                using (var desktop = Resource("Desktop.exe"))
                    if (Hash(desktop) != Build.DesktopHash) return 3;
                return 0;
            }
            if (args.Length == 2 && args[0] == "--power-service")
            {
                ServiceSetup.Install(args[1]);
                return 0;
            }
            if (args.Length != 0 && !silent) return 2;
            if (silent) return InstallDesktop();
            var app = new Application();
            var window = CreateWindow(ServiceSetup.Supported(), ServiceSetup.HasDriver(), ServiceSetup.Installed());
            var actions = (StackPanel)window.FindName("Actions");
            var option = (CheckBox)window.FindName("PowerOption");
            var progress = (TextBlock)window.FindName("Progress");
            bool busy = false;
            int result = 0;
            window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) { e.Cancel = busy; };
            ((Button)window.FindName("Install")).Click += async delegate
            {
                if (busy) return;
                busy = true;
                bool service = option.IsChecked == true;
                actions.Visibility = Visibility.Collapsed;
                option.IsEnabled = false;
                progress.Visibility = Visibility.Visible;
                progress.Text = "Installing Stability Checker…";
                string desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "StabilityChecker", "current", "StabilityChecker.exe");
                bool installed = false;
                try
                {
                    if (await Task.Run((Func<int>)InstallDesktop) != 0 || !File.Exists(desktop))
                        throw new IOException("Desktop installation failed. Close Stability Checker and try again.");
                    installed = true;
                    if (service)
                    {
                        if (!ServiceSetup.HasDriver())
                        {
                            progress.Text = "Waiting for PawnIO setup…";
                            if (MessageBox.Show(window, "Download and run the verified PawnIO installer from GitHub?\n\n" +
                                "Finish driver installation before continuing.", Title, MessageBoxButton.OKCancel,
                                MessageBoxImage.Information) != MessageBoxResult.OK)
                                throw new OperationCanceledException("Driver setup cancelled.");
                            await Task.Run((Action)InstallDriver);
                        }
                        if (!ServiceSetup.HasDriver())
                            throw new InvalidOperationException("PawnIO is not running. Finish driver setup and restart Windows if requested.");
                        progress.Text = "Installing the CPU power service…";
                        string sid = WindowsIdentity.GetCurrent().User.Value;
                        if (await Task.Run(() => Run(Assembly.GetExecutingAssembly().Location, "--power-service " + sid, true)) != 0)
                            throw new InvalidOperationException("The CPU power service could not be installed.");
                    }
                }
                catch (Exception ex)
                {
                    result = 1;
                    MessageBox.Show(window, ex.Message + (installed ? "\n\nThe desktop app is installed. Run setup again to retry the service." : ""),
                        Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                finally
                {
                    busy = false;
                    if (installed)
                    {
                        try { Process.Start(desktop); }
                        catch { MessageBox.Show(window, "Open Stability Checker from the Start menu.", Title); }
                    }
                    window.Close();
                }
            };
            app.Run(window);
            return result;
        }
        catch (Exception ex)
        {
            if (!silent && (args.Length == 0 || args[0] != "--verify-package"))
                MessageBox.Show(ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    internal static Window CreateWindow(bool supported, bool driver, bool installed)
    {
        Window window;
        using (var markup = Resource("Setup.xaml")) window = (Window)XamlReader.Load(markup);
        ((Button)window.FindName("Cancel")).Click += delegate { window.Close(); };
        ((TextBlock)window.FindName("VersionText")).Text = "v" + Build.Version;
        ((CheckBox)window.FindName("PowerOption")).IsEnabled = supported;
        if (installed) ((TextBlock)window.FindName("OptionText")).Text = "Update CPU power service (optional)";
        ((TextBlock)window.FindName("Details")).Text = !supported
            ? "CPU power control currently supports the Intel Core i7-14700K only."
            : installed
                ? "Updates the service and keeps your settings. A running service restarts and applies any enabled startup profile. Leave unchecked to skip this step."
                : "Lets your Windows account set PL1 and PL2. The service runs as SYSTEM at startup and stays installed if you remove the app. No limits are applied by default.";
        ((TextBlock)window.FindName("DriverText")).Text = !supported ? "Monitoring is still available."
            : driver ? "PawnIO is ready. Service setup requires administrator approval."
            : "If selected, setup downloads and verifies the official PawnIO installer. Approve the driver and the service in Windows.";
        return window;
    }

    static int InstallDesktop()
    {
        using (var desktop = Resource("Desktop.exe"))
            return RunPayload(desktop, Build.DesktopHash, "StabilityChecker-win-Setup.exe", "--silent", false);
    }

    static int Run(string path, string arguments, bool elevate)
    {
        var info = new ProcessStartInfo(path, arguments) {
            WorkingDirectory = Path.GetDirectoryName(path), UseShellExecute = elevate
        };
        if (elevate) info.Verb = "runas";
        using (var process = Process.Start(info)) { process.WaitForExit(); return process.ExitCode; }
    }

    internal static string Hash(Stream stream)
    {
        using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    static int RunPayload(Stream source, string digest, string name, string arguments, bool elevate)
    {
        var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "StabilityChecker-" + Guid.NewGuid().ToString("N")));
        string file = Path.Combine(temp.FullName, name);
        try
        {
            using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None)) source.CopyTo(output);
            using (var locked = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (Hash(locked) != digest) throw new InvalidDataException("Setup file verification failed.");
                return Run(file, arguments, elevate);
            }
        }
        finally
        {
            try { File.Delete(file); temp.Delete(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static void InstallDriver()
    {
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        using (var web = new WebClient())
        using (var input = web.OpenRead(Build.DriverUrl))
        using (var data = new MemoryStream())
        {
            byte[] buffer = new byte[65536];
            int n;
            while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (data.Length + n > 8 * 1024 * 1024) throw new InvalidDataException("Unexpected PawnIO installer size.");
                data.Write(buffer, 0, n);
            }
            data.Position = 0;
            RunPayload(data, Build.DriverHash, "PawnIO_setup.exe", "", true);
        }
    }
}
