using System.Diagnostics;
using System.Runtime.ExceptionServices;
using SE2Core;

namespace SE2CustomGroups.Game;

/// <summary>
/// Logs steps of ours that take long enough to be felt as a hitch, with any exceptions the game swallowed
/// meanwhile. Usage: <c>using var slow = Slow.Watch("...");</c>, optionally <c>slow.Mark("...")</c> after each part.
/// </summary>
internal sealed class Slow : IDisposable
{
    private const double LimitMs = 10;
    private readonly string _what;
    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly List<string> _parts = new();
    private long _last;
    private int _exceptions;
    private string? _first;

    private Slow(string what)
    {
        _what = what;
        _last = _start;
        AppDomain.CurrentDomain.FirstChanceException += Thrown;
    }

    public static Slow Watch(string what) => new(what);

    public void Mark(string part)
    {
        _parts.Add($"{part} {Stopwatch.GetElapsedTime(_last).TotalMilliseconds:0.0}");
        _last = Stopwatch.GetTimestamp();
    }

    private void Thrown(object? sender, FirstChanceExceptionEventArgs e)
    {
        if (Environment.CurrentManagedThreadId != _thread)
            return;
        if (_exceptions++ == 0)
            _first = $"{e.Exception.GetType().Name}: {e.Exception.Message} {e.Exception.StackTrace}".ReplaceLineEndings(" | ");
    }

    public void Dispose()
    {
        AppDomain.CurrentDomain.FirstChanceException -= Thrown;
        double ms = Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
        if (ms < LimitMs)
            return;
        Log.Write($"Slow: {_what} took {ms:0.0} ms. {string.Join(", ", _parts)}" +
                  (_exceptions > 0 ? $" Swallowed exceptions: {_exceptions}, first: {_first}" : ""));
    }
}
