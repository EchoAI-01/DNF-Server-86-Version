using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>
/// Loaded through DOTNET_STARTUP_HOOKS into a lab server: counts every first-chance exception by
/// type, message and call stack, and rewrites the tally every 5 seconds and at exit. An exception
/// rethrown up an async chain is counted again at each level, as the runtime's own counter does.
/// Exceptions after SIGTERM or SIGINT carry a "[stop] " prefix: cancellation while stopping is expected.
/// </summary>
internal static class StartupHook
{
    private const int TopSystemFrames = 2;
    private const int MaxFrames = 12;
    private static readonly ConcurrentDictionary<string, long> Counts = new();
    private static readonly List<PosixSignalRegistration> Signals = [];
    private static volatile bool stopping;
    [ThreadStatic] private static bool inside;

    public static void Initialize()
    {
        var path = Environment.GetEnvironmentVariable("EXC_CENSUS_OUT") ?? "exception-census.txt";
        foreach (var signal in new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT })
        {
            try { Signals.Add(PosixSignalRegistration.Create(signal, _ => stopping = true)); }
            catch (PlatformNotSupportedException) { }
        }
        AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
        {
            if (inside) return;
            inside = true;
            try
            {
                var message = e.Exception.Message;
                if (message.Length > 140) message = message[..140];
                var key = new StringBuilder(stopping ? "[stop] " : "").Append(e.Exception.GetType().FullName).Append(" | ").Append(message).Append('\n');
                foreach (var frame in Frames(new StackTrace(1, false)))
                    key.Append("    ").Append(frame).Append('\n');
                Counts.AddOrUpdate(key.ToString(), 1, (_, value) => value + 1);
            }
            catch
            {
                // A census that throws would count itself.
            }
            finally { inside = false; }
        };
        new Thread(() => { while (true) { Thread.Sleep(5000); Dump(path); } }) { IsBackground = true, Name = "exception-census" }.Start();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Dump(path);
    }

    /// <summary>
    /// The throw site plus the application frames above it. A stack with no application frame
    /// (framework internals) keeps its framework frames instead, so it stays identifiable.
    /// </summary>
    private static List<string> Frames(StackTrace trace)
    {
        var all = new List<(string Text, bool System)>();
        foreach (var frame in trace.GetFrames())
        {
            var method = frame.GetMethod();
            var type = method?.DeclaringType?.FullName;
            if (method is null || type is null || type == nameof(StartupHook)) continue;
            all.Add(($"{type}::{method.Name}", type.StartsWith("System.") || type.StartsWith("Microsoft.")));
        }
        if (all.All(frame => frame.System))
            return all.Take(MaxFrames).Select(frame => frame.Text).ToList();
        var kept = all.Take(TopSystemFrames).Where(frame => frame.System).Select(frame => frame.Text).ToList();
        kept.AddRange(all.Where(frame => !frame.System).Take(MaxFrames - kept.Count).Select(frame => frame.Text));
        return kept;
    }

    private static void Dump(string path)
    {
        try
        {
            var text = new StringBuilder();
            foreach (var (key, count) in Counts.OrderByDescending(pair => pair.Value))
                text.Append(count).Append('\t').Append(key);
            File.WriteAllText(path + ".tmp", text.ToString());
            File.Move(path + ".tmp", path, true);
        }
        catch (IOException)
        {
            // The next tick or the exit dump writes it again.
        }
    }
}
