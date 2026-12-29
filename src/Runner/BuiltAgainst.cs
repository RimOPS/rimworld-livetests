using System.Security.Cryptography;

namespace LiveTests.Runner;

/// <summary>
/// The Multiplayer a test mod was compiled against. The multiplayer module uses Multiplayer's internals, so with another
/// build its actions can fail in odd ways, or test something else than the run says. Such a run still goes on, with a warning.
/// </summary>
internal static class BuiltAgainst
{
    /// <summary>Written by TestMod.csproj into the test mod's folder: a SHA-256 and a file name on each line.</summary>
    public const string FileName = "built-against.txt";

    private const string MultiplayerId = "rwmt.multiplayer";

    /// <returns>
    /// A warning when the run's Multiplayer is not the one its test mod was compiled against, or when the test mod does not
    /// say which one that was, as one built by an older harness. Null when they fit, or without Multiplayer.
    /// </returns>
    public static string? Check(ModFolder testMod, IEnumerable<ModFolder> mods)
    {
        var multiplayer = mods.FirstOrDefault(m => m.PackageId == MultiplayerId);
        if (multiplayer == null) return null;
        var list = Path.Combine(testMod.Path, FileName);
        if (!File.Exists(list)) return Unknown("does not say which Multiplayer it was compiled against");
        var entries = File.ReadLines(list).Where(l => l.Trim() != "")
            .Select(l => l.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
        if (entries.Count == 0 || entries.Any(e => e.Length != 2)) return Unknown($"has a damaged {FileName}");
        foreach (var entry in entries)
        {
            var (hash, name) = (entry[0], entry[1]);
            var file = Path.Combine(multiplayer.Path, "1.7", "AssembliesCustom", name);
            if (File.Exists(file) && Hash(file).Equals(hash, StringComparison.OrdinalIgnoreCase)) continue;
            return $"The test mod in {testMod.Path} was compiled against another Multiplayer than the one in "
                + $"{multiplayer.Path} ({name} {(File.Exists(file) ? "differs" : "is missing")}), so the results may be wrong. "
                + "Build the test mod with LiveTestsMods set to that folder, or pass the Multiplayer folder it was built with as --mod.";
        }
        return null;

        string Unknown(string why) =>
            $"The test mod in {testMod.Path} {why}. Make sure it is the one in {multiplayer.Path}.";
    }

    private static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
