using System.Text.RegularExpressions;

namespace Protostar.Cli.Configurations;

/// <summary>The registry's secret patterns, copied: recognises secrets by shape so a configuration value can be held back before it is sent.</summary>
/// <remarks>
/// <para>
/// The built-in set. A registry that lists <c>secret-patterns</c> serves its own (protostar-cli#224, registry ADR 0007), and a push
/// to it runs those first (<see cref="SecretMatcher"/>); these still run after, so nothing these hold back is ever sent. A registry
/// without the capability gets exactly what it always got.
/// </para>
/// <para>
/// A copy of the registry's <c>SecretRedactor</c> pattern list (registry ADR 0004), regex for regex and in the same order,
/// without its prefilters, which only make it faster on transcripts. The registry checks every configuration it receives
/// with its own copy and refuses what these miss, so a pattern added there and not here shows up as a refused push, never as
/// a stored secret. A unit test in each repo pins the list of <see cref="Types"/>; change both together.
/// </para>
/// <para>
/// Patterns run in order and each replaces what it matches with a marker, as the registry's do, so <see cref="Find"/>
/// names the same types the registry would.
/// </para>
/// </remarks>
internal static partial class SecretPatterns
{
    private static readonly (string Type, Regex Regex, string? Group)[] All =
    [
        ("private-key", PrivateKey(), null),
        ("jwt", Jwt(), null),
        ("bearer-token", BearerToken(), "secret"),
        ("url-password", UrlPassword(), "secret"),
        ("connection-string-password", ConnectionStringPassword(), "secret"),
        ("azure-storage-key", AzureStorageKey(), "secret"),
        ("azure-sas-signature", AzureSasSignature(), "secret"),
        ("azure-client-secret", AzureClientSecret(), null),
        ("aws-access-key", AwsAccessKey(), null),
        ("aws-secret-key", AwsSecretKey(), "secret"),
        ("protostar-token", ProtostarToken(), null),
        ("github-token", GitHubToken(), null),
        ("anthropic-key", AnthropicKey(), null),
        ("openai-key", OpenAiKey(), null),
        ("google-api-key", GoogleApiKey(), null),
        ("slack-token", SlackToken(), null),
        ("stripe-key", StripeKey(), null),
        ("secret", SecretAssignment(), "secret"),
    ];

    /// <summary>The pattern types, in the order they run; the same list as the registry's.</summary>
    public static IReadOnlyList<string> Types { get; } = All.Select(p => p.Type).ToList();

    /// <summary>The types of secret found in <paramref name="text"/>, each once; empty when it holds none.</summary>
    /// <remarks>Text a pattern cannot finish scanning in time counts as holding a secret of type <c>unscannable</c>, as the registry treats it.</remarks>
    public static IReadOnlyList<string> Find(string text) => Run(All, text);

    /// <summary>The types <paramref name="patterns"/> find in <paramref name="text"/>, run in order as the registry runs its own.</summary>
    /// <remarks>Each pattern replaces what it matches (or only its secret group) with its marker before the next runs.</remarks>
    internal static IReadOnlyList<string> Run(IEnumerable<(string Type, Regex Regex, string? Group)> patterns, string text)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        var found = new List<string>();
        try
        {
            foreach (var (type, regex, group) in patterns)
            {
                var marker = $"[redacted:{type}]";
                var replaced = group is null
                    ? regex.Replace(text, marker)
                    : regex.Replace(text, m => KeepAround(m, m.Groups[group], marker));
                if (!ReferenceEquals(replaced, text) && replaced != text)
                {
                    found.Add(type);
                    text = replaced;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return ["unscannable"];
        }

        return found;
    }

    private static string KeepAround(Match match, Group secret, string marker)
    {
        var start = secret.Index - match.Index;
        return string.Concat(match.Value.AsSpan(0, start), marker, match.Value.AsSpan(start + secret.Length));
    }

    private const int MatchTimeoutMilliseconds = 5_000;

    // Everything below is the registry's, unchanged: see SecretRedactor.cs there for why each pattern is as it is.

    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture;

    // Every pattern below runs in time linear in its input, so a pasted megabyte cannot hold a request's thread for
    // minutes (registry#80). Two habits keep it so. A pattern that can fail after scanning a run of characters starts
    // only where such a run starts (a lookbehind, not \b, since a dotted or dashed run has a \b at every dot), so no
    // two attempts scan the same run. And a loop that need not give characters back is atomic (?>...), or is followed
    // by something it cannot also match, so a failure never retries every shorter length.

    // A PEM private key block of any kind (RSA, EC, OPENSSH, ENCRYPTED, PKCS#8). A block cut off before its END line
    // (a truncated paste) is redacted through the end of its base64 body, including JSON-escaped "\n" separators. The
    // search for the END line stops at the next BEGIN, so many unterminated headers cost one pass, not one per header.
    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----(?:(?:(?!-----BEGIN )[\s\S])*?-----END [A-Z0-9 ]*PRIVATE KEY-----|(?:[A-Za-z0-9+/=\r\n]|\\[nr])*)", Options, MatchTimeoutMilliseconds)]
    private static partial Regex PrivateKey();

    // Three base64url segments, the first two JSON objects ("eyJ" is base64 for '{"').
    [GeneratedRegex(@"(?<![A-Za-z0-9_\-])eyJ[A-Za-z0-9_\-]{8,}\.eyJ[A-Za-z0-9_\-]{8,}\.[A-Za-z0-9_\-]{8,}", Options, MatchTimeoutMilliseconds)]
    private static partial Regex Jwt();

    // An opaque bearer token, as in an Authorization header: "Bearer " and then at least 16 token characters, one of
    // them a digit, so prose such as "Bearer authentication" is left. A JWT has already become a marker by now.
    [GeneratedRegex(@"(?i)\bBearer[ \t]+(?=(?>[A-Za-z_.~+/\-]*)[0-9])(?<secret>[A-Za-z0-9_.~+/\-]{16,}=*)", Options, MatchTimeoutMilliseconds)]
    private static partial Regex BearerToken();

    // scheme://user:password@host: only the password. The scheme is not matched: "://" alone says it is a URL.
    [GeneratedRegex(@"://[^\s/:@""']+:(?<secret>[^\s@/""']+)@", Options, MatchTimeoutMilliseconds)]
    private static partial Regex UrlPassword();

    // ADO.NET, ODBC and libpq keyword connection strings: Password=...; Pwd=... A semicolon before the keyword or after
    // the value is what makes it a connection string; a lone password=... is left to the assignment pattern. The value
    // runs to the semicolon that starts the next keyword, so a password holding a semicolon is replaced whole.
    [GeneratedRegex(@"(?i)(?:(?<=;\s*)(?:password|pwd)\s*=\s*(?!\[redacted:)" + ConnectionStringValue + @"|(?<![A-Za-z0-9_])(?:password|pwd)\s*=\s*(?!\[redacted:)" + ConnectionStringValue + @"(?=\s*;))", Options, MatchTimeoutMilliseconds)]
    private static partial Regex ConnectionStringPassword();

    private const string ConnectionStringValue = @"(?<secret>(?>[^;\s""']+(?:;(?!\s*[A-Za-z][A-Za-z0-9 _]*=)[^;\s""']+)*))";

    // Azure Storage connection strings: AccountKey=<base64>.
    [GeneratedRegex(@"(?i)\bAccountKey\s*=\s*(?<secret>[A-Za-z0-9+/]{20,}={0,2})", Options, MatchTimeoutMilliseconds)]
    private static partial Regex AzureStorageKey();

    // Azure SAS tokens: the sig= parameter of a signed URL or query.
    [GeneratedRegex(@"[?&]sig=(?<secret>[A-Za-z0-9%+/=]{16,})", Options, MatchTimeoutMilliseconds)]
    private static partial Regex AzureSasSignature();

    // Microsoft Entra ID (Azure AD) client secrets: three characters, a digit, "Q~", then 31 to 34 more.
    [GeneratedRegex(@"(?<![A-Za-z0-9_~.\-])[A-Za-z0-9_~.\-]{3}\dQ~[A-Za-z0-9_~.\-]{31,34}(?![A-Za-z0-9_~.\-])", Options, MatchTimeoutMilliseconds)]
    private static partial Regex AzureClientSecret();

    // AWS access key ids: a four-letter prefix naming the key kind, then 16 uppercase letters or digits.
    [GeneratedRegex(@"\b(?:AKIA|ASIA|ABIA|ACCA|AGPA|AIDA|AROA|ANPA|ANVA|AIPA)[A-Z0-9]{16}\b", Options, MatchTimeoutMilliseconds)]
    private static partial Regex AwsAccessKey();

    // AWS secret access keys have no prefix, only a length (40), so only one assigned to a name that says what it is.
    [GeneratedRegex(@"(?i)\baws_?secret(?:_?access)?_?key[""']?\s*[:=]\s*[""']?(?<secret>[A-Za-z0-9/+]{40})(?![A-Za-z0-9/+])", Options, MatchTimeoutMilliseconds)]
    private static partial Regex AwsSecretKey();

    // The registry's own access tokens (Identity's AccessTokenSecret). The prefix is distinctive enough to need no boundary
    // before it, so one after an escaped newline (\nprotostar_pat_...) is caught too, and so is one cut short.
    [GeneratedRegex(@"protostar_pat_[A-Za-z0-9]{16,}", Options, MatchTimeoutMilliseconds)]
    private static partial Regex ProtostarToken();

    // GitHub tokens: classic personal (ghp_), OAuth (gho_), user-to-server (ghu_), server-to-server (ghs_), refresh
    // (ghr_), and fine-grained personal tokens (github_pat_). A classic token's body is letters and digits only, so it
    // ends at an underscore that follows it (ghp_..._suffix), which \b would not see as an end.
    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:gh[pousr]_[A-Za-z0-9]{36,255}(?![A-Za-z0-9])|github_pat_[A-Za-z0-9_]{22,255}(?![A-Za-z0-9_]))", Options, MatchTimeoutMilliseconds)]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"\bsk-ant-[A-Za-z0-9_\-]{20,}", Options, MatchTimeoutMilliseconds)]
    private static partial Regex AnthropicKey();

    // OpenAI keys: sk-, sk-proj-, sk-svcacct-, sk-admin-. A digit is required so a long kebab-case name starting
    // "sk-" is not taken for a key.
    [GeneratedRegex(@"(?<![A-Za-z0-9_\-])sk-(?=(?>[A-Za-z_\-]*)[0-9])[A-Za-z0-9_\-]{20,}", Options, MatchTimeoutMilliseconds)]
    private static partial Regex OpenAiKey();

    // Google API keys (Maps, Gemini, Firebase and other GCP APIs).
    [GeneratedRegex(@"\bAIza[0-9A-Za-z_\-]{35}(?![0-9A-Za-z_\-])", Options, MatchTimeoutMilliseconds)]
    private static partial Regex GoogleApiKey();

    [GeneratedRegex(@"\bxox[abposr]-[A-Za-z0-9\-]{10,}", Options, MatchTimeoutMilliseconds)]
    private static partial Regex SlackToken();

    [GeneratedRegex(@"\b(?:sk|rk)_live_[A-Za-z0-9]{16,}", Options, MatchTimeoutMilliseconds)]
    private static partial Regex StripeKey();

    // The words a secret's name ends with. The assignment pattern and IsSecretName share them.
    private const string SecretNameWords = @"password|passwd|secret|token|api[_\-]?key|access[_\-]?key|private[_\-]?key";

    // Quotes may be escaped to any depth up to 15 backslashes (four levels of JSON in a string), as in a curl -d body
    // inside a Bash command: \"password\":\"...\". A quote may also be a \u0022 or \u0027 escape, as .NET's JSON
    // writer spells it, behind the same backslashes.
    private const string AnyQuote = @"(?:\\{0,15}[""']|\\{1,15}u00(?:22|27))";

    // A quoted value, replaced whole through its closing quote: the same quote character behind the same number of
    // backslashes as the opening one. Values under four characters, and a value that is already a marker (perhaps with
    // the line break a PEM key ends with), are left. A value with no closing quote runs to the end of the line.
    private const string QuotedValue =
        @"(?<esc>\\{0,15})(?<q>[""']|(?<=\\)u00(?:22|27))(?!\[redacted:[a-z-]+\](?:\s|\\[nrt])*\k<esc>\k<q>)(?<secret>(?>(?:(?!(?<!\\)\k<esc>\k<q>)[^\r\n]){4,}))";

    // An unquoted value, replaced through the end of the line, spaces and semicolons included, stopping at a quote, a
    // comma or an escape sequence. Its first word must be at least four characters. A later word holding a colon or an
    // equals sign is the next assignment (password=x token=y), not more of this value, so the value stops before it.
    private const string UnquotedValue =
        @"(?<secret>(?=[^\s""',\\]{4})(?>(?:[^\s""',\\]|\\(?![\\""'nrtu]))+(?:[ \t]+(?>(?:[^\s""',\\:=]|\\(?![\\""'nrtu]))+)(?![:=]))*))";

    // A value assigned to a name that says it is secret: password=..., "client_secret": "...", API_KEY: ..., and the
    // Kubernetes-style pair {"name": "DB_PASSWORD", "value": "..."}. After a colon an unquoted value's first word must
    // hold something other than letters, so prose like "the password: prompt" is left while "password: hunter2" is not.
    // The match starts at the word, not at the start of the name: a name's other characters are kept anyway, and
    // scanning back over them from every word boundary of a long dotted run is what made this pattern quadratic.
    [GeneratedRegex(
        @"(?i)(?:" + SecretNameWords + @")(?:" + AnyQuote + @")?\s*(?:[:=]\s*" + QuotedValue
            + @"|=\s*(?!\[redacted:)" + UnquotedValue
            + @"|:\s*(?=(?>[A-Za-z]*)[^A-Za-z\s""',;\\])(?!\[redacted:)" + UnquotedValue + @")"
        + @"|(?<![A-Za-z])(?:name|key)" + AnyQuote + @"\s*:\s*" + AnyQuote + @"[A-Za-z0-9_.\-]*(?:" + SecretNameWords + @")"
            + AnyQuote + @"\s*,\s*" + AnyQuote + @"value" + AnyQuote + @"\s*:\s*" + QuotedValue,
        Options, MatchTimeoutMilliseconds)]
    private static partial Regex SecretAssignment();

    [GeneratedRegex(@"(?i)(?:" + SecretNameWords + @")\z", Options, MatchTimeoutMilliseconds)]
    private static partial Regex SecretName();
}
