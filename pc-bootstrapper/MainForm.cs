using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace PvPPractice;

/// <summary>Full-window launcher window: native dark titlebar + WebView2 host for wwwroot/index.html.</summary>
public sealed class MainForm : Form
{
    private const string AppHost = "pvppractice.local";
    private const string FilesHost = "userfiles.pvppractice.local";

    private readonly CliOptions _options;
    private readonly WebView2 _web = new();
    private LauncherBridge? _bridge;

    public LauncherBridge? Bridge => _bridge;
    public bool PageReady { get; private set; }

    public MainForm(CliOptions options)
    {
        _options = options;
        Text = "PvP Practice";
        BackColor = Color.FromArgb(7, 10, 18);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(1320, 800);
        MinimumSize = new Size(1080, 690);
        WindowState = FormWindowState.Maximized;
        DpiChanged += (_, _) => ApplyDpiBounds();
        try
        {
            string? exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                Icon = Icon.ExtractAssociatedIcon(exe);
        }
        catch
        {
            // Default window icon is fine.
        }

        _web.Dock = DockStyle.Fill;
        _web.DefaultBackgroundColor = Color.FromArgb(7, 10, 18);
        Controls.Add(_web);

        Load += async (_, _) => await InitWebViewAsync();
        FormClosed += (_, _) =>
        {
            _bridge?.Dispose();
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyDpiBounds();
        ApplyDarkTitlebar();
    }

    private void ApplyDpiBounds()
    {
        try
        {
            double scale = Math.Max(1.0, DeviceDpi / 96.0);
            Rectangle area = Screen.FromHandle(Handle).WorkingArea;
            // Guarantee at least ~1060x660 CSS pixels so Play, Hero, and Leaderboard never clip at any Windows GUI scale.
            int minW = Math.Min((int)Math.Round(1080 * scale), Math.Max(900, area.Width - 24));
            int minH = Math.Min((int)Math.Round(690 * scale), Math.Max(600, area.Height - 24));
            MinimumSize = new Size(minW, minH);
            if (WindowState == FormWindowState.Normal)
            {
                int w = Math.Max(minW, Math.Min((int)Math.Round(1240 * scale), area.Width - 40));
                int h = Math.Max(minH, Math.Min((int)Math.Round(760 * scale), area.Height - 40));
                Size = new Size(w, h);
            }
        }
        catch
        {
            // Fall back to constructor MinimumSize.
        }
    }

    private void ApplyDarkTitlebar()
    {
        try
        {
            int enabled = 1;
            // DWMWA_USE_IMMERSIVE_DARK_MODE (20 on Windows 10 2004+ / Windows 11, 19 on older builds)
            if (DwmSetWindowAttribute(Handle, 20, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(Handle, 19, ref enabled, sizeof(int));
            // DWMWA_WINDOW_CORNER_PREFERENCE (33): 2 = DWMWCP_ROUND (crisp rounded corners on Windows 11)
            int cornerPref = 2;
            DwmSetWindowAttribute(Handle, 33, ref cornerPref, sizeof(int));
            // DWMWA_BORDER_COLOR (34): subtle luminous steel rim (#2b3b52 -> 0x00523B2B) for depth even with OS shadows OFF
            int borderColor = 0x00523B2B;
            DwmSetWindowAttribute(Handle, 34, ref borderColor, sizeof(int));
            // DWMWA_CAPTION_COLOR (35): matches #090c15 launcher header seamlessly
            int captionColor = 0x00150C09; // 0x00BBGGRR -> #090c15
            int textColor = 0x00F8F2EE;    // #eef2f8
            DwmSetWindowAttribute(Handle, 35, ref captionColor, sizeof(int));
            DwmSetWindowAttribute(Handle, 36, ref textColor, sizeof(int));
        }
        catch (Exception ex)
        {
            Log.Warn("Dark titlebar not available: " + ex.Message);
        }
    }

    private async Task InitWebViewAsync()
    {
        try
        {
            WebAssets.Extract();
            Directory.CreateDirectory(AppPaths.UserFilesDir);

            CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewDataDir);
            await _web.EnsureCoreWebView2Async(environment);
            CoreWebView2 core = _web.CoreWebView2;

            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.IsPinchZoomEnabled = false;
            bool debug = _options.SelfTest || _options.SelfTestPhase2 || _options.SelfTestTasks;
            core.Settings.AreDevToolsEnabled = debug;
            core.Settings.AreBrowserAcceleratorKeysEnabled = debug;

            core.SetVirtualHostNameToFolderMapping(AppHost, AppPaths.WebDir, CoreWebView2HostResourceAccessKind.Allow);
            core.SetVirtualHostNameToFolderMapping(FilesHost, AppPaths.UserFilesDir, CoreWebView2HostResourceAccessKind.Allow);

            _bridge = new LauncherBridge(_options, this);

            core.WebMessageReceived += (_, e) =>
            {
                string json = e.WebMessageAsJson;
                _ = Task.Run(() => _bridge?.HandleMessageAsync(json));
            };
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                try
                {
                    BrowserLauncher.Open(e.Uri, _bridge?.Config.PreferredBrowser ?? "chrome");
                }
                catch (Exception ex)
                {
                    Log.Warn("New window link blocked: " + ex.Message);
                }
            };
            core.NavigationStarting += (_, e) =>
            {
                if (!e.Uri.StartsWith("https://" + AppHost + "/", StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                    if (e.Uri.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                        BrowserLauncher.Open(e.Uri, _bridge?.Config.PreferredBrowser ?? "chrome");
                }
            };
            core.DocumentTitleChanged += (_, _) => { };

            // The page posts {action:"hello"} when its script is running.
            core.WebMessageReceived += (_, e) =>
            {
                if (e.WebMessageAsJson.Contains("\"hello\"", StringComparison.Ordinal))
                {
                    PageReady = true;
                    Log.Info("WebView page is ready.");
                }
            };

            Log.Info("Navigating to https://" + AppHost + "/index.html");
            core.Navigate("https://" + AppHost + "/index.html");

            if (_options.SelfTestTasks)
                _ = SelfTestRunner.RunTasksAsync(this, _options);
            else if (_options.SelfTest || _options.SelfTestPhase2)
                _ = SelfTestRunner.RunAsync(this, _options, _options.SelfTestPhase2);
        }
        catch (Exception ex)
        {
            Log.Error("WebView2 could not start.", ex);
            MessageBox.Show(
                "The launcher window could not start.\n\n" + ex.Message + "\n\nThe WebView2 Runtime is required (it is included with Windows 11 and Microsoft Edge).\n\nLog file:\n" + AppPaths.LogPath,
                "PvP Practice",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Close();
        }
    }

    /// <summary>Posts a JSON message to the page. Safe to call from any thread.</summary>
    public void PostJson(string json)
    {
        if (IsDisposed)
            return;
        if (InvokeRequired)
        {
            try { BeginInvoke(new Action(() => PostJson(json))); } catch { }
            return;
        }
        try
        {
            _web.CoreWebView2?.PostWebMessageAsJson(json);
        }
        catch (Exception ex)
        {
            Log.Warn("PostWebMessageAsJson failed: " + ex.Message);
        }
    }

    public async Task<string> ExecuteScriptAsync(string script)
    {
        if (InvokeRequired)
            return await (Task<string>)Invoke(new Func<Task<string>>(() => ExecuteScriptAsync(script)));
        try
        {
            return await _web.ExecuteScriptAsync(script);
        }
        catch (Exception ex)
        {
            Log.Warn("ExecuteScriptAsync failed: " + ex.Message);
            return "null";
        }
    }

    public void HideForGame()
    {
        Log.Info("Launch behavior 'minimize': hiding the launcher while Minecraft runs.");
        Hide();
    }

    public void RestoreAfterGame()
    {
        Log.Info("Minecraft exited: restoring the launcher window.");
        if (IsDisposed)
            return;
        Show();
        if (WindowState == FormWindowState.Minimized)
            WindowState = FormWindowState.Maximized;
        Activate();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
