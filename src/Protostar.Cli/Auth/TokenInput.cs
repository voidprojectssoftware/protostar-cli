using Protostar.Cli.Infrastructure;

namespace Protostar.Cli.Auth;

/// <summary>Where <c>--token-stdin</c> reads the access token from: standard input when it is a pipe or a file, otherwise typed, hidden, on the terminal.</summary>
/// <remarks>
/// <c>setup</c> and <c>auth login</c> share it. With standard input the terminal itself, the token used to be echoed as it was
/// typed and then refused with "reads the access token from a pipe or a file" (council wave 6); now it is asked for, hidden.
/// Where nothing may be asked (<c>--no-input</c>, <c>CI</c>, <c>PROTOSTAR_TOKEN</c>) or standard output is not the terminal,
/// the option is still refused, since there is no one to type it.
/// </remarks>
internal static class TokenInput
{
    /// <summary>The prompt shown before the hidden token.</summary>
    public const string Prompt = "Paste your access token (hidden):";

    /// <summary>Whether a token can be had: from a pipe or a file, or typed on a terminal a person answers.</summary>
    public static bool Available => Terminal.InputRedirected || Terminal.CanType;

    /// <summary>Reads the token from standard input, or asks for it hidden on the terminal. Only after <see cref="Available"/>.</summary>
    public static async Task<string> ReadAsync(CancellationToken cancellation) => Terminal.InputRedirected
        // Console.In reads synchronously and ignores cancellation, so the read runs on the thread pool.
        ? await Task.Run(Console.In.ReadToEnd, CancellationToken.None).WaitAsync(cancellation)
        : Terminal.Secret(Prompt);
}
