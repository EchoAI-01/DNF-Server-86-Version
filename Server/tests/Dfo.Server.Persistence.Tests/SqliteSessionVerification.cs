using System.Runtime.CompilerServices;
using Dfo.Server.Persistence.Database;

namespace Dfo.Server.Persistence.Tests;

/// <summary>DFO_TEST_SQLITE_SESSION=1 runs every database in this test run on a shared writer session.</summary>
/// <remarks>
/// Each use case commits as it ends (no batching), so tests that read the file through a connection
/// of their own still see what a use case wrote. What runs differently is everything else: the
/// shared connection, savepoints per use case, the gate and the statement cache.
/// </remarks>
internal static class SqliteSessionVerification
{
    [ModuleInitializer]
    internal static void Enable()
    {
        if (Environment.GetEnvironmentVariable("DFO_TEST_SQLITE_SESSION") != "1") return;
        SqliteDatabase.DefaultSession = SqliteSessionOptions.Default with { MaxBatch = TimeSpan.Zero };
        SqliteSession.OnLost = static (_, _) => { };
    }
}
