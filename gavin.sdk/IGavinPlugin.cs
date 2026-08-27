namespace Gavin.Sdk;

public interface IGavinPlugin
{
    string Command { get; }
    string Description { get; }
    string HelpText { get; }
    Task<int> RunAsync(string[] args);
}
