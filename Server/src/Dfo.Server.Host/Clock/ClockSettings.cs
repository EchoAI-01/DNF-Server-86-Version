
using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Dfo.Server.Host.Clock;

internal sealed record ClockSettings(string? Instance, DateTimeOffset? InitialUtc, bool StartPaused)
{
    public static ClockSettings From(IConfiguration configuration)
    {
        var section = configuration.GetSection("Clock");
        if (section.Value is not null) throw new InvalidOperationException("Clock must be a configuration section.");
        foreach (var setting in section.GetChildren())
        {
            if (setting.GetChildren().Any()
                || !new[] { "Mode", "Instance", "InitialTime", "StartPaused" }.Contains(setting.Key, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Unknown clock setting: {setting.Path}.");
        }

        var mode = section["Mode"];
        if (mode is null || mode.Equals("real", StringComparison.OrdinalIgnoreCase))
        {
            if (new[] { "Instance", "InitialTime", "StartPaused" }.Any(key => section.GetSection(key).Exists()))
                throw new InvalidOperationException("Clock instance, initial time and pause options require Clock:Mode=test.");
            return new(null, null, false);
        }

        if (!mode.Equals("test", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Clock:Mode must be real or test.");

        var instance = section["Instance"];
        if (!IsValidInstance(instance))
            throw new InvalidOperationException("Clock:Instance must contain 1 to 48 ASCII letters, digits or hyphens.");

        DateTimeOffset? initial = null;
        if (section["InitialTime"] is { } text)
        {
            if (!TryParseInstant(text, out var parsed))
                throw new InvalidOperationException("Clock:InitialTime requires an ISO 8601 date and time with an explicit offset.");
            initial = parsed;
        }

        var startPaused = false;
        if (section["StartPaused"] is { } pause && !bool.TryParse(pause, out startPaused))
            throw new InvalidOperationException("Clock:StartPaused must be true or false.");

        return new(instance!.ToLowerInvariant(), initial, startPaused);
    }

    public static bool IsValidInstance(string? instance) => instance is { Length: >= 1 and <= 48 }
        && instance.All(static c => char.IsAsciiLetterOrDigit(c) || c == '-');

    public static string PipeName(string instance) => $"dfo-clock-{instance.ToLowerInvariant()}";

    public static bool TryParseInstant(string value, out DateTimeOffset utc)
    {
        var normalized = value.EndsWith('Z') ? value[..^1] + "+00:00" : value;
        return DateTimeOffset.TryParseExact(normalized,
            ["yyyy-MM-dd'T'HH:mm:sszzz", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"],
            CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out utc);
    }

    public static bool TryParseDuration(string value, out TimeSpan duration)
    {
        duration = default;
        var (suffixLength, ticks) = value switch
        {
            _ when value.EndsWith("ms", StringComparison.Ordinal) => (2, TimeSpan.TicksPerMillisecond),
            _ when value.EndsWith('s') => (1, TimeSpan.TicksPerSecond),
            _ when value.EndsWith('m') => (1, TimeSpan.TicksPerMinute),
            _ when value.EndsWith('h') => (1, TimeSpan.TicksPerHour),
            _ when value.EndsWith('d') => (1, TimeSpan.TicksPerDay),
            _ => (0, 0L),
        };
        if (suffixLength == 0 || !long.TryParse(value.AsSpan(0, value.Length - suffixLength),
                NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number > long.MaxValue / ticks)
            return false;
        duration = TimeSpan.FromTicks(number * ticks);
        return true;
    }
}
