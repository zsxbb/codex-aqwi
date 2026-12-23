using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace CodexClient;

internal static class GameLocator
{
    public const string GameExeName = "AdventureQuest Worlds Infinity.exe";
    public const string GameDataFolder = "AdventureQuest Worlds Infinity_Data";
    private const string GameSubPath = @"steamapps\common\AdventureQuest Worlds Unity Playtest";

    private static string ConfigPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CodexClient", "gamepath.txt");

    public static string FindGameRoot()
    {
        // 1. Saved user choice
        try
        {
            if (File.Exists(ConfigPath))
            {
                string saved = File.ReadAllText(ConfigPath).Trim();
                if (IsValidGameRoot(saved)) return saved;
            }
        }
        catch { }

        // 2. Placed directly inside game folder
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        if (IsValidGameRoot(baseDir))
        {
            SaveGameRoot(baseDir);
            return baseDir;
        }

        // 3. Steam registry + all libraryfolders.vdf entries
        foreach (string steamRoot in GetSteamRoots())
        {
            string candidate = Path.Combine(steamRoot, GameSubPath);
            if (IsValidGameRoot(candidate))
            {
                SaveGameRoot(candidate);
                return candidate;
            }
        }

        // 4. Common fallback
        string fallback = @"C:\Program Files (x86)\Steam\" + GameSubPath;
        if (IsValidGameRoot(fallback))
        {
            SaveGameRoot(fallback);
            return fallback;
        }

        return null;
    }

    public static string GetManagedDir(string gameRoot) =>
        Path.Combine(gameRoot, GameDataFolder, "Managed");

    public static string GetExePath(string gameRoot) =>
        Path.Combine(gameRoot, GameExeName);

    public static bool IsValidGameRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        return File.Exists(GetExePath(path)) && File.Exists(Path.Combine(GetManagedDir(path), "Assembly-CSharp.dll"));
    }

    public static void SaveGameRoot(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
            File.WriteAllText(ConfigPath, path);
        }
        catch { }
    }

    private static IEnumerable<string> GetSteamRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            string path = key?.GetValue("SteamPath") as string;
            if (!string.IsNullOrEmpty(path))
                roots.Add(path.Replace('/', '\\'));
        }
        catch { }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
            string path = key?.GetValue("InstallPath") as string;
            if (!string.IsNullOrEmpty(path))
                roots.Add(path.Replace('/', '\\'));
        }
        catch { }

        var initial = new List<string>(roots);
        foreach (string root in initial)
        {
            string vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;
            try
            {
                string content = File.ReadAllText(vdf);
                foreach (Match m in Regex.Matches(content, "\"path\"\\s+\"([^\"]+)\""))
                {
                    string lib = m.Groups[1].Value.Replace(@"\\", @"\");
                    if (Directory.Exists(lib)) roots.Add(lib);
                }
            }
            catch { }
        }

        return roots;
    }
}
