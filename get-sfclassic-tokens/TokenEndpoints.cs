namespace Gavin.Plugins.SfClassicTokens;

public abstract record EndpointChoice
{
    private EndpointChoice()
    {
    }

    public sealed record Chosen(string Url) : EndpointChoice;

    public sealed record Unknown(string Message) : EndpointChoice;
}

public sealed record TokenEndpoints(string ConfigPath, string DefaultEndpoint, IReadOnlyDictionary<string, string> Environments)
{
    public EndpointChoice Resolve(string? environment)
    {
        if (environment is null)
        {
            return string.IsNullOrEmpty(DefaultEndpoint)
                ? new EndpointChoice.Unknown($"No default {ConfigPath}:TokenEndpoint configured. Pass env=<name> or set one.")
                : new EndpointChoice.Chosen(DefaultEndpoint);
        }

        if (Environments.TryGetValue(environment, out var url) && !string.IsNullOrEmpty(url))
            return new EndpointChoice.Chosen(url);

        var known = Environments.Count == 0 ? "(none configured)" : string.Join(", ", Environments.Keys);
        return new EndpointChoice.Unknown($"No environment '{environment}'. Known: {known}");
    }

    public void Print(TextWriter output)
    {
        output.WriteLine();

        if (!string.IsNullOrEmpty(DefaultEndpoint))
            output.WriteLine($"Default endpoint: {DefaultEndpoint}");

        if (Environments.Count == 0)
            return;

        output.WriteLine("Environments:");

        foreach (var (key, url) in Environments)
            output.WriteLine($"  {key}: {url}");
    }
}
