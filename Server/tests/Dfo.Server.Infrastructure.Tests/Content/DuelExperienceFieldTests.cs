using Dfo.Pvf.Tests.Support;
using Dfo.Server.Infrastructure.Content;

namespace Dfo.Server.Infrastructure.Tests.Content;

public sealed class DuelExperienceFieldTests
{
    [Theory]
    [InlineData(0, 1234, false, true)]
    [InlineData(0, 0, false, false)]
    [InlineData(0, -1, false, false)]
    [InlineData(0, 1234, true, false)]
    [InlineData(100, 1234, false, false)]
    public async Task Only_one_positive_grant_on_a_zero_mileage_action_is_readable(
        int mileage, int amount, bool duplicate, bool valid)
    {
        var builder = new PvfArchiveBuilder();
        builder.AddScript("stackable", "stackable.lst").Int(987654).Quoted("book.stk").End();
        var script = builder.AddScript("stackable", "book.stk")
            .Tag("[stackable type]").Quoted("[etc]").Int(1)
            .Tag("[minimum level]").Int(1)
            .Tag("[action type]").Quoted("[add mileage]").Int(mileage).Tag("[/action type]")
            .Tag("[add pvp exp]").Int(amount);
        if (duplicate) script.Tag("[add pvp exp]").Int(amount);
        script.End();
        var path = Path.Combine(Path.GetTempPath(), $"duel-book-{Guid.NewGuid():N}.pvf");
        try
        {
            File.WriteAllBytes(path, builder.Build());
            using var provider = new PvfArchiveProvider(new PvfContentOptions { ArchivePath = path });
            var definition = await new PvfStackableActionDefinitionSource(provider).GetAsync(987654, default);
            Assert.NotNull(definition);
            Assert.Equal(valid, definition.IsReadable);
            Assert.Equal(valid ? amount : 0, definition.PvpExperience);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
