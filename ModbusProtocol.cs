using System.Buffers.Binary;
using System.Net.Sockets;

namespace CoreLink.PlcSimulator;

internal sealed class ModbusProtocol
{
    private readonly byte _unitId;
    private readonly PlcRegisters _registers;
    private int _verbose;

    // 0 = ответы разрешены.
    // 1 = FC03/FC04 не получают ответ, TCP остаётся открытым.
    private int _hangResponses;

    public ModbusProtocol(byte unitId, PlcRegisters registers)
    {
        _unitId = unitId;
        _registers = registers;
    }

    /// <summary>
    /// Включает или выключает симуляцию зависания.
    ///
    /// При HANG ответы FC03/FC04 не отправляются.
    /// TCP listener продолжает работать.
    /// </summary>
    public void ToggleHang()
    {
        SetHang(Volatile.Read(ref _hangResponses) == 0);
    }

    /// <summary>
    /// Явно задаёт режим HANG, чтобы автоматический сценарий
    /// не зависел от предыдущего состояния переключателя.
    /// </summary>
    public void SetHang(bool enabled)
    {
        int next = enabled ? 1 : 0;
        int previous = Interlocked.Exchange(ref _hangResponses, next);

        if (previous == next)
            return;

        SimulatorConsole.Log(enabled
            ? "PLC HANG: FC03/FC04 responses suspended, TCP remains open"
            : "PLC RECOVERED: FC03/FC04 responses enabled");
    }

    /// <summary>
    /// Включает или выключает подробный Modbus-журнал.
    /// </summary>
    public void ToggleVerbose()
    {
        int next =
            Volatile.Read(ref _verbose) == 0
                ? 1
                : 0;

        Volatile.Write(ref _verbose, next);

        SimulatorConsole.Log(
            $"MODBUS VERBOSE {(next == 1 ? "ON" : "OFF")}");
    }
    /// <summary>
    /// Обрабатывает Modbus TCP FC03, FC04, FC06 и FC16.
    /// FC03/FC04 — чтение непрерывного блока;
    /// FC06/FC16 — запись в отдельную область Holding Registers.
    /// HANG действует на FC03 и FC04.
    /// </summary>
    public async Task ProcessRequestsAsync(
        int id,
        TcpClient client,
        NetworkStream stream,
        CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            byte[] header = new byte[7];
            await stream.ReadExactlyAsync(header, token);

            ushort transactionId =
                BinaryPrimitives.ReadUInt16BigEndian(
                    header.AsSpan(0, 2));

            ushort protocolId =
                BinaryPrimitives.ReadUInt16BigEndian(
                    header.AsSpan(2, 2));

            ushort length =
                BinaryPrimitives.ReadUInt16BigEndian(
                    header.AsSpan(4, 2));

            if (protocolId != 0 || length < 2 || length > 254)
            {
                SimulatorConsole.Log($"CLIENT #{id}: INVALID MBAP");
                break;
            }

            byte[] pdu = new byte[length - 1];
            await stream.ReadExactlyAsync(pdu, token);

            if (header[6] != _unitId)
            {
                SimulatorConsole.Log(
                    $"CLIENT #{id}: INVALID UNIT ID {header[6]}");
                break;
            }

            byte fc = pdu[0];
            bool input = fc == 4;

            if (fc == 3 || fc == 4)
            {
                if (pdu.Length != 5)
                {
                    await SendExceptionAsync(stream, transactionId,
                        fc, 3, token);
                    continue;
                }

                ushort address = BinaryPrimitives.ReadUInt16BigEndian(
                    pdu.AsSpan(1, 2));
                ushort count = BinaryPrimitives.ReadUInt16BigEndian(
                    pdu.AsSpan(3, 2));

                if (count == 0 || count > 125 ||
                    (int)address + count > _registers.GetLength(input))
                {
                    await SendExceptionAsync(stream, transactionId,
                        fc, 2, token);
                    continue;
                }

                if ((fc == 3 || fc == 4) && Volatile.Read(ref _hangResponses) == 1)
                {
                    SimulatorConsole.Log(
                        $"CLIENT #{id}: FC{fc:D2} RESPONSE SUSPENDED " +
                        $"Tx={transactionId}, TCP CONNECTED");

                    while (Volatile.Read(ref _hangResponses) == 1)
                    {
                        token.ThrowIfCancellationRequested();

                        if (client.Client.Poll(0, SelectMode.SelectRead) &&
                            client.Client.Available == 0)
                        {
                            SimulatorConsole.Log(
                                $"CLIENT #{id}: TCP CLOSED BY CORE");
                            return;
                        }

                        await Task.Delay(100, token);
                    }

                    // Запрос чтения, зависший в HANG, не отвечаем после восстановления.
                    continue;
                }

                byte[] response = CreateResponse(
                    transactionId, fc, 1 + count * 2);
                response[8] = checked((byte)(count * 2));

                WriteReadResponse(input, address, count, response);

                await stream.WriteAsync(response, token);
                LogRequest(id, fc, transactionId, address, count,
                    pdu, response);
                continue;
            }

            if (fc == 6)
            {
                if (pdu.Length != 5)
                {
                    await SendExceptionAsync(stream, transactionId,
                        fc, 3, token);
                    continue;
                }

                ushort address = BinaryPrimitives.ReadUInt16BigEndian(
                    pdu.AsSpan(1, 2));
                ushort value = BinaryPrimitives.ReadUInt16BigEndian(
                    pdu.AsSpan(3, 2));

                if (address >= _registers.GetLength(false))
                {
                    await SendExceptionAsync(stream, transactionId,
                        fc, 2, token);
                    continue;
                }

                _registers.WriteHolding(address, value);

                // FC06 подтверждает адрес и записанное значение.
                byte[] response = CreateResponse(transactionId, fc, 4);
                pdu.AsSpan(1, 4).CopyTo(response.AsSpan(8, 4));
                await stream.WriteAsync(response, token);
                LogRequest(id, fc, transactionId, address, 1,
                    pdu, response);
                continue;
            }

            if (fc == 16)
            {
                if (pdu.Length < 6)
                {
                    await SendExceptionAsync(stream, transactionId,
                        fc, 3, token);
                    continue;
                }

                ushort address = BinaryPrimitives.ReadUInt16BigEndian(
                    pdu.AsSpan(1, 2));
                ushort count = BinaryPrimitives.ReadUInt16BigEndian(
                    pdu.AsSpan(3, 2));
                int byteCount = pdu[5];

                if (count == 0 || count > 123 ||
                    (int)address + count > _registers.GetLength(false))
                {
                    await SendExceptionAsync(stream, transactionId,
                        fc, 2, token);
                    continue;
                }

                if (byteCount != count * 2 ||
                    pdu.Length != 6 + byteCount)
                {
                    await SendExceptionAsync(stream, transactionId,
                        fc, 3, token);
                    continue;
                }

                WriteHoldingBlock(address, count, pdu);

                // FC16 подтверждает стартовый адрес и количество.
                byte[] response = CreateResponse(transactionId, fc, 4);
                pdu.AsSpan(1, 4).CopyTo(response.AsSpan(8, 4));
                await stream.WriteAsync(response, token);
                LogRequest(id, fc, transactionId, address, count,
                    pdu, response);
                continue;
            }

            await SendExceptionAsync(stream, transactionId,
                fc, 1, token);
        }
    }

    /// <summary>
    /// Формирует Modbus TCP ADU: MBAP (7) + FC (1) + данные PDU.
    /// </summary>
    private byte[] CreateResponse(
        ushort transactionId,
        byte functionCode,
        int dataLength)
    {
        byte[] response = new byte[8 + dataLength];
        BinaryPrimitives.WriteUInt16BigEndian(
            response.AsSpan(0, 2), transactionId);
        BinaryPrimitives.WriteUInt16BigEndian(
            response.AsSpan(4, 2), checked((ushort)(2 + dataLength)));
        response[6] = _unitId;
        response[7] = functionCode;
        return response;
    }

    private void LogRequest(
        int clientId,
        byte fc,
        ushort transactionId,
        ushort address,
        ushort count,
        byte[] pdu,
        byte[] response)
    {
        if (Volatile.Read(ref _verbose) != 1)
            return;

        SimulatorConsole.Log(
            $"CLIENT #{clientId} FC{fc:D2} Tx={transactionId} " +
            $"Address={address} Count={count}");
        SimulatorConsole.Log($"RX PDU: {Convert.ToHexString(pdu)}");
        SimulatorConsole.Log($"TX ADU: {Convert.ToHexString(response)}");
    }

    private async Task SendExceptionAsync(
        NetworkStream stream,
        ushort transactionId,
        byte functionCode,
        byte exceptionCode,
        CancellationToken token)
    {
        byte[] response = new byte[9];

        BinaryPrimitives.WriteUInt16BigEndian(
            response.AsSpan(0, 2),
            transactionId);

        BinaryPrimitives.WriteUInt16BigEndian(
            response.AsSpan(4, 2),
            3);

        response[6] = _unitId;
        response[7] =
            (byte)(functionCode | 0x80);
        response[8] = exceptionCode;

        await stream.WriteAsync(
            response,
            token);

        SimulatorConsole.Log(
            $"MODBUS EXCEPTION FC={functionCode} " +
            $"CODE={exceptionCode}");
    }

    private void WriteReadResponse(bool input, ushort address, ushort count, byte[] response)
    {
        Span<ushort> values = stackalloc ushort[count];
        _registers.Read(input, address, values);

        for (int i = 0; i < count; i++)
            BinaryPrimitives.WriteUInt16BigEndian(
                response.AsSpan(9 + i * 2, 2), values[i]);
    }

    private void WriteHoldingBlock(ushort address, ushort count, byte[] pdu)
    {
        Span<ushort> values = stackalloc ushort[count];
        for (int i = 0; i < count; i++)
            values[i] = BinaryPrimitives.ReadUInt16BigEndian(
                pdu.AsSpan(6 + i * 2, 2));

        _registers.WriteHolding(address, values);
    }
}
