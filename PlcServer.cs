using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace CoreLink.PlcSimulator;

/// <summary>
/// Локальный Modbus TCP PLC Simulator.
///
/// Поддерживает:
/// FC03 Read Holding Registers;
/// FC04 Read Input Registers;
/// FC06 Write Single Holding Register;
/// FC16 Write Multiple Holding Registers;
/// случайные Word и Float32;
/// отключение TCP;
/// зависание FC03/FC04 при открытом TCP;
/// физическую карту регистров;
/// ручной выбор Measurme (UA/EU/invalid).
/// </summary>
internal sealed class PlcServer : IAsyncDisposable
{
    private readonly IPAddress _address;
    private readonly int _port;
    private readonly byte _unitId;

    private readonly PlcRegisters _registers = new();
    private readonly ModbusProtocol _protocol;

    private readonly ConcurrentDictionary<int, TcpClient>
        _clients = new();

    private readonly ConcurrentDictionary<int, Task>
        _handlers = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private Task? _generatorTask;

    private int _nextClientId;

    public PlcServer(
        IPAddress address,
        int port,
        byte unitId)
    {
        _address = address;
        _port = port;
        _unitId = unitId;
        _protocol = new ModbusProtocol(unitId, _registers);
    }

    /// <summary>
    /// Запускает TCP listener и генератор регистров.
    /// </summary>
    public void Start()
    {
        if (_cts is not null)
            return;

        var cts = new CancellationTokenSource();

        var listener = new TcpListener(
            _address,
            _port);

        try
        {
            listener.Start();
        }
        catch
        {
            cts.Dispose();
            throw;
        }

        _cts = cts;
        _listener = listener;

        _registers.GenerateRegisters();

        _acceptTask = AcceptLoopAsync(
            listener,
            cts.Token);

        _generatorTask = GenerateLoopAsync(
            cts.Token);

        SimulatorConsole.Log(
            $"PLC ONLINE {_address}:{_port}, UnitId={_unitId}");
    }

    /// <summary>
    /// Останавливает PLC и закрывает TCP-соединения.
    /// </summary>
    public async Task StopAsync()
    {
        if (_cts is null)
            return;

        CancellationTokenSource cts = _cts;

        cts.Cancel();

        _listener?.Stop();

        foreach (TcpClient client in _clients.Values)
        {
            client.Dispose();
        }

        if (_acceptTask is not null)
            await _acceptTask;

        if (_generatorTask is not null)
            await _generatorTask;

        await Task.WhenAll(_handlers.Values.ToArray());

        _clients.Clear();
        _handlers.Clear();

        _listener = null;
        _acceptTask = null;
        _generatorTask = null;
        _cts = null;

        cts.Dispose();

        SimulatorConsole.Log("PLC OFFLINE");
    }

    public void SetMeasurme(ushort value) => _registers.SetMeasurme(value);

    public void SetPressureLimits(float srsMin, float srsMax, float targetMin, float targetMax) =>
        _registers.SetPressureLimits(srsMin, srsMax, targetMin, targetMax);

    public void ToggleFixedValues() => _registers.ToggleFixedValues();

    public string GetLiveValues() => _registers.GetLiveValues();

    public void PrintRegisterMap() =>
        RegisterMap.Print(_address, _port, _unitId, _registers.GetSnapshot());

    public void ToggleHang() => _protocol.ToggleHang();

    public void SetHang(bool enabled) => _protocol.SetHang(enabled);

    public void ToggleVerbose() => _protocol.ToggleVerbose();

    /// <summary>
    /// Принимает TCP-подключения клиентов.
    /// </summary>
    private async Task AcceptLoopAsync(
        TcpListener listener,
        CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                TcpClient client =
                    await listener.AcceptTcpClientAsync(token);

                int id =
                    Interlocked.Increment(ref _nextClientId);

                _clients[id] = client;

                SimulatorConsole.Log(
                    $"CLIENT #{id} CONNECTED: " +
                    $"{client.Client.RemoteEndPoint}");

                _handlers[id] =
                    HandleClientAsync(id, client, token);
            }
        }
        catch (OperationCanceledException)
            when (token.IsCancellationRequested)
        {
            // Штатная остановка.
        }
        catch (ObjectDisposedException)
            when (token.IsCancellationRequested)
        {
            // Listener остановлен.
        }
        catch (SocketException)
            when (token.IsCancellationRequested)
        {
            // Listener остановлен.
        }
    }
    private async Task HandleClientAsync(
        int id,
        TcpClient client,
        CancellationToken token)
    {
        try
        {
            using (client)
            {
                NetworkStream stream = client.GetStream();
                await _protocol.ProcessRequestsAsync(id, client, stream, token);
            }
        }
        catch (OperationCanceledException)
            when (token.IsCancellationRequested)
        {
            // Штатное отключение PLC.
        }
        catch (EndOfStreamException)
        {
            // Клиент закрыл соединение.
        }
        catch (IOException ex)
        {
            if (!token.IsCancellationRequested)
            {
                SimulatorConsole.Log(
                    $"CLIENT #{id}: I/O ERROR {ex.Message}");
            }
        }
        catch (ObjectDisposedException)
            when (token.IsCancellationRequested)
        {
            // Соединение закрыто при Stop.
        }
        catch (SocketException ex)
        {
            if (!token.IsCancellationRequested)
            {
                SimulatorConsole.Log(
                    $"CLIENT #{id}: SOCKET ERROR {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            SimulatorConsole.Log(
                $"CLIENT #{id}: UNEXPECTED ERROR " +
                $"{ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            _clients.TryRemove(id, out _);
            _handlers.TryRemove(id, out _);

            SimulatorConsole.Log(
                $"CLIENT #{id} DISCONNECTED");
        }
    }

    /// <summary>
    /// Генерирует новые значения каждую секунду.
    /// </summary>
    private async Task GenerateLoopAsync(
        CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(
                TimeSpan.FromSeconds(1));

            while (await timer.WaitForNextTickAsync(token))
            {
                _registers.GenerateRegisters();
            }
        }
        catch (OperationCanceledException)
            when (token.IsCancellationRequested)
        {
            // Штатная остановка.
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }
}
