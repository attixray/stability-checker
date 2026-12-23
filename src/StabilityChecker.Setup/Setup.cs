// Bootstrap the normal Velopack installer using the .NET Framework included with Windows.
// The optional driver and machine-wide service request elevation separately.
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
                VerifyOptions();
                ServiceSetup.VerifyPayload();
                using (var desktop = Resource("Desktop.exe"))
                    if (Hash(desktop) != Build.DesktopHash) return 3;
                return 0;
            }
            if (args.Length == 2 && (args[0] == "--power-service" || args[0] == "--sensor-service" || args[0] == "--both-services"))
            {
                if (args[0] != "--power-service") ServiceSetup.Sensors.Install(args[1]);
                if (args[0] != "--sensor-service") ServiceSetup.Power.Install(args[1]);
                return 0;
            }
            if (args.Length != 0 && !silent) return 2;
            if (silent) return InstallDesktop();
            var app = new Application();
            var window = CreateWindow(ServiceSetup.Supported(), ServiceSetup.HasDriver(), ServiceSetup.Power.Installed(), ServiceSetup.Sensors.Installed());
            var actions = (StackPanel)window.FindName("Actions");
            var option = (CheckBox)window.FindName("PowerOption");
            var sensorOption = (CheckBox)window.FindName("SensorOption");
            var driverOption = (CheckBox)window.FindName("DriverOption");
            var progress = (TextBlock)window.FindName("Progress");
            bool busy = false;
            int result = 0;
            window.Closing += delegate(object sender, System.ComponentModel.CancelEventArgs e) { e.Cancel = busy; };
            ((Button)window.FindName("Install")).Click += async delegate
            {
                if (busy) return;
                busy = true;
                bool service = option.IsChecked == true;
                bool sensors = sensorOption.IsChecked == true;
                sensorOption.IsEnabled = false;
                bool installDriver = driverOption.IsEnabled && driverOption.IsChecked == true;
                driverOption.IsEnabled = false;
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
                    if ((installDriver || service || sensors) && !ServiceSetup.HasDriver())
                    {
                        progress.Text = "Downloading and verifying PawnIO…";
                        await Task.Run((Action)InstallDriver);
                        if (!ServiceSetup.HasDriver())
                            throw new InvalidOperationException("PawnIO is not running. Finish driver setup and restart Windows if requested.");
                    }
                    if (service || sensors)
                    {
                        progress.Text = "Installing selected Windows services…";
                        string operation = sensors ? (service ? "--both-services" : "--sensor-service") : "--power-service";
                        string sid = WindowsIdentity.GetCurrent().User.Value;
                        if (await Task.Run(() => Run(Assembly.GetExecutingAssembly().Location, operation + " " + sid, true)) != 0)
                            throw new InvalidOperationException("Windows could not finish installing the selected services.");
                    }
                }
                catch (Exception ex)
                {
                    result = 1;
                    MessageBox.Show(window, ex.Message + (installed ? "\n\nThe desktop app is installed. Run setup again to retry optional components." : ""),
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

    static void VerifyOptions()
    {
        foreach (bool supported in new[] { false, true })
        foreach (bool driver in new[] { false, true })
        {
            var window = CreateWindow(supported, driver, false, false);
            var power = (CheckBox)window.FindName("PowerOption");
            var sensors = (CheckBox)window.FindName("SensorOption");
            var pawn = (CheckBox)window.FindName("DriverOption");
            if (power.IsEnabled != supported || !sensors.IsEnabled || pawn.IsEnabled == driver ||
                pawn.IsChecked != driver || sensors.IsChecked == true || power.IsChecked == true)
                throw new InvalidDataException("Incorrect optional component defaults.");
            sensors.IsChecked = true;
            if (pawn.IsChecked != true || pawn.IsEnabled) throw new InvalidDataException("Missing sensor dependency.");
            if (supported) power.IsChecked = true;
            sensors.IsChecked = false;
            if (supported && pawn.IsEnabled) throw new InvalidDataException("Missing limiter dependency.");
            power.IsChecked = false;
            if (pawn.IsChecked != driver || pawn.IsEnabled == driver) throw new InvalidDataException("Incorrect driver choice.");
            if (!driver)
            {
                pawn.IsChecked = true;
                sensors.IsChecked = true;
                sensors.IsChecked = false;
                if (pawn.IsChecked != true || !pawn.IsEnabled) throw new InvalidDataException("Driver choice lost.");
            }
            window.Close();
        }
    }

    internal static Window CreateWindow(bool supported, bool driver, bool installed, bool sensorInstalled)
    {
        Window window;
        using (var markup = Resource("Setup.xaml")) window = (Window)XamlReader.Load(markup);
        ((Button)window.FindName("Cancel")).Click += delegate { window.Close(); };
        ((TextBlock)window.FindName("VersionText")).Text = "v" + Build.Version;
        var sensors = (CheckBox)window.FindName("SensorOption");
        if (sensorInstalled) ((TextBlock)window.FindName("SensorTitle")).Text = "Update sensor service (optional)";
        var power = (CheckBox)window.FindName("PowerOption");
        var pawn = (CheckBox)window.FindName("DriverOption");
        var hint = (TextBlock)window.FindName("DriverDetails");
        power.IsEnabled = supported;
        pawn.IsEnabled = !driver;
        pawn.IsChecked = driver;
        if (driver)
        {
            ((TextBlock)window.FindName("DriverTitle")).Text = "PawnIO sensor driver installed";
            hint.Text = "The driver is running. Select the sensor service for automatic access.";
        }
        else
        {
            const string description = "Adds access to CPU, motherboard and supported ThinkPad sensors. Setup downloads the verified installer from GitHub and asks for administrator approval.";
            hint.Text = description;
            bool independent = false;
            RoutedEventHandler sync = delegate
            {
                bool required = power.IsChecked == true || sensors.IsChecked == true;
                if (pawn.IsEnabled) independent = pawn.IsChecked == true;
                pawn.IsChecked = required || independent;
                pawn.IsEnabled = !required;
                hint.Text = required ? "Required by the selected service. " + description : description;
            };
            power.Checked += sync;
            power.Unchecked += sync;
            sensors.Checked += sync;
            sensors.Unchecked += sync;
        }
        if (installed) ((TextBlock)window.FindName("OptionText")).Text = "Update CPU power service (optional)";
        ((TextBlock)window.FindName("Details")).Text = !supported
            ? "Power control requires a supported 12th–14th Gen Intel Core desktop processor."
            : installed
                ? "Updates the service and keeps your settings. A running service restarts and applies any enabled startup profile. Leave unchecked to skip this step."
                : "Lets your Windows account set PL1 and PL2. The service runs as SYSTEM at startup and stays installed if you remove the app. No limits are applied by default.";
        ((TextBlock)window.FindName("DriverText")).Text = !supported ? "Monitoring is still available."
            : driver ? "Service setup requires administrator approval."
            : "Requires PawnIO and administrator approval.";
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
