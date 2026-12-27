using System.Runtime.CompilerServices;
using System.Text.Json;
using Orbit.Core;

internal static class DashboardOscTests
{
    public static void Run()
    {
        var target = OscDestination.Default;
        Check(JsonSerializer.Deserialize<OscDestination>(JsonSerializer.Serialize(target)) == target);
        var panel = new DashboardOsc();
        Check(panel.Update(null, true, false, 4, false, false));
        Check(panel.Encode() == "osc 1 0 0 - 0" && !panel.Accepts(1, 1));
        Check(!panel.Update(new("8.8.8.8", 9000), true, false, 0, false, false));
        Check(!panel.Update(new("127.0.0.1", 0), true, false, 0, false, false));
        Check(!panel.Update(new(null!, 1), true, false, 0, false, false));
        Check(!panel.Update(null, true, true, 3, false, false));

        Check(panel.Update(target, true, false, 0, false, false));
        Check(panel.Encode() == "osc 2 1 0 127.0.0.1 9000" && panel.Accepts(2, 1));
        Check(!panel.Accepts(1, 1) && !panel.Accepts(2, 0) && !panel.Accepts(2, 2));
        Check(panel.Update(target, false, false, 0, false, false));
        Check(panel.Encode() == "osc 3 4 0 127.0.0.1 9000" && !panel.Accepts(2, 1) && !panel.Accepts(3, 1));
        Check(panel.Update(target, true, false, 0, false, false));
        var other = new OscDestination("192.168.1.23", 9001);
        Check(panel.Update(other, true, false, 0, false, false));
        Check(!panel.Accepts(4, 1) && panel.Accepts(5, 1));
        Check(panel.Update(other, true, false, 0, false, true));
        Check(!panel.Accepts(6, 1) && panel.Encode() == "osc 6 4 0 192.168.1.23 9001");

        Check(panel.Update(other, true, true, 0, false, false));
        Check(panel.Encode() == "osc 7 2 0 192.168.1.23 9001" && panel.Accepts(7, 0) && !panel.Accepts(7, 1));
        Check(panel.Update(other, true, true, 3, false, true));
        Check(panel.Encode() == "osc 7 2 3 192.168.1.23 9001" && panel.Accepts(7, 0));
        Check(!panel.Update(other, true, true, 3, false, false));
        Check(panel.Update(other, true, true, 0b1010101, false, false));
        Check(panel.Encode() == "osc 7 2 21 192.168.1.23 9001" && panel.Accepts(7, 0));
        Check(panel.Update(other, true, false, 3, true, false));
        Check(panel.Encode() == "osc 8 3 0 192.168.1.23 9001" && !panel.Accepts(7, 0) && panel.Accepts(8, 1));
        panel.Reset();
        Check(!panel.Accepts(8, 1));
        Check(panel.Update(other, true, false, 0, true, false));
        Check(!panel.Accepts(8, 1) && panel.Accepts(9, 1));
    }

    private static void Check(bool ok, [CallerLineNumber] int line = 0)
    {
        if (!ok) throw new InvalidOperationException($"Dashboard OSC check failed at line {line}.");
    }
}
