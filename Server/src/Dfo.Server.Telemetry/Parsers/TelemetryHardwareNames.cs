namespace Dfo.Server.Telemetry.Parsers;

internal static class TelemetryHardwareNames
{
    public static string VendorBucket(uint bucket) => bucket switch
    {
        0 => "Intel",
        1 => "AMD",
        2 => "other",
        _ => $"unknown({bucket})",
    };

    public static string ClockBucket(uint bucket) => bucket switch
    {
        0 => "<=1050MHz",
        1 => "<=1650MHz",
        2 => "<=2450MHz",
        3 => ">2450MHz",
        _ => $"unknown({bucket})",
    };

    public static string MemoryBucketFloor(uint bucket) => bucket switch
    {
        0 => "<=136MB",
        1 => "<=200MB",
        2 => "<=264MB",
        3 => "<=392MB",
        4 => "<=520MB",
        5 => "<=1032MB",
        6 => "<=2056MB",
        7 => ">2056MB",
        _ => "unknown",
    };

    public static string Bitness(byte bitness) => bitness switch
    {
        0 => "unknown",
        1 => "32",
        2 => "64",
        _ => $"unknown({bitness})",
    };

    public static string OperatingSystemName(uint kind) => kind switch
    {
        1 => "Windows98",
        3 => "WindowsME",
        4 => "Windows95/NT4",
        6 => "Windows2000",
        7 => "WindowsXP",
        9 => "WindowsVista",
        0xA => "Windows7SP1",
        0xC => "Windows8",
        0xD => "Windows8.1",
        0xE => "Windows10/11",
        _ => $"unknown({kind})",
    };

    public static string DirectXVersion(uint version) =>
        $"{version >> 16}.{(version >> 8) & 0xFF}.{version & 0xFF}";
}
