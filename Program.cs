using System.Net;

namespace CoreLink.PlcSimulator;

internal static class Program
{
    private const int Port = 1502;
    private const byte UnitId = 255;

    private static async Task Main(string[] args)
    {
        string mode = args.Length == 0
            ? "--cycle"
            : args[0].ToLowerInvariant();

        if (args.Length > 1 ||
            (mode != "--cycle" && mode != "--stable"))
        {
            Console.WriteLine(
                "Usage: CoreLink.PlcSimulator [--cycle|--stable]");

            return;
        }

        await using var server = new PlcServer(
            IPAddress.Loopback,
            Port,
            UnitId);

        using var cts = new CancellationTokenSource();

        SimulatorConsole.Log("CORELINK PLC SIMULATOR");
        SimulatorConsole.Log($"MODE: {mode}");
        SimulatorConsole.Log("Input values: random every 1 second; F = fixed test values");
        SimulatorConsole.Log("Supported: FC03 / FC04 / FC06 / FC16");
        SimulatorConsole.Log("M = map | V = verbose | H = hang FC03/FC04 | F = fixed/random | Q = quit");
        SimulatorConsole.Log("0..9 = Measurme | 0 = NONE | 1 = US | 2 = METRIC");
        SimulatorConsole.Log("Measurme initially 1 (US), changed only by keyboard");

        Task? autoTask = null;

        if (mode == "--cycle")
        {
            SimulatorConsole.Log("AUTO: 10s ONLINE / 10s OFFLINE / 10s RECOVERY / 10s HANG FC03/FC04 / 10s RECOVERY");

            autoTask = AutomaticCycle.RunAsync(
                server,
                cts.Token);
        }
        else
        {
            server.Start();
            SimulatorConsole.Log("STABLE: PLC continuously ONLINE");
        }

        try
        {
            while (!cts.IsCancellationRequested)
            {
                if (!Console.KeyAvailable)
                {
                    await Task.Delay(100, cts.Token);
                    continue;
                }


                ConsoleKey key = Console.ReadKey(true).Key;

                if (key is >= ConsoleKey.D0 and <= ConsoleKey.D9)
                {
                    server.SetMeasurme(
                        (ushort)(key - ConsoleKey.D0));
                }
                else if (key is >= ConsoleKey.NumPad0 and <= ConsoleKey.NumPad9)
                {
                    server.SetMeasurme(
                        (ushort)(key - ConsoleKey.NumPad0));
                }
                else
                {
                    switch (key)
                    {
                        case ConsoleKey.M:
                            server.PrintRegisterMap();
                            break;

                        case ConsoleKey.V:
                            server.ToggleVerbose();
                            break;

                        case ConsoleKey.H:
                            server.ToggleHang();
                            break;

                        case ConsoleKey.F:
                            server.ToggleFixedValues();
                            break;

                        case ConsoleKey.Q:
                            cts.Cancel();
                            break;
                    }
                }

            }
        }
        catch (OperationCanceledException)
            when (cts.IsCancellationRequested)
        {
            // Штатное завершение.
        }
        finally
        {
            cts.Cancel();

            if (autoTask is not null)
            {
                try
                {
                    await autoTask;
                }
                catch (OperationCanceledException)
                    when (cts.IsCancellationRequested)
                {
                    // Штатная остановка.
                }
            }

            await server.StopAsync();

            SimulatorConsole.ClearStatus();
            SimulatorConsole.Log("SIMULATOR STOPPED");
        }
    }
}
