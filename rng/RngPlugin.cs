using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Gavin.Sdk;

namespace Gavin.Plugins.Rng;

public enum TokenShape
{
    Hex,
    Uuid,
    Word
}

public sealed record RequestedTokens(bool IsValid, TokenShape Shape, int Length, int Count, string? UsageError)
{
    public static RequestedTokens Rejected(string usageError) => new(false, TokenShape.Hex, 0, 0, usageError);
}

public sealed class RngPlugin : IGavinPlugin
{
    public const int MinLength = 4;
    public const int MaxLength = 64;
    public const int DefaultLength = 8;
    public const int MinWords = 2;
    public const int MaxWords = 8;
    public const int DefaultWordCount = 3;
    public const int MinCount = 1;
    public const int MaxCount = 100;

    const string HexAlphabet = "0123456789abcdef";

    public string Command => "rng";

    public string Description => "Generate cryptographically random tokens, so an agent never has to invent one";

    public string HelpText => $"""
        Usage: gavin rng [--uuid | --words] [--length <n>] [--count <n>]

        Prints random tokens, one per line, from the operating system's
        cryptographic random source.

        Why this exists. A language model asked to "pick a random suffix"
        does not pick one: it produces whatever is likely, and several models
        asked at the same moment produce near-identical answers. Any filename,
        correlation id or temp path built that way can collide with another
        agent's on a shared machine, and a collision between two agents writing
        the same file is silent. Call this instead of inventing a value.

        Shapes:
          (default)   lowercase hex, {DefaultLength} characters
          --uuid      a version 4 UUID, lowercase with hyphens
          --words     a readable token of short words joined by hyphens, for
                      something a person has to say out loud or retype

        Options:
          --length <n>  how long a token is, and what it counts depends on the
                        shape: characters of hex, {MinLength} to {MaxLength}, default {DefaultLength}; or
                        words with --words, {MinWords} to {MaxWords}, default {DefaultWordCount}.
                        Refused with --uuid, whose length is fixed, rather than
                        accepted and ignored.
          --count <n>   how many tokens to print, {MinCount} to {MaxCount}, default {MinCount}.
                        Each is drawn independently.

        Examples:
          gavin rng                      3f9a2c71
          gavin rng --length 12          a71c3f9e04b2
          gavin rng --count 3            three tokens, one per line
          gavin rng --uuid               6f1d3a7e-...-...
          gavin rng --words --length 3   copper-ladder-quiet

        Uniqueness. Tokens are drawn from a cryptographic source, so at the
        default length a collision is remote but not impossible. Where a value
        must be unique rather than merely unguessable, use --uuid.

        Exit codes:
          0  tokens printed
          2  usage error, nothing printed
        """;

    public Task<int> RunAsync(string[] args)
    {
        var request = Parse(args);

        if (!request.IsValid)
        {
            Console.Error.WriteLine(request.UsageError);
            Console.Error.WriteLine("Usage: gavin rng [--uuid | --words] [--length <n>] [--count <n>]");
            return Task.FromResult(2);
        }

        for (var drawn = 0; drawn < request.Count; drawn++)
            Console.WriteLine(Generate(request.Shape, request.Length));

        return Task.FromResult(0);
    }

    public static RequestedTokens Parse(string[] args)
    {
        var shape = TokenShape.Hex;
        var shapeNamed = false;
        int? length = null;
        var count = MinCount;

        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--uuid":
                    if (shapeNamed)
                        return RequestedTokens.Rejected("rng: give at most one of --uuid and --words.");
                    shape = TokenShape.Uuid;
                    shapeNamed = true;
                    break;

                case "--words":
                    if (shapeNamed)
                        return RequestedTokens.Rejected("rng: give at most one of --uuid and --words.");
                    shape = TokenShape.Word;
                    shapeNamed = true;
                    break;

                case "--length":
                    if (!TryTakeNumber(args, ref index, out var requestedLength))
                        return RequestedTokens.Rejected("rng: --length needs a whole number.");
                    length = requestedLength;
                    break;

                case "--count":
                    if (!TryTakeNumber(args, ref index, out var requestedCount))
                        return RequestedTokens.Rejected("rng: --count needs a whole number.");
                    if (requestedCount < MinCount || requestedCount > MaxCount)
                        return RequestedTokens.Rejected($"rng: --count must be from {MinCount} to {MaxCount}.");
                    count = requestedCount;
                    break;

                default:
                    return RequestedTokens.Rejected($"rng: '{args[index]}' is not an option this command takes.");
            }
        }

        if (shape == TokenShape.Uuid && length.HasValue)
            return RequestedTokens.Rejected("rng: --uuid has a fixed length, so --length cannot be given with it.");

        var minimum = shape == TokenShape.Word ? MinWords : MinLength;
        var maximum = shape == TokenShape.Word ? MaxWords : MaxLength;
        var unit = shape == TokenShape.Word ? "words" : "characters";

        if (length is { } requested && (requested < minimum || requested > maximum))
            return RequestedTokens.Rejected($"rng: --length must be from {minimum} to {maximum} {unit}.");

        var effectiveLength = length ?? (shape == TokenShape.Word ? DefaultWordCount : DefaultLength);

        return new RequestedTokens(true, shape, effectiveLength, count, null);
    }

    public static string Generate(TokenShape shape, int length) => shape switch
    {
        TokenShape.Uuid => Guid.NewGuid().ToString("d"),
        TokenShape.Word => JoinWords(length),
        _ => Hex(length)
    };

    static string Hex(int length)
    {
        var characters = new char[length];

        for (var index = 0; index < length; index++)
            characters[index] = HexAlphabet[RandomNumberGenerator.GetInt32(HexAlphabet.Length)];

        return new string(characters);
    }

    static string JoinWords(int wordCount)
    {
        var token = new StringBuilder();

        for (var index = 0; index < wordCount; index++)
        {
            if (index > 0)
                token.Append('-');

            token.Append(Words[RandomNumberGenerator.GetInt32(Words.Length)]);
        }

        return token.ToString();
    }

    static bool TryTakeNumber(string[] args, ref int index, out int value)
    {
        value = 0;

        if (index + 1 >= args.Length)
            return false;

        index++;
        return int.TryParse(args[index], NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    static readonly string[] Words =
    [
        "amber", "anchor", "arrow", "aspen", "badger", "basin", "beacon", "birch",
        "bramble", "brass", "bridge", "bronze", "canyon", "cedar", "chalk", "cinder",
        "clover", "cobalt", "copper", "coral", "cove", "crane", "crest", "dapple",
        "delta", "drift", "ember", "falcon", "fathom", "fern", "flint", "forge",
        "gable", "garnet", "granite", "harbour", "hazel", "heather", "hollow", "ivory",
        "juniper", "kettle", "ladder", "lantern", "larch", "ledge", "linen", "marble",
        "meadow", "mellow", "mortar", "nettle", "nimbus", "oaken", "ochre", "orchard",
        "otter", "pebble", "pewter", "pillar", "plover", "quarry", "quiet", "quiver",
        "ramble", "raven", "ridge", "rowan", "rustic", "saffron", "sable", "sandy",
        "seagull", "shale", "sienna", "silver", "slate", "sorrel", "spruce", "stable",
        "summit", "tandem", "teal", "thistle", "timber", "tinder", "topaz", "trellis",
        "tundra", "umber", "valley", "velvet", "vessel", "walnut", "warden", "willow",
        "window", "winter", "yarrow", "zenith"
    ];
}
