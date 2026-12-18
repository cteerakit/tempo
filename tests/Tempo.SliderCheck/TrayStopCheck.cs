using System.Reflection;

internal static partial class Program
{
    /// <summary>Checks that the tray listener stops cleanly and can be started again, as when its last widget is removed.</summary>
    private static int CheckTrayStop(object services)
    {
        var tray = services.GetType().GetProperty("TrayIcons")!.GetValue(services)!;
        object? Call(string name) => tray.GetType().GetMethod(name)!.Invoke(tray, null);
        object? Icons() => tray.GetType().GetProperty("AppIcons")!.GetValue(tray);
        object? previous = null;
        for (var run = 1; run <= 2; run++)
        {
            var area = Call("GetArea");
            Pump();
            if (Icons() is null || ReferenceEquals(area, previous))
                throw new Exception($"The tray listener did not start (run {run}).");
            Call("Release");
            if (Icons() is not null)
                throw new Exception($"The tray listener did not stop (run {run}).");
            previous = area;
        }
        // The SDK this check runs on has Windows Forms, but published builds don't, so needing it fails only there.
        if (AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "System.Windows.Forms"))
            throw new Exception("The tray listener loaded Windows Forms, which published builds do not include.");
        Console.WriteLine("PASS: tray listener stops without errors and starts again.");
        return 0;
    }
}
