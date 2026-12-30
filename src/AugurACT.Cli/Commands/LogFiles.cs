using System.Text.RegularExpressions;
using AugurACT.Core.Encounters;

namespace AugurACT.Cli.Commands;

// Finding saved logs, and what their names say.
internal static class LogFiles
{
    private static readonly Regex LogName = new(@"^eq2log_(?<name>[^.]+)", RegexOptions.CultureInvariant);

    // Files and folders (every eq2log_*.txt inside), optionally only those written since a date.
    public static List<string> Expand(IEnumerable<string> paths, DateTime? since)
    {
        var files = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                files.AddRange(Directory.EnumerateFiles(path, "eq2log_*.txt"));
            }
            else if (File.Exists(path))
            {
                files.Add(path);
            }
            else
            {
                Console.Error.WriteLine($"not found: {path}");
            }
        }

        return files
            .Where(f => since == null || File.GetLastWriteTime(f) >= since)
            .Distinct()
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();
    }

    // The Untold dungeon stages each character's logs show (UntoldStages), by file. A character's files are read in
    // order, so a stage committed at the end of one file still holds for the instance in the next.
    public static Dictionary<string, UntoldStages> ReadStages(IReadOnlyList<string> files)
    {
        var byFile = new Dictionary<string, UntoldStages>();
        var characters = files.GroupBy(f => LoggerName(f) ?? f).Select(g => (Stages: new UntoldStages(), Files: g.ToList())).ToList();
        foreach (var (stages, list) in characters)
        {
            foreach (var file in list)
            {
                byFile[file] = stages;
            }
        }

        Parallel.ForEach(characters, character =>
        {
            var reader = character.Stages.NewReader();
            foreach (var file in character.Files)
            {
                foreach (var line in File.ReadLines(file))
                {
                    reader.Feed(line);
                }
            }
        });

        return byFile;
    }

    // The logging character, from the eq2log_<Character> file name.
    public static string? LoggerName(string path)
    {
        var name = LogName.Match(Path.GetFileName(path));
        return name.Success ? name.Groups["name"].Value : null;
    }
}
