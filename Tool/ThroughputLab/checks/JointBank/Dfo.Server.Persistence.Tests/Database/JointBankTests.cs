using Dfo.Server.Persistence.Database;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;
namespace Dfo.Server.Persistence.Tests.Database;

public sealed class JointBankTests
{
    [Fact]
    public void Handles_do_not_cross_files_and_stop_only_with_their_last_owner()
    {
        var root = Directory.CreateTempSubdirectory("checks-");
        try
        {
            var path = Path.Combine(root.FullName, "a.db");
            using var a = new SqliteDatabase(path,TestRequired.TransactionScope());
            using var b = new SqliteDatabase(path,TestRequired.TransactionScope());
            using var c = new SqliteDatabase(path+"2",TestRequired.TransactionScope());
            foreach(var db in new []{a,b,c}) { db.UsePreparedCommands(); db.UsePreparedCommands(); }
            var bank = Assert.IsType<StatementBank>(a.DrainBank);
            Assert.Same(bank,b.DrainBank);
            Assert.NotSame(bank,c.DrainBank);
            var one = bank.Take(false);
            one.Connection.Open();
            bank.Return(one,false,true);
            a.Dispose();
            a.Dispose();
            Assert.Same(one, b.DrainBank!.Take(false));
            b.Dispose();
            Assert.Throws<ObjectDisposedException>(()=>bank.Take(false));
            bank.Return(one,false,true);
            Assert.Equal(System.Data.ConnectionState.Closed, one.Connection.State);
        }
        finally
        {
            foreach (var db in new[]{"a.db","a.db2"})
            {
                using var c = new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=Path.Combine(root.FullName,db)}.ToString());
                SqliteConnection.ClearPool(c);
            }
            root.Delete(true);
        }
    }
}
