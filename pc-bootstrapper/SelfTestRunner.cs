using System.Diagnostics;
using System.Text.Json;

namespace PvPPractice;

/// <summary>
/// Scripted self-test gate. It drives the real UI through ExecuteScriptAsync and checks the
/// real bridge, pack sync, options.txt and process lifecycle, then writes logs\selftest-phaseN.txt.
/// </summary>
public static class SelfTestRunner
{
    public static async Task RunAsync(MainForm form, CliOptions options, bool phase2)
    {
        string resultPath = Path.Combine(AppPaths.LogsDir, phase2 ? "selftest-phase2.txt" : "selftest-phase1.txt");
        var lines = new List<string>();
        int checks = 0;
        int failed = 0;

        void Check(string name, bool ok, string detail)
        {
            checks++;
            if (!ok) failed++;
            string line = (ok ? "PASS" : "FAIL") + " | " + name + " | " + detail;
            lines.Add(line);
            Log.Info("SELFTEST " + line);
            File.WriteAllLines(resultPath, lines);
        }

        try
        {
            bool ready = false;
            for (int i = 0; i < 250; i++)
            {
                string v = await form.ExecuteScriptAsync("window.__pvpTest && window.__pvpTest.ready === true");
                if (v == "true")
                {
                    ready = true;
                    break;
                }
                await Task.Delay(200);
            }
            Check("webview-page-ready", ready, ready ? "index.html loaded, styles and bridge state applied" : "page did not become ready in 50 s");
            if (!ready)
            {
                Finish(form, lines, checks, failed, resultPath);
                return;
            }

            if (!phase2)
                await RunPhase1Async(form, options, Check);
            else
                await RunPhase2Async(form, Check);
        }
        catch (Exception ex)
        {
            failed++;
            checks++;
            lines.Add("FAIL | selftest-exception | " + ex.Message);
            Log.Error("Selftest exception.", ex);
        }

        Finish(form, lines, checks, failed, resultPath);
    }

    private static async Task RunPhase1Async(MainForm form, CliOptions options, Action<string, bool, string> check)
    {
        JsonElement s = await SnapshotAsync(form);
        bool clean = GetInt(s, "accounts") == 0 && !GetBool(s, "installed") && GetBool(s, "playLocked");
        check("clean-launch-0-accounts-play-locked", clean,
            $"accounts={GetInt(s, "accounts")}, installed={GetBool(s, "installed")}, playText=\"{GetStr(s, "playText")}\", playLocked={GetBool(s, "playLocked")}, installButtonVisible={GetBool(s, "installVisible")}");

        // Clicking the locked Play button must go to Accounts and must not start a game.
        await form.ExecuteScriptAsync("window.__pvpTest.click('playGameBtn')");
        s = await WaitSnapshotAsync(form, x => GetStr(x, "activeTab") == "accounts", 4000);
        bool lockedOk = GetStr(s, "activeTab") == "accounts" && !GetBool(s, "running") && GetInt(s, "accounts") == 0 &&
                        GetStr(s, "toast").ToLowerInvariant().Contains("account");
        check("play-is-locked-with-0-accounts", lockedOk,
            $"activeTab={GetStr(s, "activeTab")}, running={GetBool(s, "running")}, toast=\"{GetStr(s, "toast")}\"");

        // Create a Local account through the real Add Account modal.
        await form.ExecuteScriptAsync("window.__pvpTest.click('navAccounts')");
        await Task.Delay(250);
        await form.ExecuteScriptAsync("window.__pvpTest.click('openAddAccountModalBtn')");
        await Task.Delay(250);
        string modalOpen = await form.ExecuteScriptAsync("document.getElementById('addAccountModal').classList.contains('hidden') === false");
        check("add-account-modal-opens", modalOpen == "true", "addAccountModal visible=" + modalOpen);

        await form.ExecuteScriptAsync("document.getElementById('newLocalUsername').value = 'TestPlayer'; window.__pvpTest.click('addLocalAccountBtn')");
        s = await WaitSnapshotAsync(form, x => GetInt(x, "accounts") == 1, 6000);
        bool unlocked = GetInt(s, "accounts") == 1 && GetStr(s, "activeName") == "TestPlayer" &&
                        GetStr(s, "activeType") == "Local Account" && !GetBool(s, "playLocked") && GetStr(s, "playText") == "Play";
        check("local-account-unlocks-play", unlocked,
            $"accounts={GetInt(s, "accounts")}, active={GetStr(s, "activeName")} ({GetStr(s, "activeType")}), playText=\"{GetStr(s, "playText")}\", playLocked={GetBool(s, "playLocked")}");

        // Install the modpack with the real Install Modpack button.
        await form.ExecuteScriptAsync("window.__pvpTest.click('installPackBtn')");
        s = await WaitSnapshotAsync(form, x => GetBool(x, "installed") && GetInt(x, "packDoneCount") >= 1, 20 * 60 * 1000);
        bool installed = GetBool(s, "installed") && GetInt(s, "packDoneCount") >= 1;
        check("install-modpack-button-completes", installed,
            $"installed={GetBool(s, "installed")}, packDoneCount={GetInt(s, "packDoneCount")}, packVersion={GetStr(s, "packVersion")}, lastStep=\"{GetStr(s, "packStep")}\", modalVisible={GetBool(s, "packModalVisible")}");

        string optionsPath = Path.Combine(AppPaths.GameDir, "options.txt");
        string optionsText = File.Exists(optionsPath) ? File.ReadAllText(optionsPath) : "";
        bool optionsOk = optionsText.Contains("narrator:0") && optionsText.Contains("onboardAccessibility:false");
        check("options.txt-narrator-0-and-onboardAccessibility-false", optionsOk,
            $"path={optionsPath}, exists={File.Exists(optionsPath)}, narrator:0={optionsText.Contains("narrator:0")}, onboardAccessibility:false={optionsText.Contains("onboardAccessibility:false")}");

        string modsDir = Path.Combine(AppPaths.GameDir, "mods");
        int modFiles = Directory.Exists(modsDir) ? Directory.GetFiles(modsDir).Length : 0;
        LauncherConfig config = ConfigStore.Load();
        bool packState = modFiles > 0 && config.InstalledPackVersion.Length > 0;
        check("first-install-writes-pack-state", packState,
            $"game\\mods files={modFiles}, installed_pack_version={config.InstalledPackVersion}, installed_mc_version={config.InstalledMcVersion}, installed_fabric_version={config.InstalledFabricVersion}, game_dir={config.GameDir}");

        if (string.IsNullOrEmpty(options.TestGame))
        {
            check("play-launches-process-and-timer", false, "--test-game was not given, so the process lifecycle check did not run");
            check("stop-kills-process-and-restores-ui", false, "--test-game was not given, so the process lifecycle check did not run");
            return;
        }

        // Play -> Launching -> Running + live timer.
        await form.ExecuteScriptAsync("window.__pvpTest.click('playGameBtn')");
        s = await WaitSnapshotAsync(form, x => GetStr(x, "phase") == "running" && GetInt(x, "timerSec") >= 3 && GetBool(x, "runningBoxVisible"), 45000);
        int pid = form.Bridge?.GamePid ?? 0;
        bool runningOk = GetStr(s, "phase") == "running" && GetInt(s, "timerSec") >= 3 && GetBool(s, "runningBoxVisible") &&
                         GetBool(s, "running") && GetStr(s, "runningPhaseLabel") == "Running" && pid > 0 && IsAlive(pid);
        check("play-launches-process-and-timer", runningOk,
            $"phase={GetStr(s, "phase")}, label=\"{GetStr(s, "runningPhaseLabel")}\", timer={GetInt(s, "timerSec")}s, pid={pid}, processAlive={IsAlive(pid)}, runningBoxVisible={GetBool(s, "runningBoxVisible")}");

        // STOP (End Task) -> process tree killed, UI restored.
        await form.ExecuteScriptAsync("window.__pvpTest.click('stopGameBtn')");
        s = await WaitSnapshotAsync(form, x => !GetBool(x, "running") && !GetBool(x, "runningBoxVisible") && GetBool(x, "playGroupVisible"), 20000);
        await Task.Delay(600);
        bool killed = pid > 0 && !IsAlive(pid);
        bool restored = !GetBool(s, "running") && !GetBool(s, "runningBoxVisible") && GetBool(s, "playGroupVisible") &&
                        GetStr(s, "phase") == "stopped" && GetInt(s, "timerSec") == 0 && GetStr(s, "playText") == "Play";
        check("stop-kills-process-and-restores-ui", killed && restored,
            $"pid={pid}, processAliveAfterStop={IsAlive(pid)}, running={GetBool(s, "running")}, phase={GetStr(s, "phase")}, runningBoxVisible={GetBool(s, "runningBoxVisible")}, playGroupVisible={GetBool(s, "playGroupVisible")}, timer={GetInt(s, "timerSec")}, playText=\"{GetStr(s, "playText")}\"");
    }

    private static async Task RunPhase2Async(MainForm form, Action<string, bool, string> check)
    {
        JsonElement s = await SnapshotAsync(form);
        bool cached = GetBool(s, "installed") && GetBool(s, "playGroupVisible") && !GetBool(s, "packModalVisible") && GetInt(s, "accounts") >= 1;
        check("second-launch-cached-state", cached,
            $"installed={GetBool(s, "installed")}, playGroupVisible={GetBool(s, "playGroupVisible")}, accounts={GetInt(s, "accounts")}, active={GetStr(s, "activeName")}, packVersion={GetStr(s, "packVersion")}");

        int before = GetInt(s, "packDoneCount");
        var sw = Stopwatch.StartNew();
        // The install handler is used by the Install button. The button is hidden when installed, so call it again directly.
        await form.ExecuteScriptAsync("window.__pvpTest.click('installPackBtn')");
        s = await WaitSnapshotAsync(form, x => GetInt(x, "packDoneCount") > before, 120000);
        sw.Stop();

        bool skipped = form.Bridge?.LastInstallSkipped == true;
        string log = File.Exists(AppPaths.LogPath) ? File.ReadAllText(AppPaths.LogPath) : "";
        bool logSkip = log.Contains("Skipping all downloads", StringComparison.Ordinal);
        check("second-launch-skips-downloads", skipped && sw.ElapsedMilliseconds < 10000 && logSkip,
            $"skipped={skipped}, elapsed={sw.ElapsedMilliseconds} ms, logHasSkipLine={logSkip}, result={form.Bridge?.LastInstallResult}");

        check("second-launch-install-modal-closed", !GetBool(s, "packModalVisible") && GetBool(s, "installed"),
            $"packModalVisible={GetBool(s, "packModalVisible")}, lastStep=\"{GetStr(s, "packStep")}\", installed={GetBool(s, "installed")}");
    }

    private static void Finish(MainForm form, List<string> lines, int checks, int failed, string resultPath)
    {
        string summary = "SUMMARY | " + (failed == 0 ? "ALL PASS" : failed + " FAILED") + " | " + checks + " checks";
        lines.Add(summary);
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDir);
            File.WriteAllLines(resultPath, lines);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not write selftest result: " + ex.Message);
        }
        Log.Info("SELFTEST " + summary + " -> " + resultPath);
        Environment.ExitCode = failed == 0 ? 0 : 1;
        try
        {
            form.BeginInvoke(new Action(() =>
            {
                if (!form.IsDisposed)
                    form.Close();
            }));
        }
        catch
        {
            // The form may already be closing.
        }
    }

    private static async Task<JsonElement> SnapshotAsync(MainForm form)
    {
        string raw = await form.ExecuteScriptAsync("JSON.stringify(window.__pvpTest.snapshot())");
        string inner = "{}";
        try { inner = JsonSerializer.Deserialize<string>(raw) ?? "{}"; } catch { }
        try
        {
            using JsonDocument doc = JsonDocument.Parse(inner);
            return doc.RootElement.Clone();
        }
        catch
        {
            using JsonDocument empty = JsonDocument.Parse("{}");
            return empty.RootElement.Clone();
        }
    }

    private static async Task<JsonElement> WaitSnapshotAsync(MainForm form, Func<JsonElement, bool> predicate, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        JsonElement snap = await SnapshotAsync(form);
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            snap = await SnapshotAsync(form);
            if (predicate(snap))
                return snap;
            await Task.Delay(200);
        }
        return snap;
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static string GetStr(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static int GetInt(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : 0;

    private static bool GetBool(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;
}
