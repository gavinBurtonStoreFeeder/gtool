using System.Text.Json;

namespace Gavin.Plugins.SfClassicTokens;

public abstract record TokenResult
{
    private TokenResult()
    {
    }

    public sealed record Issued(string Token) : TokenResult
    {
        public override string ToString() => nameof(Issued);
    }

    public sealed record Failed(string Message) : TokenResult;
}

public static class TokenEndpoint
{
    public static async Task<TokenResult> PostPasswordGrantAsync(HttpClient http, string endpoint, Dictionary<string, string> form)
    {
        HttpResponseMessage response;

        try
        {
            response = await http.PostAsync(endpoint, new FormUrlEncodedContent(form));
        }
        catch (Exception ex)
        {
            return new TokenResult.Failed($"FAIL: could not reach {endpoint} - {ex.Message}");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
                return new TokenResult.Failed($"FAIL: HTTP {(int)response.StatusCode} from {endpoint}{Environment.NewLine}{body}");

            JsonDocument document;

            try
            {
                document = JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                return new TokenResult.Failed($"FAIL: {endpoint} did not return JSON. First 200 chars:{Environment.NewLine}{(body.Length > 200 ? body[..200] : body)}");
            }

            using (document)
            {
                return document.RootElement.ValueKind == JsonValueKind.Object
                    && document.RootElement.TryGetProperty("access_token", out var token)
                    && token.GetString() is { Length: > 0 } value
                    ? new TokenResult.Issued(value)
                    : new TokenResult.Failed($"FAIL: response has no access_token{Environment.NewLine}{body}");
            }
        }
    }
}
