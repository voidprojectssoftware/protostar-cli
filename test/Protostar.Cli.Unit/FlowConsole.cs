using System.Runtime.CompilerServices;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Protostar.Cli.Unit;

/// <summary>The global <see cref="AnsiConsole.Console"/> for this test run: the console a test captured, on that test's flow only.</summary>
/// <remarks>
/// Presenters write through the static <see cref="AnsiConsole"/>, so a test reads what one printed by putting its own
/// console there. Swapping the global itself let tests running in parallel write into each other's console, and change
/// each other's <c>Profile.Width</c> mid-render, which wrapped a line one of them asserted on (#282). Installed once, before
/// any test runs, this delegates to the console <see cref="Capture"/> set on the calling flow, or to the console that was
/// global before, so a test that captures nothing writes where it always did.
/// </remarks>
internal sealed class FlowConsole : IAnsiConsole
{
    private static readonly AsyncLocal<IAnsiConsole?> Captured = new();
    private readonly IAnsiConsole _fallback;

    private FlowConsole(IAnsiConsole fallback) => _fallback = fallback;

    [ModuleInitializer]
    internal static void Install() => AnsiConsole.Console = new FlowConsole(AnsiConsole.Console);

    /// <summary>Makes <paramref name="console"/> what <see cref="AnsiConsole"/> writes to on this flow, until the result is disposed.</summary>
    public static IDisposable Capture(IAnsiConsole console)
    {
        var previous = Captured.Value;
        Captured.Value = console;
        return new Restore(previous);
    }

    private static IAnsiConsole Target(FlowConsole self) => Captured.Value ?? self._fallback;

    public Profile Profile => Target(this).Profile;

    public IAnsiConsoleCursor Cursor => Target(this).Cursor;

    public IAnsiConsoleInput Input => Target(this).Input;

    public IExclusivityMode ExclusivityMode => Target(this).ExclusivityMode;

    public RenderPipeline Pipeline => Target(this).Pipeline;

    public void Clear(bool home) => Target(this).Clear(home);

    public void Write(IRenderable renderable) => Target(this).Write(renderable);

    public void WriteAnsi(Action<AnsiWriter> action) => Target(this).WriteAnsi(action);

    private sealed class Restore(IAnsiConsole? previous) : IDisposable
    {
        public void Dispose() => Captured.Value = previous;
    }
}
