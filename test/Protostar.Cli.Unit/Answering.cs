using Spectre.Console;

namespace Protostar.Cli.Unit;

/// <summary>A console whose keyboard gives one key, then Enter, so a prompt can be answered in a test.</summary>
internal sealed class Answering : IAnsiConsole, IAnsiConsoleInput
{
    private readonly IAnsiConsole _inner;
    private readonly Queue<ConsoleKeyInfo> _keys;

    public Answering(IAnsiConsole inner, char key)
    {
        _inner = inner;
        _keys = new Queue<ConsoleKeyInfo>([new ConsoleKeyInfo(key, (ConsoleKey)char.ToUpperInvariant(key), false, false, false), new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)]);
    }

    public Profile Profile => _inner.Profile;
    public IAnsiConsoleCursor Cursor => _inner.Cursor;
    public IAnsiConsoleInput Input => this;
    public IExclusivityMode ExclusivityMode => _inner.ExclusivityMode;
    public Spectre.Console.Rendering.RenderPipeline Pipeline => _inner.Pipeline;
    public void Clear(bool home) => _inner.Clear(home);
    public void Write(Spectre.Console.Rendering.IRenderable renderable) => _inner.Write(renderable);
    public void WriteAnsi(Action<AnsiWriter> action) => _inner.WriteAnsi(action);
    public bool IsKeyAvailable() => _keys.Count > 0;
    public ConsoleKeyInfo? ReadKey(bool intercept) => _keys.Count > 0 ? _keys.Dequeue() : null;
    public Task<ConsoleKeyInfo?> ReadKeyAsync(bool intercept, CancellationToken cancellationToken) => Task.FromResult(ReadKey(intercept));
}
