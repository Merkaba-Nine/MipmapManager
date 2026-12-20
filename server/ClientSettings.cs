namespace MipmapManager.Server;

/// <summary>Reads the client plugin's BepInEx config so the server banner can say how the budget is set.</summary>
internal sealed record ClientSettings(bool AutoBudget, int BudgetMb, bool PerMap, bool Found)
{
    public static ClientSettings Default => new(true, 3891, false, false);

    private static string GameRoot()
    {
        // The server usually runs from <SPT>\SPT_Runtime (or <SPT>\SPT), with BepInEx in <SPT>.
        // Walk up from both the working folder and the server's own folder until a BepInEx folder turns up.
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            DirectoryInfo? dir = string.IsNullOrEmpty(start) ? null : new DirectoryInfo(start);
            for (int i = 0; dir != null && i < 4; i++, dir = dir.Parent)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "BepInEx"))) return dir.FullName;
            }
        }
        return Directory.GetCurrentDirectory();
    }

    public static bool ClientPluginInstalled()
    {
        string plugins = Path.Combine(GameRoot(), "BepInEx", "plugins");
        return Directory.Exists(plugins) &&
               Directory.EnumerateFiles(plugins, "MipmapManager.dll", SearchOption.AllDirectories).Any();
    }

    public static ClientSettings Load()
    {
        var result = Default;
        try
        {
            string cfg = Path.Combine(GameRoot(), "BepInEx", "config", "com.merkabanine.mipmapmanager.cfg");
            if (!File.Exists(cfg)) return result;

            string section = "";
            bool auto = result.AutoBudget, perMap = result.PerMap;
            int budget = result.BudgetMb;
            foreach (string raw in File.ReadLines(cfg))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                if (line.StartsWith('[')) { section = line.Trim('[', ']'); continue; }
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string key = line[..eq].Trim();
                string value = line[(eq + 1)..].Trim();

                if (section == "2. Auto Budget" && key == "Enable Auto Budget") bool.TryParse(value, out auto);
                else if (section == "1. Mipmap Streaming" && key == "Memory Budget (MB)") int.TryParse(value, out budget);
                else if (section == "3. Per-Map Budgets" && key == "Use Per-Map Budgets") bool.TryParse(value, out perMap);
            }
            return new ClientSettings(auto, budget, perMap, true);
        }
        catch
        {
            return result;
        }
    }

    public string Describe()
    {
        string mode = AutoBudget
            ? "mip budget set to Auto"
            : $"mip budget set to {BudgetMb} MB (fixed)";
        if (PerMap) mode += ", per-map budgets on";
        if (!Found) mode += " (defaults, config not created yet)";
        return mode;
    }
}
