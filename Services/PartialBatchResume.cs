using System.Text;

namespace ElevateHelperWinUI.Services;

internal static class PartialBatchResume
{
    public static PartialBatchInspection InspectIncompleteBatch(string folder)
    {
        string[] projects = Directory.GetFiles(folder, "*.elvx", SearchOption.TopDirectoryOnly)
            .OrderBy(path => Path.GetFileName(path), NaturalFileNameComparer.Instance).ToArray();
        if (projects.Length == 0)
            return PartialBatchInspection.Refused("В папке нет файлов .elvx.");

        string summaryPath = Path.Combine(folder, "batch_results.csv");
        bool summaryExists = File.Exists(summaryPath) && new FileInfo(summaryPath).Length > 0;
        DateTime summaryWriteTime = summaryExists ? File.GetLastWriteTimeUtc(summaryPath) : DateTime.MinValue;
        if (!summaryExists)
        {
            bool anyNonEmptyCsv = projects.Any(project => FindResultCsv(project, DateTime.MinValue) is not null);
            if (anyNonEmptyCsv)
                return PartialBatchInspection.Refused("Есть результаты CSV, но отсутствует batch_results.csv для проверки их соответствия.");
            return new PartialBatchInspection(true, false, null, projects, projects, new Dictionary<string, string>(), string.Empty, ';', Encoding.UTF8);
        }

        try
        {
            (Encoding encoding, char delimiter) = ReadFormat(summaryPath);
            string[] lines = File.ReadAllLines(summaryPath, encoding);
            if (lines.Length < 2 || string.IsNullOrWhiteSpace(lines[0]))
                return PartialBatchInspection.Refused("batch_results.csv не содержит строк результатов.");

            Dictionary<string, string> resultRows = new(StringComparer.OrdinalIgnoreCase);
            foreach (string line in lines.Skip(1).Where(line => !string.IsNullOrWhiteSpace(line)))
            {
                string? key = FirstCell(line, delimiter);
                if (string.IsNullOrWhiteSpace(key))
                    return PartialBatchInspection.Refused("Не удалось проверить структуру batch_results.csv.");
                string stem = ProjectStem(key);
                if (!resultRows.TryAdd(stem, line))
                {
                    return PartialBatchInspection.Refused("Duplicate project in batch_results.csv.");
                }
            }

            // Archived batches can have a final ELVX write 2–4 seconds after the results.
            // Only use this tolerance to identify a complete set, never to merge partial results.
            bool fullSet = resultRows.Count == projects.Length;
            List<string> missing = [];
            Dictionary<string, string> validRows = new(StringComparer.OrdinalIgnoreCase);
            foreach (string project in projects)
            {
                string stem = Path.GetFileNameWithoutExtension(project);
                DateTime projectWriteTime = File.GetLastWriteTimeUtc(project);
                bool csvPresent = FindResultCsv(project, projectWriteTime) is not null;
                bool summaryPresent = resultRows.ContainsKey(stem) && summaryWriteTime >= projectWriteTime;
                if (csvPresent && summaryPresent)
                {
                    validRows[stem] = resultRows[stem];
                    continue;
                }

                missing.Add(project);
                DateTime earliest = projectWriteTime.AddSeconds(-4);
                fullSet &= resultRows.ContainsKey(stem) && summaryWriteTime >= earliest &&
                    FindResultCsv(project, earliest) is not null;
            }

            return new PartialBatchInspection(true, missing.Count == 0, null, projects, missing, validRows, lines[0], delimiter, encoding)
            {
                HasFullResultSet = fullSet,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException or ArgumentException)
        {
            return PartialBatchInspection.Refused($"Не удалось проверить результаты: {ex.Message}");
        }
    }

    // Elevate exports either <project>.csv or <project>_elvx.csv depending on the version.
    internal static string? FindResultCsv(string project, DateTime minimumWriteTimeUtc)
    {
        string plain = Path.ChangeExtension(project, ".csv");
        string extended = Path.ChangeExtension(project, null) + "_elvx.csv";
        foreach (string path in new[] { plain, extended })
        {
            string name = Path.GetFileName(path);
            if (name.Equals("batch_results.csv", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("floor_area.csv", StringComparison.OrdinalIgnoreCase)) continue;

            FileInfo csv = new(path);
            if (csv.Exists && csv.Length > 0 && csv.LastWriteTimeUtc >= minimumWriteTimeUtc)
            {
                return path;
            }
        }

        return null;
    }

    public static PartialBatchResumeSession? Create(string folder, PartialBatchInspection inspection)
    {
        if (!inspection.CanResume || inspection.IsComplete || inspection.MissingProjects.Count == 0) return null;
        string temp = Path.Combine(Path.GetTempPath(), "ElevateHelperResume", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            foreach (string project in inspection.MissingProjects)
            {
                File.Copy(project, Path.Combine(temp, Path.GetFileName(project)));
            }

            return new PartialBatchResumeSession(folder, temp, inspection);
        }
        catch
        {
            Directory.Delete(temp, recursive: true);
            throw;
        }
    }

    private static (Encoding Encoding, char Delimiter) ReadFormat(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Encoding encoding = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf
            ? new UTF8Encoding(true)
            : new UTF8Encoding(false, true);
        string sample;
        try { sample = encoding.GetString(bytes); }
        catch (DecoderFallbackException)
        {
            encoding = Encoding.GetEncoding(1251);
            sample = encoding.GetString(bytes);
        }
        string firstLine = sample.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        char delimiter = CountOutsideQuotes(firstLine, ';') >= CountOutsideQuotes(firstLine, ',') ? ';' : ',';
        return (encoding, delimiter);
    }

    private static int CountOutsideQuotes(string text, char target)
    {
        bool quoted = false; int count = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '"') { if (quoted && i + 1 < text.Length && text[i + 1] == '"') i++; else quoted = !quoted; }
            else if (!quoted && text[i] == target) count++;
        }
        return count;
    }

    private static string? FirstCell(string line, char delimiter)
    {
        StringBuilder value = new(); bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char ch = line[i];
            if (ch == '"') { if (quoted && i + 1 < line.Length && line[i + 1] == '"') { value.Append('"'); i++; } else quoted = !quoted; }
            else if (!quoted && ch == delimiter) return value.ToString().Trim();
            else value.Append(ch);
        }
        return quoted ? null : value.ToString().Trim();
    }

    private static string ProjectStem(string value)
    {
        string name = Path.GetFileName(value.Trim());
        string extension = Path.GetExtension(name);
        return extension.Equals(".elvx", StringComparison.OrdinalIgnoreCase) ||
               extension.Equals(".csv", StringComparison.OrdinalIgnoreCase)
            ? name[..^extension.Length]
            : name;
    }

    private sealed class NaturalFileNameComparer : IComparer<string>
    {
        public static NaturalFileNameComparer Instance { get; } = new();
        public int Compare(string? left, string? right)
        {
            left ??= string.Empty; right ??= string.Empty;
            int a = 0, b = 0;
            while (a < left.Length && b < right.Length)
            {
                if (char.IsDigit(left[a]) && char.IsDigit(right[b]))
                {
                    int startA = a, startB = b;
                    while (a < left.Length && left[a] == '0') a++;
                    while (b < right.Length && right[b] == '0') b++;
                    int digitsA = a; int digitsB = b;
                    while (a < left.Length && char.IsDigit(left[a])) a++;
                    while (b < right.Length && char.IsDigit(right[b])) b++;
                    int lengthCompare = (a - digitsA).CompareTo(b - digitsB);
                    if (lengthCompare != 0) return lengthCompare;
                    int numericCompare = string.Compare(left, digitsA, right, digitsB, a - digitsA, StringComparison.OrdinalIgnoreCase);
                    if (numericCompare != 0) return numericCompare;
                    int zeroCompare = (digitsA - startA).CompareTo(digitsB - startB);
                    if (zeroCompare != 0) return zeroCompare;
                }
                else
                {
                    int compare = char.ToUpperInvariant(left[a]).CompareTo(char.ToUpperInvariant(right[b]));
                    if (compare != 0) return compare;
                    a++; b++;
                }
            }
            return (left.Length - a).CompareTo(right.Length - b);
        }
    }
}

internal sealed record PartialBatchInspection(
    bool CanResume,
    bool IsComplete,
    string? RefusalReason,
    IReadOnlyList<string> Projects,
    IReadOnlyList<string> MissingProjects,
    IReadOnlyDictionary<string, string> ExistingRows,
    string Header,
    char Delimiter,
    Encoding Encoding)
{
    public bool HasFullResultSet { get; init; }

    public static PartialBatchInspection Refused(string reason) => new(false, false, reason, [], [], new Dictionary<string, string>(), string.Empty, ';', Encoding.UTF8);
}

internal sealed class PartialBatchResumeSession : IDisposable
{
    private readonly string originalFolder;
    private readonly PartialBatchInspection inspection;
    private readonly Dictionary<string, (long Size, DateTime Modified)> baseline;
    public string WorkingFolder { get; }

    internal PartialBatchResumeSession(string originalFolder, string workingFolder, PartialBatchInspection inspection)
    {
        this.originalFolder = originalFolder;
        WorkingFolder = workingFolder;
        this.inspection = inspection;
        baseline = Snapshot();
    }

    private Dictionary<string, (long Size, DateTime Modified)> Snapshot()
    {
        return new DirectoryInfo(originalFolder).EnumerateFiles()
            .Where(file => file.Extension.Equals(".elvx", StringComparison.OrdinalIgnoreCase) ||
                file.Extension.Equals(".elvr", StringComparison.OrdinalIgnoreCase) ||
                file.Extension.Equals(".csv", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(file => file.Name, file => (file.Length, file.LastWriteTimeUtc), StringComparer.OrdinalIgnoreCase);
    }

    public void CommitAvailableOutputs(bool requireComplete = false)
    {
        PartialBatchInspection staged = PartialBatchResume.InspectIncompleteBatch(WorkingFolder);
        if (!requireComplete && staged.ExistingRows.Count == 0) return;
        if (!staged.CanResume || staged.Delimiter != inspection.Delimiter || staged.Header != inspection.Header ||
            (requireComplete && !staged.IsComplete))
        {
            throw new InvalidDataException("The resumed batch did not produce compatible results.");
        }

        var current = Snapshot();
        if (baseline.Count != current.Count || baseline.Any(pair =>
            !current.TryGetValue(pair.Key, out var value) || value != pair.Value))
        {
            throw new IOException("The project or its results changed during calculation. Existing files were left unchanged.");
        }

        Dictionary<string, string> rows = new(inspection.ExistingRows, StringComparer.OrdinalIgnoreCase);
        List<string> outputs = [];
        foreach (string project in inspection.MissingProjects)
        {
            string stem = Path.GetFileNameWithoutExtension(project);
            if (!staged.ExistingRows.TryGetValue(stem, out string? row)) continue;
            rows.Add(stem, RewriteStageFolder(row, inspection.Delimiter));
            string stagedProject = Path.Combine(WorkingFolder, Path.GetFileName(project));
            string csv = PartialBatchResume.FindResultCsv(stagedProject, File.GetLastWriteTimeUtc(stagedProject))
                ?? throw new InvalidDataException($"Missing result for {stem}.");
            outputs.Add(Path.GetFileName(csv));
            if (File.Exists(Path.Combine(WorkingFolder, stem + ".elvr"))) outputs.Add(stem + ".elvr");
        }

        if (requireComplete && rows.Count != inspection.Projects.Count)
        {
            throw new InvalidDataException("Missing project results in the resumed batch.");
        }

        List<string> lines = [inspection.Header];
        foreach (string project in inspection.Projects)
        {
            if (rows.TryGetValue(Path.GetFileNameWithoutExtension(project), out string? row)) lines.Add(row);
        }

        // Prepare on the destination volume so each replacement is atomic, including on network drives.
        string staging = Path.Combine(originalFolder, $".elevate-merge-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            foreach (string name in outputs)
            {
                File.Copy(Path.Combine(WorkingFolder, name), Path.Combine(staging, name));
            }

            File.WriteAllLines(Path.Combine(staging, "batch_results.csv"), lines, inspection.Encoding);
            foreach (string name in outputs.Append("batch_results.csv"))
            {
                File.Move(Path.Combine(staging, name), Path.Combine(originalFolder, name),
                    overwrite: baseline.ContainsKey(name));
            }
        }
        finally
        {
            TryRemoveFolder(staging);
        }
    }

    private string RewriteStageFolder(string line, char delimiter)
    {
        List<string> cells = [];
        StringBuilder cell = new(); bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"') { if (quoted && i + 1 < line.Length && line[i + 1] == '"') { cell.Append('"'); i++; } else quoted = !quoted; }
            else if (c == delimiter && !quoted) { cells.Add(cell.ToString().Trim()); cell.Clear(); }
            else cell.Append(c);
        }
        if (quoted) throw new InvalidDataException("Malformed quoted row in batch_results.csv.");
        cells.Add(cell.ToString().Trim());
        for (int i = 0; i < Math.Min(cells.Count, 2); i++)
        {
            cells[i] = cells[i].Replace(WorkingFolder, originalFolder, StringComparison.OrdinalIgnoreCase);
        }
        return string.Join(delimiter, cells.Select(value => value.Contains(delimiter) || value.Contains('"')
            ? $"\"{value.Replace("\"", "\"\"")}\""
            : value));
    }

    public void Dispose() => TryRemoveFolder(WorkingFolder);

    private static void TryRemoveFolder(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
