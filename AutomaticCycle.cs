using System.Diagnostics;

namespace CoreLink.PlcSimulator;

internal static class AutomaticCycle
{
    private const int OnlineSeconds = 10;
    private const int OfflineSeconds = 10;
    private const int RecoverySeconds = 10;
    private const int HangSeconds = 10;

    /// <summary>
    /// Автоматический цикл отказоустойчивости: ONLINE -> OFFLINE ->
    /// RECOVERY -> HANG FC03/FC04 с открытым TCP -> RECOVERY.
    /// Повторяется до завершения приложения.
    /// </summary>
    internal static async Task RunAsync(
        PlcServer server,
        CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                server.SetHang(false);
                server.Start();
                SimulatorConsole.Log("AUTO PHASE: ONLINE");
                await RunStateIntervalAsync(
                    server, OnlineSeconds, true, token);

                token.ThrowIfCancellationRequested();
                await server.StopAsync();
                SimulatorConsole.Log("AUTO PHASE: OFFLINE");
                await RunStateIntervalAsync(
                    server, OfflineSeconds, false, token);

                token.ThrowIfCancellationRequested();
                server.Start();
                SimulatorConsole.Log("AUTO PHASE: RECOVERY AFTER OFFLINE");
                await RunStateIntervalAsync(
                    server, RecoverySeconds, true, token);

                token.ThrowIfCancellationRequested();
                server.SetHang(true);
                SimulatorConsole.Log("AUTO PHASE: HANG FC03/FC04 (TCP CONNECTED)");
                await RunStateIntervalAsync(
                    server, HangSeconds, true, token);

                token.ThrowIfCancellationRequested();
                server.SetHang(false);
                SimulatorConsole.Log("AUTO PHASE: RECOVERY AFTER HANG");
                await RunStateIntervalAsync(
                    server, RecoverySeconds, true, token);
            }
        }
        catch (OperationCanceledException)
            when (token.IsCancellationRequested)
        {
            // Штатное завершение.
        }
        finally
        {
            // Не оставлять HANG активным при повторном запуске.
            server.SetHang(false);
        }
    }

    /// <summary>
    /// Показывает текущее состояние PLC и значения.
    /// </summary>
    private static async Task RunStateIntervalAsync(
        PlcServer server,
        int seconds,
        bool online,
        CancellationToken token)
    {
        var stopwatch = Stopwatch.StartNew();

        while (stopwatch.Elapsed.TotalSeconds < seconds)
        {
            token.ThrowIfCancellationRequested();

            int remaining = Math.Max(
                0,
                (int)Math.Ceiling(
                    seconds - stopwatch.Elapsed.TotalSeconds));

            string values = online
                ? server.GetLiveValues()
                : "NO DATA";

            SimulatorConsole.ShowStatus(
                online ? "ONLINE " : "OFFLINE",
                remaining,
                values);

            double nextSecond =
                Math.Floor(stopwatch.Elapsed.TotalSeconds) + 1;

            double delayMs = Math.Min(
                1000,
                Math.Max(
                    1,
                    (nextSecond - stopwatch.Elapsed.TotalSeconds)
                    * 1000));

            await Task.Delay(
                TimeSpan.FromMilliseconds(delayMs),
                token);
        }

        SimulatorConsole.ClearStatus();
    }
}
