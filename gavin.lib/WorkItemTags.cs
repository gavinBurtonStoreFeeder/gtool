namespace Gavin.Lib;

public sealed record TagChange(IReadOnlyList<string> Add, IReadOnlyList<string> Remove)
{
    public static readonly TagChange None = new([], []);

    public bool IsEmpty => Add.Count == 0 && Remove.Count == 0;

    public IEnumerable<string> Every => Add.Concat(Remove);
}

public sealed record TagChangeRead(bool Ok, string Problem, TagChange Change)
{
    public static TagChangeRead Refused(string problem) => new(false, problem, TagChange.None);
}

public sealed record TagMerge(IReadOnlyList<string> Tags, IReadOnlyList<string> Added, IReadOnlyList<string> Removed)
{
    public static readonly TagMerge Unchanged = new([], [], []);

    public bool Changed => Added.Count > 0 || Removed.Count > 0;

    public string StoredValue => string.Join("; ", Tags);
}

public static class WorkItemTags
{
    public const string RefName = "System.Tags";
    public const string AddFileName = "tags-add.txt";
    public const string RemoveFileName = "tags-remove.txt";

    public static readonly IReadOnlyList<string> MisnamedFileNames = ["tags.txt", "tags.md", "tags.html", "tags-add.md", "tags-add.html", "tags-remove.md", "tags-remove.html"];

    private static readonly char[] Separators = [';', '\n', '\r'];

    public static IReadOnlyList<string> Parse(string? raw) =>
        (raw ?? string.Empty)
            .Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    public static TagChangeRead ParseChange(string? toAdd, string? toRemove)
    {
        var problems = new List<string>();
        var add = Parse(toAdd);
        var remove = Parse(toRemove);

        if (toAdd is not null && add.Count == 0)
            problems.Add($"{AddFileName} names no tags.");
        if (toRemove is not null && remove.Count == 0)
            problems.Add($"{RemoveFileName} names no tags.");

        var both = add.Intersect(remove, StringComparer.OrdinalIgnoreCase).ToList();
        if (both.Count > 0)
            problems.Add($"{AddFileName} and {RemoveFileName} both name: {string.Join(", ", both)}.");

        return problems.Count > 0
            ? TagChangeRead.Refused(string.Join(Environment.NewLine, problems))
            : new TagChangeRead(true, string.Empty, new TagChange(add, remove));
    }

    public static async Task<TagChangeRead> ReadChangeAsync(string dir)
    {
        var misnamed = MisnamedFileNames.Where(name => File.Exists(Path.Combine(dir, name))).ToList();
        if (misnamed.Count > 0)
        {
            return TagChangeRead.Refused(string.Join(Environment.NewLine, misnamed.Select(name =>
                $"{name} is not read. Put tags to add in {AddFileName} and tags to remove in {RemoveFileName}.")));
        }

        var addPath = Path.Combine(dir, AddFileName);
        var removePath = Path.Combine(dir, RemoveFileName);

        var toAdd = File.Exists(addPath) ? await File.ReadAllTextAsync(addPath) : null;
        var toRemove = File.Exists(removePath) ? await File.ReadAllTextAsync(removePath) : null;

        return ParseChange(toAdd, toRemove);
    }

    public static IReadOnlyList<string> FilesHolding(TagChange change, Func<string, bool> holds) =>
    [
        .. change.Add.Any(holds) ? [AddFileName] : Array.Empty<string>(),
        .. change.Remove.Any(holds) ? [RemoveFileName] : Array.Empty<string>(),
    ];

    public static TagMerge Merge(string? current, TagChange change)
    {
        var existing = Parse(current);
        var removed = existing.Where(tag => change.Remove.Contains(tag, StringComparer.OrdinalIgnoreCase)).ToList();
        var kept = existing.Except(removed, StringComparer.OrdinalIgnoreCase).ToList();
        var added = change.Add.Where(tag => !kept.Contains(tag, StringComparer.OrdinalIgnoreCase)).ToList();

        return new TagMerge([.. kept, .. added], added, removed);
    }

    public static IReadOnlyList<string> Report(TagChange change, TagMerge merge) =>
    [
        .. merge.Added.Select(tag => $"tag added: {tag}"),
        .. merge.Removed.Select(tag => $"tag removed: {tag}"),
        .. change.Add
            .Where(tag => !merge.Added.Contains(tag, StringComparer.OrdinalIgnoreCase))
            .Select(tag => $"tag already there: {tag}"),
        .. change.Remove
            .Where(tag => !merge.Removed.Contains(tag, StringComparer.OrdinalIgnoreCase))
            .Select(tag => $"tag not there to remove: {tag}"),
    ];
}
