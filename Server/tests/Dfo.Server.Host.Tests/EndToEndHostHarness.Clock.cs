
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Dfo.Server.Host.Tests;

internal sealed partial class EndToEndHostHarness
{
    internal string ReportedClockMode => Snapshot(output).Contains("Host clock mode=test", StringComparison.Ordinal) ? "test"
        : Snapshot(output).Contains("Host clock mode=real", StringComparison.Ordinal) ? "real"
        : throw new InvalidOperationException(Snapshot(output));

    internal async Task<DateTimeOffset> ClockUtcAsync(string instance, params string[] command)
    {
        var reply = await RunClockAsync(instance, command);
        Assert.True(reply.ExitCode == 0, reply.Error);
        using var result = JsonDocument.Parse(reply.Output);
        return result.RootElement.GetProperty("utcNow").GetDateTimeOffset();
    }

    internal async Task VerifyEquipmentUnlockAtScenarioTimeAsync(string instance)
    {
        using var registration = await http.PostAsJsonAsync(GateProbe.Register,
            new { loginId = "equipment-lock-player", password = "equipment lock fixture password" }, timeout.Token);
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        await WaitForRegisteredAccountAsync("equipment-lock-player");
        var before = await ClockUtcAsync(instance, "now");
        var (mId, ticket) = await LoginEquipmentLockPlayerAsync();
        using var game = await LoginGameAsync(new(GameHost, AdvertisedGamePort), mId, ticket);
        var stream = game.GetStream();
        await stream.WriteAsync(EncodeGameClientFrame(1, 5, [0, .. EncodeDStrings("LockTester"), 0], sequence: 1), timeout.Token);
        Assert.Equal(new byte[] { 1 }, (await ReadUntilAsync(stream, 1, 5)).Body);
        await SeedLockEquipmentAsync();
        await stream.WriteAsync(EncodeGameClientFrame(1, 4, [0, 0], sequence: 2), timeout.Token);
        Assert.Equal(new byte[] { 0, 0 }, (await ReadUntilAsync(stream, 0, 0x00FB)).Body);
        await stream.WriteAsync(EncodeGameClientFrame(1, 0x010B, [0, 20, 0], sequence: 3), timeout.Token);
        Assert.Equal(new byte[] { 1, 0, 20, 0 }, (await ReadUntilAsync(stream, 1, 0x010B)).Body);
        await stream.WriteAsync(EncodeGameClientFrame(1, 0x010C, [0, 20, 0], sequence: 4), timeout.Token);
        Assert.Equal(Convert.FromHexString("0100140080F40300"), (await ReadUntilAsync(stream, 1, 0x010C)).Body);

        const string secondLogin = "clock-ticket-player";
        const string password = "clock fixture second password";
        using var secondRegistration = await http.PostAsJsonAsync(GateProbe.Register,
            new { loginId = secondLogin, password }, timeout.Token);
        Assert.Equal(HttpStatusCode.Created, secondRegistration.StatusCode);
        await WaitForRegisteredAccountAsync(secondLogin);
        using var secondLoginResponse = await http.PostAsJsonAsync(GateProbe.Login,
            new { loginId = secondLogin, password }, timeout.Token);
        Assert.Equal(HttpStatusCode.OK, secondLoginResponse.StatusCode);
        using var pendingTicket = JsonDocument.Parse(await secondLoginResponse.Content.ReadAsStreamAsync(timeout.Token));

        await using var database = await OpenFixtureDatabaseAsync();
        await using var created = database.CreateCommand();
        created.CommandText = "SELECT created_at FROM characters WHERE name = 'LockTester'";
        Assert.Equal(before.ToUnixTimeSeconds(), await created.ExecuteScalarAsync(timeout.Token));
        await using var deadline = database.CreateCommand();
        deadline.CommandText = "SELECT equipment_unlock_at_utc_ticks FROM items WHERE item_uid = 9001";
        await WaitForFixtureValueAsync(deadline, before.AddDays(3).UtcTicks);

        const ushort unlocked = 0x00FC;
        Assert.Equal(before.AddDays(10), await ClockUtcAsync(instance, "advance", "10d"));
        Assert.Equal(new byte[] { 0, 20, 0 }, (await ReadUntilAsync(stream, 0, unlocked)).Body);

        // Outbound projection and durable SQLite visibility are separate boundaries.
        await WaitForFixtureValueAsync(deadline, DBNull.Value);

        var identity = pendingTicket.RootElement;
        using var connected = await LoginGameAsync(new(GameHost, AdvertisedGamePort),
            identity.GetProperty("mId").GetString()!, identity.GetProperty("ticket").GetString()!);
    }
}
