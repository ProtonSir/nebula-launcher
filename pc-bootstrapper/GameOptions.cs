namespace PvPPractice;

/// <summary>Small, safe edits to Minecraft options.txt (other lines are kept as they are).</summary>
public static class GameOptions
{
    /// <summary>Writes narrator:0 and onboardAccessibility:false so Minecraft never shows the Narrator screen.</summary>
    public static void EnsureNarratorOff(string gameDir)
    {
        string path = Path.Combine(gameDir, "options.txt");
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();

        Set(lines, "onboardAccessibility", "false");
        Set(lines, "narrator", "0");

        Directory.CreateDirectory(gameDir);
        string temp = path + ".tmp";
        File.WriteAllLines(temp, lines);
        File.Move(temp, path, true);
        Log.Info("options.txt: narrator:0 and onboardAccessibility:false are set (" + path + ")");
    }

    private static void Set(List<string> lines, string key, string value)
    {
        string prefix = key + ":";
        int index = lines.FindIndex(l => l.StartsWith(prefix, StringComparison.Ordinal));
        if (index >= 0)
            lines[index] = prefix + value;
        else
            lines.Add(prefix + value);
    }
}
