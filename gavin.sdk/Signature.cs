namespace Gavin.Sdk;

/// Every comment these plugins post is a message to a human on Gavin's behalf, so it is signed.
/// The plugin owns this rather than the caller, because a signature the agent has to remember is
/// one it can forget.
public static class Signature
{
    private const string Lead = "Gavin, via ";

    public static string LineFor(ModelName model) => $"- {Lead}{model.Value}";

    public static SignedBody Apply(string body, ModelName model)
    {
        var existing = ExistingSignatureModel(body);

        if (existing is null)
            return new SignedBody($"{body.TrimEnd()}\n\n{LineFor(model)}\n", []);

        if (existing.Equals(model.Value, StringComparison.OrdinalIgnoreCase))
            return new SignedBody(body, []);

        return new SignedBody(
            body,
            [$"Warning: the body is already signed \"- {Lead}{existing}\", not {ModelName.ArgumentPrefix}{model.Value}; it is posted as written."]);
    }

    public static bool IsSignatureLine(string line) => ModelOf(line) is not null;

    private static string? ExistingSignatureModel(string body)
    {
        var lines = body.Replace("\r\n", "\n").Split('\n');

        for (var i = lines.Length - 1; i >= 0; i--)
        {
            if (lines[i].Trim().Length == 0)
                continue;

            return ModelOf(lines[i]);
        }

        return null;
    }

    private static string? ModelOf(string line)
    {
        var text = line.Trim().TrimStart('-').Trim();

        if (!text.StartsWith(Lead, StringComparison.OrdinalIgnoreCase))
            return null;

        var model = text[Lead.Length..].Trim();
        return model.Length == 0 ? null : model;
    }
}

public sealed record SignedBody(string Text, IReadOnlyList<string> Warnings);
