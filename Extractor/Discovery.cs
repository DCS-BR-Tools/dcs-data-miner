using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Extractor;

public record DiscoveryResult(List<string> Profiles, List<string> Installations, List<string> RunningInstallations, int RunningProcessCount, List<string> Messages);

public static class Discovery
{
    private static readonly Guid SavedGamesId = new("4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4");

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid folderId, uint flags, IntPtr token, out IntPtr path);

    [SupportedOSPlatform("windows")]
    public static DiscoveryResult Find()
    {
        var messages = new List<string>();
        var savedGames = GetSavedGames(messages);
        var running = new List<string>();
        var processes = Process.GetProcessesByName("DCS");
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    var exe = process.MainModule?.FileName;
                    if (exe != null)
                    {
                        var root = Directory.GetParent(Path.GetDirectoryName(exe)!)?.FullName;
                        if (root != null) running.Add(root);
                    }
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                    messages.Add($"Could not inspect a running DCS process: {ex.Message}");
                }
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }

        var roots = new List<string>();
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(programFiles))
            roots.Add(Path.Combine(programFiles, "Eagle Dynamics"));
        try
        {
            var steam = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
            if (!string.IsNullOrWhiteSpace(steam))
            {
                var libraries = new List<string> { steam };
                var libraryFile = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(libraryFile))
                {
                    var text = File.ReadAllText(libraryFile);
                    foreach (Match match in Regex.Matches(text, "\"path\"\\s*\"((?:\\\\\\\\|[^\"])*)\"", RegexOptions.IgnoreCase))
                        libraries.Add(match.Groups[1].Value.Replace(@"\\", @"\"));
                }
                roots.AddRange(libraries.Select(library => Path.Combine(library, "steamapps", "common")));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            messages.Add($"Could not inspect Steam libraries: {ex.Message}");
        }
        return FindCandidates(savedGames, roots, running, processes.Length, messages);
    }

    internal static DiscoveryResult FindCandidates(string savedGames, IEnumerable<string> searchRoots,
        IEnumerable<string> runningRoots, int runningProcessCount, List<string>? messages = null)
    {
        messages ??= [];
        var profiles = new List<string>();
        var installations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Directory.Exists(savedGames))
                profiles.AddRange(Directory.EnumerateDirectories(savedGames, "DCS*").OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            messages.Add($"Could not inspect Saved Games: {ex.Message}");
        }
        foreach (var path in runningRoots)
        {
            if (IsInstallation(path))
            {
                installations.Add(path);
                running.Add(path);
            }
        }
        foreach (var root in searchRoots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (var path in Directory.EnumerateDirectories(root, "*DCS*"))
                    if (IsInstallation(path)) installations.Add(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                messages.Add($"Could not inspect installation directory {root}: {ex.Message}");
            }
        }
        if (runningProcessCount > 1)
            messages.Add("Multiple DCS processes are running; select the installation manually.");
        else if (runningProcessCount == 1 && running.Count != 1)
            messages.Add("The running DCS installation could not be identified; select it manually.");
        return new(profiles, installations.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList(),
            runningProcessCount == 1 ? running.ToList() : [], runningProcessCount, messages);
    }

    private static bool IsInstallation(string path) =>
        File.Exists(Path.Combine(path, "bin", "DCS.exe")) &&
        File.Exists(Path.Combine(path, "Scripts", "MissionScripting.lua"));

    private static string GetSavedGames(List<string> messages)
    {
        var id = SavedGamesId;
        var result = SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var pointer);
        if (result == 0)
        {
            try { return Marshal.PtrToStringUni(pointer) ?? ""; }
            finally { Marshal.FreeCoTaskMem(pointer); }
        }
        messages.Add($"Could not locate the Windows Saved Games folder (error 0x{result:X8}); using the default location.");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games");
    }
}
