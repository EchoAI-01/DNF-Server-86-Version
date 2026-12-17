using System.Globalization;

// Reconstruct the complete offered schedule before consulting completed traffic.
// Keep arithmetic and PRNG calls in sync with the patched client.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var players = int.Parse(args[0]);
var seconds = int.Parse(args[1]);
var market = args[2] == "1";
var spread = args[3] == "1";
var tempo = int.Parse(args.Length == 5 ? args[4] : "100") / 100.0;
if (tempo is < 0.5 or > 3.0)
    throw new InvalidOperationException("Tempo must be between 50 and 300 percent.");

for (var i = 0; i < players; i++)
{
    int role = i % 20;
    // The party leader drives the member. Each trader drives one visiting buyer.
    if (role == 7 || (role >= 18 && market) || (role is 16 or 17 && !market))
        continue;

    var random = new Random(20261214 + i);
    string action = role switch
    {
        < 4 => "solo144",
        < 6 => "solo145",
        6 => "party144",
        8 or 9 => "tower",
        10 or 11 => "quests",
        16 or 17 when market => "market",
        _ => "walk"
    };
    double offset = (0.3 + role * .49 + (i / 20) * .52 / (players / 20)) / tempo;
    double interval = role switch
    {
        < 4 => 15,
        < 6 => 18,
        6 => 21,
        8 or 9 or 10 or 11 => 22,
        16 or 17 => 36,
        _ => 0
    };
    interval /= tempo;

    // Vary the starting offset without changing the number of planned starts.
    if (spread && interval > 0 && seconds > 8)
    {
        double bound = role switch
        {
            < 4 => 6.8,
            < 6 => 16.0,
            6 => 15.8,
            8 or 9 or 10 or 11 => 14.8,
            _ => 8.0
        };
        bound /= tempo;
        var count = Math.Ceiling((seconds - 8 - offset) / interval);
        var lo = Math.Max(.1, seconds - 8 - count * interval + .05);
        var hi = Math.Min(seconds - 8 - (count - 1) * interval - .05, bound);
        if (hi > lo)
            offset = lo + new Random(1551 + i * 123).NextDouble() * (hi - lo);
    }

    int j = 0;
    var planned = offset;
    while (planned < seconds - (interval > 0 ? 8 : .15))
    {
        Console.WriteLine($"{i} {j} {action} {planned:R}");
        j++;
        if (interval > 0)
        {
            planned = offset + j * interval;
            if (role is >= 8 and <= 11 && j >= 6)
                break;
        }
        else
        {
            planned += (random.Next(300, 801) / 1000d + (j % 12 == 0 ? random.Next(2, 6) : 0)) / tempo;
        }
    }
}
