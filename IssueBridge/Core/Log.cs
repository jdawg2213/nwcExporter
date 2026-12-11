namespace IssueBridge.Core;

/// <summary>
/// Progress messages. They go to the console, or to the job that's running when the window
/// interface started the work (the sink flows with async calls).
/// </summary>
public static class Log
{
    static readonly AsyncLocal<Action<string>?> Sink = new();

    public static void Info(string message)
    {
        if (Sink.Value is { } sink) sink(message);
        else Console.WriteLine(message);
    }

    public static IDisposable To(Action<string> sink)
    {
        var previous = Sink.Value;
        Sink.Value = sink;
        return new Restore(() => Sink.Value = previous);
    }

    sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }
}
