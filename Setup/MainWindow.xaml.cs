using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace MoveItSetup;

public partial class MainWindow : Window
{
    string installDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MOVE IT");
    bool installing;
    double pct;   // 0..100 shown
    DispatcherTimer? tick;
    Process? proc;

    public MainWindow()
    {
        InitializeComponent();
        PathBox.Text = installDir; RefreshSpace();
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed && e.GetPosition(this).Y < 70) { try { DragMove(); } catch { } } };
        // the logo breathes slowly
        var a = new DoubleAnimation(1, 1.06, TimeSpan.FromSeconds(2.2)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
        LogoScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, a); LogoScale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, a);
    }

    void RefreshSpace()
    {
        try { var root = Path.GetPathRoot(PathBox.Text); if (root != null) SpaceTxt.Text = $"Needs about 250 MB.  Free on {root}: {new DriveInfo(root).AvailableFreeSpace / 1073741824.0:0.0} GB"; } catch { SpaceTxt.Text = ""; }
    }

    void Cust_Click(object s, RoutedEventArgs e)
    {
        bool open = CustPanel.Visibility != Visibility.Visible;
        CustPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed; CustBtn.Content = open ? "Hide options" : "Customize installation"; RefreshSpace();
    }

    void Browse_Click(object s, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Choose where to install MOVE IT", InitialDirectory = PathBox.Text };
        if (d.ShowDialog() == true) { PathBox.Text = Path.Combine(d.FolderName, Path.GetFileName(d.FolderName).Equals("MOVE IT", StringComparison.OrdinalIgnoreCase) ? "" : "MOVE IT"); RefreshSpace(); }
    }

    void Close_Click(object s, RoutedEventArgs e)
    {
        if (installing && MessageBox.Show("Setup is still running. Stop it now?", "MOVE IT Setup", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { if (proc is { HasExited: false }) proc.Kill(true); } catch { }
        Close();
    }

    async void Install_Click(object s, RoutedEventArgs e)
    {
        installDir = PathBox.Text.Trim().Trim('"');
        if (installDir.Length < 4 || !Path.IsPathRooted(installDir)) { MessageBox.Show("Choose a full folder path, like C:\\Program Files\\MOVE IT.", "MOVE IT Setup"); return; }
        installing = true; PageStart.Visibility = Visibility.Collapsed; PageProgress.Visibility = Visibility.Visible;
        var tasks = new List<string>(); if (DeskChk.IsChecked == true) tasks.Add("desktopicon"); if (MenuChk.IsChecked == true) tasks.Add("startmenu"); if (StartChk.IsChecked == true) tasks.Add("startup");
        string exe = Path.Combine(Path.GetTempPath(), "MoveIt-setup-" + Guid.NewGuid().ToString("N") + ".exe");
        string[] msgs = { "Getting things ready…", "Copying MOVE IT…", "Setting up shortcuts…", "Adding the firewall rule…", "Almost done…" };
        // Inno's silent mode reports no percentage, so the bar follows a smooth curve that never passes 94% until Inno really exits
        var started = DateTime.Now;
        tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        tick.Tick += (_, _) => { double t = (DateTime.Now - started).TotalSeconds; pct = 94 * (1 - Math.Exp(-t / 14)); Show(pct, msgs[Math.Min(msgs.Length - 1, (int)(pct / 20))]); };
        tick.Start();
        int code;
        try
        {
            using (var rs = Assembly.GetExecutingAssembly().GetManifestResourceStream("inner.exe") ?? throw new FileNotFoundException("Setup files are missing from this installer."))
            using (var fs = File.Create(exe)) await rs.CopyToAsync(fs);
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/SP-", "/CLOSEAPPLICATIONS", "/DIR=" + installDir, "/TASKS=" + string.Join(",", tasks) }) psi.ArgumentList.Add(a);
            proc = Process.Start(psi)!; await proc.WaitForExitAsync(); code = proc.ExitCode;
        }
        catch (Exception ex) { code = -1; DoneText.Text = ex.Message; }
        finally { try { File.Delete(exe); } catch { } }
        tick.Stop(); installing = false;
        if (code == 0)
        {
            Show(100, "Done"); await Task.Delay(500);
            PageProgress.Visibility = Visibility.Collapsed; PageDone.Visibility = Visibility.Visible;
        }
        else
        {
            if (code != -1) DoneText.Text = "Setup stopped (code " + code + "). Close any other installer, then run Setup again.";
            DoneHead.Text = "Setup did not finish"; LaunchBtn.Visibility = Visibility.Collapsed;
            PageProgress.Visibility = Visibility.Collapsed; PageDone.Visibility = Visibility.Visible;
        }
    }

    void Show(double p, string text)
    {
        PctTxt.Text = (int)p + "%"; StatusTxt.Text = text;
        if (Fill.Parent is FrameworkElement host && host.ActualWidth > 0) Fill.Width = host.ActualWidth * p / 100.0;
    }

    void Launch_Click(object s, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(Path.Combine(installDir, "MoveIt.exe")) { UseShellExecute = true, WorkingDirectory = installDir }); } catch { }
        Close();
    }
}
