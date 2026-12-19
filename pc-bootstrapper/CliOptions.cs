namespace PvPPractice;

public sealed class CliOptions
{
    public const string ManifestUrl = "https://pvp-practice.pages.dev/launcher/pc-manifest.json";

    public bool ChangeName { get; private set; }

    /// <summary>Local .mrpack path for testing before Cloudflare is set up.</summary>
    public string? TestMrpack { get; private set; }

    /// <summary>Re-apply the pack even when the installed version matches.</summary>
    public bool ForceSync { get; private set; }

    /// <summary>Re-run the Minecraft, Fabric and Java install even when it is already installed.</summary>
    public bool Repair { get; private set; }

    public string[] RawArgs { get; private set; } = Array.Empty<string>();

    public static CliOptions Parse(string[] args)
    {
        var o = new CliOptions { RawArgs = args };
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            if (a.Equals("--change-name", StringComparison.OrdinalIgnoreCase))
            {
                o.ChangeName = true;
            }
            else if (a.Equals("--force-sync", StringComparison.OrdinalIgnoreCase))
            {
                o.ForceSync = true;
            }
            else if (a.Equals("--repair", StringComparison.OrdinalIgnoreCase))
            {
                o.Repair = true;
            }
            else if (a.Equals("--test-mrpack", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                    throw new ArgumentException("--test-mrpack needs a path to a .mrpack file.");
                string path = args[++i].Trim().Trim('"');
                if (string.IsNullOrWhiteSpace(path))
                    throw new ArgumentException("--test-mrpack needs a path to a .mrpack file.");
                o.TestMrpack = Path.GetFullPath(path);
            }
        }
        return o;
    }
}
