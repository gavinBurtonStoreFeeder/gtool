namespace Gavin.Sdk;

public sealed record ModelName
{
    public const int MaxLength = 20;

    public const string ArgumentPrefix = "model=";

    public const string AllowedCharacters = "letters, digits, '.', '-', '_', '/', ':' and spaces";

    public string Value { get; }

    private ModelName(string value) => Value = value;

    public static ModelNameParse Parse(string? raw)
    {
        var trimmed = raw?.Trim() ?? "";

        if (trimmed.Length == 0)
            return ModelNameParse.Refused(
                $"{ArgumentPrefix} is required: pass the name of the model you are running as, for example "
                + $"{ArgumentPrefix}claude-opus-5-5, which signs the post as \"- Gavin, via claude-opus-5-5\".");

        if (trimmed.Length > MaxLength)
            return ModelNameParse.Refused(
                $"{ArgumentPrefix}\"{trimmed}\" is {trimmed.Length} characters; a model name is at most {MaxLength}.");

        var bad = trimmed.Where(c => !IsAllowed(c)).Distinct().ToArray();
        if (bad.Length > 0)
            return ModelNameParse.Refused(
                $"{ArgumentPrefix}\"{trimmed}\" holds {string.Join(", ", bad.Select(Describe))}; "
                + $"a model name may use only {AllowedCharacters}.");

        return ModelNameParse.Accepted(new ModelName(trimmed));
    }

    public static ModelNameParse FromArgs(IEnumerable<string> args)
    {
        var raw = args.LastOrDefault(a => a.StartsWith(ArgumentPrefix, StringComparison.OrdinalIgnoreCase));
        return Parse(raw?[ArgumentPrefix.Length..]);
    }

    public override string ToString() => Value;

    private static bool IsAllowed(char c) =>
        char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '/' or ':' or ' ';

    private static string Describe(char c) =>
        EmDashGuard.Contains(c.ToString()) ? "an em dash" : $"'{c}' (U+{(int)c:X4})";
}

public sealed record ModelNameParse
{
    public bool IsValid { get; }

    public ModelName? Model { get; }

    public string Refusal { get; }

    private ModelNameParse(bool isValid, ModelName? model, string refusal)
    {
        IsValid = isValid;
        Model = model;
        Refusal = refusal;
    }

    public static ModelNameParse Accepted(ModelName model) => new(true, model, "");

    public static ModelNameParse Refused(string refusal) => new(false, null, refusal);
}
