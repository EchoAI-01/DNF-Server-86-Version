using Dfo.Server.Persistence.Database;

namespace Dfo.Server.Persistence.Tests.Database;

[Trait("Category", "Unit")]
public sealed class WriteScopeTests
{
    [Fact]
    public async Task Same_file_shares_its_permit_and_revision_while_other_files_progress()
    {
        string key = Guid.NewGuid().ToString();
        var first = SqliteWriteBuffer.WriteScope.SharedFor(key);
        var second = SqliteWriteBuffer.WriteScope.SharedFor(key);
        var separate = SqliteWriteBuffer.WriteScope.SharedFor(key + "-different");
        Assert.Same(first, second);
        Assert.NotSame(first, separate);
        Assert.True(await first.Writer!.WaitAsync(0));
        try
        {
            Assert.False(await second.Writer!.WaitAsync(0));
            Assert.True(await separate.Writer!.WaitAsync(0));
            separate.Writer.Release();
            first.Invalidate();
            Assert.Equal(1, second.Revision);
            Assert.Equal(0, separate.Revision);
        }
        finally { first.Writer.Release(); }

        Assert.True(await second.Writer!.WaitAsync(0));
        second.Writer.Release();
    }

    [Fact]
    public void Disabled_room_writes_have_no_permit_and_private_files_have_independent_versions()
    {
        var disabled = new SqliteWriteBuffer.WriteScope(false);
        Assert.Null(disabled.Writer);
        var one = new SqliteWriteBuffer.WriteScope(true);
        var two = new SqliteWriteBuffer.WriteScope(true);
        Assert.NotSame(one.Writer, two.Writer);
        one.Invalidate();
        Assert.Equal(0, two.Revision);
        Assert.Equal(0, disabled.Revision);
    }
}
