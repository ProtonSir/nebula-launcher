using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace PvPPractice;

/// <summary>Small dark splash window: title, status, progress bar, and an inline username box.</summary>
public sealed class SplashForm : Form
{
    private static readonly Color Bg = Color.FromArgb(20, 18, 29);
    private static readonly Color PanelColor = Color.FromArgb(34, 30, 48);
    private static readonly Color Accent = Color.FromArgb(167, 110, 255);
    private static readonly Color AccentHover = Color.FromArgb(186, 136, 255);
    private static readonly Color TextMain = Color.FromArgb(245, 243, 250);
    private static readonly Color TextDim = Color.FromArgb(170, 164, 190);
    private static readonly Color ErrorColor = Color.FromArgb(255, 120, 120);

    private const int W = 420;
    private const int H = 240;
    private const int Radius = 18;

    private readonly CliOptions _options;
    private readonly Label _title = new();
    private readonly Label _status = new();
    private readonly ProgressStrip _progress = new();
    private readonly Panel _userPanel = new();
    private readonly Label _userLabel = new();
    private readonly Label _userHint = new();
    private readonly TextBox _userBox = new();
    private readonly Button _playButton = new();
    private readonly Button _closeButton = new();

    private CancellationTokenSource? _cts;
    private bool _started;
    private string _lastStatus = "";

    public SplashForm(CliOptions options)
    {
        _options = options;
        BuildUi();
    }

    private void BuildUi()
    {
        Text = "PvP Practice";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(W, H);
        BackColor = Bg;
        ShowInTaskbar = true;
        DoubleBuffered = true;

        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                Icon = Icon.ExtractAssociatedIcon(exe);
        }
        catch
        {
            // The default icon is fine.
        }

        _title.Text = "PVP PRACTICE";
        _title.Font = new Font("Segoe UI", 15f, FontStyle.Bold);
        _title.ForeColor = TextMain;
        _title.BackColor = Bg;
        _title.AutoSize = true;
        _title.Location = new Point(24, 20);

        _status.Text = "Starting...";
        _status.Font = new Font("Segoe UI", 9.5f);
        _status.ForeColor = TextDim;
        _status.BackColor = Bg;
        _status.AutoEllipsis = true;
        _status.AutoSize = false;
        _status.Location = new Point(24, 66);
        _status.Size = new Size(372, 40);

        _progress.Location = new Point(24, 112);
        _progress.Size = new Size(372, 6);
        _progress.BackColor = Bg;

        _userPanel.Location = new Point(0, 130);
        _userPanel.Size = new Size(W, 100);
        _userPanel.BackColor = Bg;
        _userPanel.Visible = false;

        _userLabel.Text = "Enter your Minecraft username";
        _userLabel.Font = new Font("Segoe UI", 9.5f);
        _userLabel.ForeColor = TextMain;
        _userLabel.BackColor = Bg;
        _userLabel.AutoSize = true;
        _userLabel.Location = new Point(24, 0);

        _userBox.Font = new Font("Segoe UI", 11f);
        _userBox.BackColor = PanelColor;
        _userBox.ForeColor = TextMain;
        _userBox.BorderStyle = BorderStyle.FixedSingle;
        _userBox.MaxLength = 16;
        _userBox.Location = new Point(24, 24);
        _userBox.Size = new Size(250, 32);
        _userBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                OnPlayClicked();
            }
        };

        _userHint.Text = "3-16 letters, numbers, or _";
        _userHint.Font = new Font("Segoe UI", 8f);
        _userHint.ForeColor = TextDim;
        _userHint.BackColor = Bg;
        _userHint.AutoSize = true;
        _userHint.Location = new Point(24, 62);

        _playButton.Text = "Play";
        _playButton.Font = new Font("Segoe UI", 10f, FontStyle.Bold);
        _playButton.BackColor = Accent;
        _playButton.ForeColor = Color.White;
        _playButton.FlatStyle = FlatStyle.Flat;
        _playButton.FlatAppearance.BorderSize = 0;
        _playButton.FlatAppearance.MouseOverBackColor = AccentHover;
        _playButton.TabStop = false;
        _playButton.Cursor = Cursors.Hand;
        _playButton.Location = new Point(286, 24);
        _playButton.Size = new Size(110, 32);
        _playButton.Click += (_, _) => OnPlayClicked();

        _userPanel.Controls.Add(_userLabel);
        _userPanel.Controls.Add(_userBox);
        _userPanel.Controls.Add(_userHint);
        _userPanel.Controls.Add(_playButton);

        _closeButton.Text = "×";
        _closeButton.Font = new Font("Segoe UI", 12f);
        _closeButton.ForeColor = TextDim;
        _closeButton.BackColor = Bg;
        _closeButton.FlatStyle = FlatStyle.Flat;
        _closeButton.FlatAppearance.BorderSize = 0;
        _closeButton.FlatAppearance.MouseOverBackColor = PanelColor;
        _closeButton.TabStop = false;
        _closeButton.Cursor = Cursors.Hand;
        _closeButton.SetBounds(382, 8, 28, 28);
        _closeButton.Click += (_, _) =>
        {
            _cts?.Cancel();
            Close();
        };

        Controls.Add(_title);
        Controls.Add(_status);
        Controls.Add(_progress);
        Controls.Add(_userPanel);
        Controls.Add(_closeButton);

        MouseDown += DragWindow;
        _title.MouseDown += DragWindow;
        _status.MouseDown += DragWindow;
    }

    private void DragWindow(object? sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
            return;
        ReleaseCapture();
        SendMessage(Handle, 0xA1, 0x2, 0);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Width > 0 && Height > 0)
        {
            using GraphicsPath path = Ui.Rounded(new RectangleF(0, 0, Width, Height), Radius);
            Region?.Dispose();
            Region = new Region(path);
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;

        using (var accentBrush = new SolidBrush(Accent))
            e.Graphics.FillRectangle(accentBrush, 24, 52, 44, 3);

        using var borderPen = new Pen(Color.FromArgb(64, 56, 92), 1f);
        using GraphicsPath border = Ui.Rounded(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), Radius);
        e.Graphics.DrawPath(borderPen, border);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        LauncherConfig config = ConfigStore.Load();
        if (string.IsNullOrWhiteSpace(config.Username) || _options.ChangeName)
            ShowUserPanel(config.Username);
        else
            _ = StartPipelineAsync(config);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _cts?.Cancel();
        base.OnFormClosing(e);
    }

    private void ShowUserPanel(string existingName)
    {
        _progress.Visible = false;
        _progress.Fraction = 0;
        SetStatus("Set your username to start.", TextDim);
        _userPanel.Visible = true;
        _userBox.Text = existingName ?? "";
        BeginInvoke(new Action(() =>
        {
            if (IsDisposed)
                return;
            _userBox.Focus();
            _userBox.SelectAll();
        }));
    }

    private void OnPlayClicked()
    {
        if (_started)
            return;

        string name = _userBox.Text.Trim();
        if (!UserName.IsValid(name))
        {
            SetStatus("Username: 3-16 letters, numbers or _ only.", ErrorColor);
            _userBox.Focus();
            return;
        }

        LauncherConfig config = ConfigStore.Load();
        config.Username = name;
        try
        {
            ConfigStore.Save(config);
            Log.Info("Username saved: " + name);
        }
        catch (Exception ex)
        {
            Log.Error("Could not save username.", ex);
            SetStatus("Could not save your username.", ErrorColor);
            return;
        }

        _userPanel.Visible = false;
        _ = StartPipelineAsync(config);
    }

    private void SetStatus(string text, Color color)
    {
        _lastStatus = text;
        _status.ForeColor = color;
        _status.Text = text;
    }

    private void ApplyProgress(ProgressUpdate update)
    {
        if (IsDisposed)
            return;
        if (update.Status != _lastStatus)
        {
            _lastStatus = update.Status;
            _status.ForeColor = TextDim;
            _status.Text = update.Status;
        }
        _progress.Fraction = update.Fraction;
    }

    private async Task StartPipelineAsync(LauncherConfig config)
    {
        if (_started)
            return;
        _started = true;
        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;

        _progress.Visible = true;
        IProgress<ProgressUpdate> progress = new Progress<ProgressUpdate>(ApplyProgress);

        try
        {
            Log.Info("Pipeline start. Pack source: " + (_options.TestMrpack ?? CliOptions.ManifestUrl));
            progress.Report(new ProgressUpdate("Checking for updates...", null));

            ManagedState managed = ManagedFilesStore.Load();
            var syncer = new PackSyncer(Net.Client);
            SyncResult sync = await syncer.SyncAsync(_options.TestMrpack, config, managed, _options.ForceSync, progress, ct);
            Log.Info($"Pack ready: {sync.PackVersion} (MC {sync.MinecraftVersion}, Fabric {sync.FabricLoaderVersion}, offline={sync.OfflineFallback})");

            bool configChanged = false;
            if (!string.Equals(config.InstalledPackVersion, sync.PackVersion, StringComparison.Ordinal))
            {
                config.InstalledPackVersion = sync.PackVersion;
                configChanged = true;
                Log.Info("Saved installed_pack_version=" + sync.PackVersion);
            }
            if (configChanged)
                ConfigStore.Save(config);

            int ramMb = RamCalc.Compute(config.RamMb);
            var game = new GameRunner();
            InstallOutcome install = await game.InstallAsync(sync, config, _options.Repair, progress, ct);
            string versionName = install.VersionName;
            if (install.InstalledNow)
            {
                config.InstalledMcVersion = sync.MinecraftVersion;
                config.InstalledFabricVersion = sync.FabricLoaderVersion;
                ConfigStore.Save(config);
                Log.Info($"Saved installed_mc_version={sync.MinecraftVersion}, installed_fabric_version={sync.FabricLoaderVersion}");
            }
            progress.Report(new ProgressUpdate("Starting Minecraft...", 1));
            System.Diagnostics.Process process = await game.BuildAndStartAsync(config.Username, versionName, ramMb, ct);
            Log.Info("Minecraft process started. PID=" + process.Id);

            // Hide the splash window while Minecraft starts.
            Hide();

            Task waitForExit = process.WaitForExitAsync(CancellationToken.None);
            Task tenSeconds = Task.Delay(TimeSpan.FromSeconds(10), ct);
            Task first = await Task.WhenAny(waitForExit, tenSeconds);

            if (first == waitForExit)
            {
                int code = process.ExitCode;
                if (code != 0)
                {
                    Log.Error("Minecraft closed within 10 seconds with exit code " + code);
                    MessageBox.Show(
                        "Minecraft closed with an error.\n\nSee the log file for details:\n" + AppPaths.LogPath,
                        "PvP Practice",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Error);
                }
                else
                {
                    Log.Info("Minecraft exited within 10 seconds with code 0.");
                }
            }
            else
            {
                Log.Info("Minecraft is still running after 10 seconds. The launcher now closes.");
            }

            if (!IsDisposed)
                Close();
        }
        catch (OperationCanceledException)
        {
            Log.Info("Startup cancelled.");
        }
        catch (Exception ex)
        {
            Log.Error("Startup failed.", ex);
            ShowError(ex);
        }
    }

    private void ShowError(Exception ex)
    {
        if (IsDisposed)
            return;
        Show();
        _userPanel.Visible = false;
        _progress.Visible = true;
        _progress.Fraction = 0;
        SetStatus("Something went wrong. Details are in the log file.", ErrorColor);

        string message = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
        MessageBox.Show(
            this,
            message + "\n\nLog file:\n" + AppPaths.LogPath,
            "PvP Practice",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
}
