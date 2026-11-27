namespace CoreLink.PlcSimulator;

internal static class SimulatorConsole
{
    private static readonly object ConsoleLock = new();

    internal static void ShowStatus(
        string state,
        int remaining,
        string values)
    {
        lock (ConsoleLock)
        {
            ClearStatusUnsafe();

            Console.Write(
                $"[{state}] Next: {remaining,2}s | {values}");
        }
    }

    private static void ClearStatusUnsafe()
    {
        Console.Write(
            "\r" + new string(' ', 160) + "\r");
    }

    internal static void ClearStatus()
    {
        lock (ConsoleLock)
        {
            ClearStatusUnsafe();
        }
    }

    internal static void Log(string message)
    {
        lock (ConsoleLock)
        {
            ClearStatusUnsafe();

            Console.WriteLine(
                $"[{DateTime.Now:HH:mm:ss.fff}] {message}");
        }
    }

    internal static void PrintLocked(Action print)
    {
        lock (ConsoleLock)
        {
            ClearStatusUnsafe();
            print();
        }
    }
}
