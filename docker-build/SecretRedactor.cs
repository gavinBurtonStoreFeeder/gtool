using System.Text;

namespace Gavin.Plugins.DockerBuild;

public sealed class SecretRedactor
{
    public const string Mask = "[redacted]";

    private readonly IReadOnlyList<string> _forms;

    public SecretRedactor(string userName, string token)
    {
        var forms = new HashSet<string>(StringComparer.Ordinal);

        foreach (var secret in new[] { userName, token })
        {
            if (secret.Length == 0)
                continue;

            forms.Add(secret);
            forms.Add(Uri.EscapeDataString(secret));
        }

        if (userName.Length > 0 && token.Length > 0)
            forms.Add(Convert.ToBase64String(Encoding.UTF8.GetBytes($"{userName}:{token}")));

        _forms = [.. forms.OrderByDescending(form => form.Length)];
    }

    public string Redact(string text)
    {
        foreach (var form in _forms)
            text = text.Replace(form, Mask, StringComparison.Ordinal);

        return text;
    }
}
