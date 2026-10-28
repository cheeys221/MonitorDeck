using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Animation;
using MonitorDeck.UI;

namespace MonitorDeck.Setup
{
    public enum SetupMode { Install, Uninstall }

    public partial class SetupWindow : Window
    {
        enum Stage { Options, Working, Done, Error }

        readonly SetupMode _mode;
        readonly string _uninstallDir;
        Stage _stage = Stage.Options;
        string _installedDir;

        public SetupWindow(SetupMode mode, string uninstallDir)
        {
            _mode = mode;
            _uninstallDir = uninstallDir;
            InitializeComponent();

            Icon = AppIcon.CreateImageSource(64);
            Logo.Source = AppIcon.CreateImageSource(256);
            HeroVersion.Text = "Version " + Installer.Version;
            SourceInitialized += (s, e) => Theme.ApplyDarkTitleBar(this);

            if (mode == SetupMode.Uninstall)
            {
                Title = "Uninstall MonitorDeck";
                ShowPage(PageUninstall);
                PrimaryButton.Content = "Uninstall";
            }
            else
            {
                var existing = Installer.ExistingInstallDirectory();
                DirBox.Text = existing ?? Installer.DefaultDirectory;
                if (existing != null)
                {
                    var old = Installer.ExistingVersion();
                    WelcomeTitle.Text = "Update MonitorDeck";
                    WelcomeText.Text = $"MonitorDeck {old} is already installed. Setup will replace it with version {Installer.Version} and keep all your settings.";
                    PrimaryButton.Content = "Update";
                }
                if (!Installer.HasPayload)
                {
                    PrimaryButton.IsEnabled = false;
                    WelcomeText.Text = "This setup file is incomplete (it doesn't contain the app). Rebuild it with build-installer.ps1.";
                }
                ShowPage(PageWelcome);
            }
        }

        void ShowPage(FrameworkElement page)
        {
            foreach (var p in new FrameworkElement[] { PageWelcome, PageUninstall, PageProgress, PageDone, PageError })
                p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
            page.Opacity = 0;
            page.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(220)));
        }

        void Browse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose where to install MonitorDeck" };
            if (dlg.ShowDialog(this) != true) return;
            var chosen = dlg.FolderName;
            // Always install into its own "MonitorDeck" folder so uninstalling never removes other files.
            if (!string.Equals(Path.GetFileName(chosen.TrimEnd('\\')), Installer.AppName, StringComparison.OrdinalIgnoreCase))
                chosen = Path.Combine(chosen, Installer.AppName);
            DirBox.Text = chosen;
        }

        async void Primary_Click(object sender, RoutedEventArgs e)
        {
            switch (_stage)
            {
                case Stage.Options:
                    if (_mode == SetupMode.Install) await RunInstall();
                    else await RunUninstall();
                    break;
                case Stage.Done:
                    if (_mode == SetupMode.Install && _installedDir != null) Installer.Launch(_installedDir);
                    Close();
                    break;
                case Stage.Error:
                    Close();
                    break;
            }
        }

        void Secondary_Click(object sender, RoutedEventArgs e) => Close();
        void Close_Click(object sender, RoutedEventArgs e) => Close();

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            if (_stage == Stage.Working) e.Cancel = true; // don't stop halfway
            base.OnClosing(e);
        }

        IProgress<(double Fraction, string Text)> MakeProgress() =>
            new Progress<(double Fraction, string Text)>(p =>
            {
                Progress.BeginAnimation(System.Windows.Controls.Primitives.RangeBase.ValueProperty,
                    new DoubleAnimation(p.Fraction, TimeSpan.FromMilliseconds(180)));
                ProgressText.Text = p.Text;
            });

        void EnterWorking(string title)
        {
            _stage = Stage.Working;
            ProgressTitle.Text = title;
            ShowPage(PageProgress);
            PrimaryButton.Visibility = Visibility.Collapsed;
            SecondaryButton.Visibility = Visibility.Collapsed;
            CloseButton.IsEnabled = false;
        }

        void EnterDone(string title, string text, string primary, bool showSecondary)
        {
            _stage = Stage.Done;
            DoneTitle.Text = title;
            DoneText.Text = text;
            ShowPage(PageDone);
            PrimaryButton.Content = primary;
            PrimaryButton.Visibility = Visibility.Visible;
            SecondaryButton.Content = "Close";
            SecondaryButton.Visibility = showSecondary ? Visibility.Visible : Visibility.Collapsed;
            CloseButton.IsEnabled = true;
        }

        void EnterError(Exception ex)
        {
            _stage = Stage.Error;
            ErrorText.Text = ex.Message;
            ShowPage(PageError);
            PrimaryButton.Content = "Close";
            PrimaryButton.Visibility = Visibility.Visible;
            SecondaryButton.Visibility = Visibility.Collapsed;
            CloseButton.IsEnabled = true;
        }

        async Task RunInstall()
        {
            var dir = DirBox.Text.Trim();
            if (dir.Length == 0 || !Path.IsPathRooted(dir))
            {
                MessageBox.Show(this, "Please choose a full folder path, like C:\\Apps\\MonitorDeck.", "MonitorDeck Setup");
                return;
            }
            var options = new InstallOptions
            {
                Directory = dir,
                DesktopShortcut = DesktopBox.IsChecked == true,
                StartWithWindows = StartupBox.IsChecked == true,
            };
            bool launch = LaunchBox.IsChecked == true;

            EnterWorking(PrimaryButton.Content as string == "Update" ? "Updating…" : "Installing…");
            var progress = MakeProgress();
            try
            {
                await Task.Run(() => Installer.Install(options, progress));
                await Task.Delay(400);
                _installedDir = dir;
                if (launch)
                {
                    // Opens when you click Finish (see Primary_Click), not before.
                    EnterDone("MonitorDeck is ready",
                        "Click Finish to open it. You'll find it in the Start menu, and its icon lives in the system tray next to the clock.",
                        "Finish", false);
                }
                else
                {
                    EnterDone("MonitorDeck is ready",
                        "You'll find it in the Start menu, and its icon lives in the system tray next to the clock.",
                        "Open MonitorDeck", true);
                }
            }
            catch (Exception ex)
            {
                EnterError(ex);
            }
        }

        async Task RunUninstall()
        {
            bool removeData = RemoveDataBox.IsChecked == true;
            EnterWorking("Uninstalling…");
            var progress = MakeProgress();
            try
            {
                await Task.Run(() => Installer.Uninstall(_uninstallDir, removeData, progress));
                await Task.Delay(400);
                EnterDone("MonitorDeck has been removed", removeData
                    ? "Everything, including your settings, has been deleted."
                    : "Your settings were kept, in case you install it again later.", "Close", false);
            }
            catch (Exception ex)
            {
                EnterError(ex);
            }
        }
    }
}
