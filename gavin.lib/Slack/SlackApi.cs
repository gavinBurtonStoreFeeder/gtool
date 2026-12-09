using System.Text.Json;

namespace Gavin.Lib.Slack;

public sealed record SlackMessage(string Ts, string? ThreadTs, string? User, string Text);

public sealed record SlackLookup<T>(T? Value, string Error) where T : class
{
    public bool IsFound => Value is not null;

    public static SlackLookup<T> Found(T value) => new(value, "");

    public static SlackLookup<T> Failed(string error) => new(null, error);
}

public sealed record SlackWritten(string Channel, string Ts);

public sealed record SlackUser(string Id, string Handle, string RealName, bool IsDeleted, bool IsBot)
{
    public string Described => $"{RealName} (@{Handle}, {Id})";
}

public sealed class SlackApi(IGetTokenRunner getToken)
{
    public const int ReadBackLimit = 200;

    public const int DirectMessagePageSize = 1000;

    public const int DirectMessagePageLimit = 20;

    public const string PostMethod = "chat.postMessage";

    public const string UpdateMethod = "chat.update";

    public async Task<SlackLookup<SlackUser>> UserAsync(string grant, string userId)
    {
        var payload = await CallAsync(grant, "users.info", [new("user", userId)]);

        if (!payload.IsFound)
        {
            return SlackLookup<SlackUser>.Failed(payload.Error);
        }

        using var document = payload.Value!;

        if (!document.RootElement.TryGetProperty("user", out var user) || Text(user, "id") != userId)
        {
            return SlackLookup<SlackUser>.Failed($"users.info answered without user {userId}.");
        }

        var handle = Text(user, "name") ?? userId;
        var realName = Text(user, "real_name") is { Length: > 0 } real ? real : handle;

        return SlackLookup<SlackUser>.Found(new SlackUser(userId, handle, realName, Flag(user, "deleted"), Flag(user, "is_bot")));
    }

    public async Task<SlackLookup<string>> DirectMessageChannelAsync(string grant, string userId)
    {
        var cursor = "";

        for (var page = 0; page < DirectMessagePageLimit; page++)
        {
            List<KeyValuePair<string, string>> parameters =
            [
                new("types", "im"),
                new("exclude_archived", "true"),
                new("limit", DirectMessagePageSize.ToString()),
            ];

            if (cursor.Length > 0)
            {
                parameters.Add(new("cursor", cursor));
            }

            var payload = await CallAsync(grant, "conversations.list", parameters);

            if (!payload.IsFound)
            {
                return SlackLookup<string>.Failed(payload.Error);
            }

            using var document = payload.Value!;
            var root = document.RootElement;

            if (!root.TryGetProperty("channels", out var channels) || channels.ValueKind != JsonValueKind.Array)
            {
                return SlackLookup<string>.Failed("conversations.list answered without a channels list.");
            }

            foreach (var channel in channels.EnumerateArray())
            {
                if (Text(channel, "user") == userId && Text(channel, "id") is { Length: > 0 } id)
                {
                    return SlackLookup<string>.Found(id);
                }
            }

            cursor = root.TryGetProperty("response_metadata", out var metadata) && Text(metadata, "next_cursor") is { Length: > 0 } next
                ? next
                : "";

            if (cursor.Length == 0)
            {
                return SlackLookup<string>.Failed($"You have no direct message open with {userId}. Opening one needs conversations.open, which the get-token slack adapter does not allow, so start the conversation in Slack first.");
            }
        }

        return SlackLookup<string>.Failed($"Read {DirectMessagePageLimit} pages of direct messages without finding one with {userId}.");
    }

    public async Task<SlackLookup<string>> PermalinkAsync(string grant, string channel, string ts)
    {
        var payload = await CallAsync(grant, "chat.getPermalink", [new("channel", channel), new("message_ts", ts)]);

        if (!payload.IsFound)
        {
            return SlackLookup<string>.Failed(payload.Error);
        }

        using var document = payload.Value!;

        return Text(document.RootElement, "permalink") is { Length: > 0 } permalink
            ? SlackLookup<string>.Found(permalink)
            : SlackLookup<string>.Failed("chat.getPermalink answered without a permalink.");
    }

    public async Task<SlackLookup<string>> OwnUserIdAsync(string grant)
    {
        var payload = await CallAsync(grant, "auth.test", []);

        if (!payload.IsFound)
        {
            return SlackLookup<string>.Failed(payload.Error);
        }

        using var document = payload.Value!;

        return Text(document.RootElement, "user_id") is { Length: > 0 } id
            ? SlackLookup<string>.Found(id)
            : SlackLookup<string>.Failed("auth.test answered without a user_id.");
    }

    public async Task<SlackLookup<SlackMessage>> FindMessageAsync(string grant, string channel, string threadTs, string messageTs)
    {
        var payload = await CallAsync(grant, "conversations.replies",
        [
            new("channel", channel),
            new("ts", threadTs),
            new("oldest", messageTs),
            new("latest", messageTs),
            new("inclusive", "true"),
            new("limit", ReadBackLimit.ToString()),
        ]);

        if (!payload.IsFound)
        {
            return SlackLookup<SlackMessage>.Failed(payload.Error);
        }

        using var document = payload.Value!;

        if (!document.RootElement.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array)
        {
            return SlackLookup<SlackMessage>.Failed("conversations.replies answered without a messages list.");
        }

        foreach (var message in messages.EnumerateArray())
        {
            if (Text(message, "ts") == messageTs)
            {
                return SlackLookup<SlackMessage>.Found(new SlackMessage(messageTs, Text(message, "thread_ts"), Text(message, "user"), Text(message, "text") ?? ""));
            }
        }

        return SlackLookup<SlackMessage>.Failed($"No message {messageTs} in thread {threadTs} of {channel}.");
    }

    public async Task<SlackLookup<SlackWritten>> WriteAsync(string agentName, string reason, string method, IReadOnlyList<KeyValuePair<string, string>> fields)
    {
        var form = JsonSerializer.Serialize(fields.ToDictionary(pair => pair.Key, pair => pair.Value));
        var result = await getToken.WriteAsync(agentName, reason, method, form);

        if (!result.Succeeded)
        {
            return SlackLookup<SlackWritten>.Failed($"get-token write exited {result.ExitCode}{Explain(result.ExitCode)}: {Detail(result)}");
        }

        var payload = Parse(method, result.Stdout);

        if (!payload.IsFound)
        {
            return SlackLookup<SlackWritten>.Failed(payload.Error);
        }

        using var document = payload.Value!;
        var root = document.RootElement;

        return Text(root, "ts") is { Length: > 0 } ts && Text(root, "channel") is { Length: > 0 } channel
            ? SlackLookup<SlackWritten>.Found(new SlackWritten(channel, ts))
            : SlackLookup<SlackWritten>.Failed($"{method} answered ok without a channel and ts: {result.Stdout.Trim()}");
    }

    private async Task<SlackLookup<JsonDocument>> CallAsync(string grant, string method, IReadOnlyList<KeyValuePair<string, string>> parameters)
    {
        var result = await getToken.CallAsync(grant, method, parameters);

        if (!result.Succeeded)
        {
            return SlackLookup<JsonDocument>.Failed($"get-token call {method} exited {result.ExitCode}{Explain(result.ExitCode)}: {Detail(result)}");
        }

        return Parse(method, result.Stdout);
    }

    private static SlackLookup<JsonDocument> Parse(string method, string stdout)
    {
        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(stdout);
        }
        catch (JsonException parseError)
        {
            return SlackLookup<JsonDocument>.Failed($"{method} did not answer with JSON ({parseError.Message}): {stdout.Trim()}");
        }

        if (document.RootElement.ValueKind == JsonValueKind.Object
            && document.RootElement.TryGetProperty("ok", out var ok)
            && ok.ValueKind == JsonValueKind.True)
        {
            return SlackLookup<JsonDocument>.Found(document);
        }

        var error = Text(document.RootElement, "error") ?? "no error given";
        var needed = Text(document.RootElement, "needed");
        document.Dispose();

        return SlackLookup<JsonDocument>.Failed($"{method} failed: {error}" + (needed is null ? "." : $". Needs scope: {needed}."));
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool Flag(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string Detail(GetTokenResult result) =>
        (result.Stderr.Trim().Length > 0 ? result.Stderr : result.Stdout).Trim();

    private static string Explain(int exitCode) => exitCode switch
    {
        3 => " (denied, or the method or grant was refused)",
        4 => " (answered with a message instead)",
        5 => " (presence was not verified)",
        6 => " (no Slack token is stored)",
        _ => "",
    };
}
