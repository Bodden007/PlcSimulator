
namespace CoreLink.PlcSimulator;

internal sealed class PlcRegisters
{
    private const int PressureAddress = 8;
    private const int OpkoSetpointAddress = 8;
    private const int SetOpkoAddress = 10;
    private const int OpkoInputAddress = 12;
    private const int OpkoStatusAddress = 14;
    private const int PressureLimitsAddress = 100;
    private const int PressureCommandAddress = 108;
    private const int PressureLimitsWordCount = PressureCommandAddress - PressureLimitsAddress;

    private readonly object _registerLock = new();

    // Input Registers (FC04) и Holding Registers (FC03/06/16)
    // — независимые области Modbus.
    private readonly ushort[] _registers = new ushort[109];
    // Адреса Holding 20..23 — отдельные тестовые регистры.
    private readonly ushort[] _holdingRegisters = new ushort[109];

    private int _fixedValues;
    private long _generation;
    private bool _opkoSetpointApplied;
    private bool _opkoAlarmLatched;

    public PlcRegisters()
    {
        // Состояние устройства, а не случайный сигнал.
        // Сохраняется при Stop/Start в режиме --cycle.
        _registers[1] = 1;

        // Контрольный Holding-блок для FC03/06/16.
        // Порядок Float: младшее WORD, затем старшее.
        _holdingRegisters[0] = 1;
        _holdingRegisters[1] = 17;
        _holdingRegisters[3] = 42;
        WriteFloat(_holdingRegisters, 5, 1234.5f);
        // Адреса 8–10 зарезервированы для данных и команды ОПКО.
        for (int registerAddress = 11; registerAddress <= 15; registerAddress += 2)
            WriteFloat(_holdingRegisters, registerAddress, 10.5f + registerAddress);
    }

    /// <summary>
    /// Ручная установка Measurme от 0 до 9.
    ///
    /// 0 = отсутствие системы единиц.
    /// 1 = UA.
    /// 2 = EU.
    /// 3..9 = дополнительные или неизвестные системы.
    ///
    /// Значение сохраняется до следующего ручного изменения.
    /// Генератор случайных значений его не изменяет.
    /// </summary>
    public void SetMeasurme(ushort value)
    {
        if (value > 9)
            throw new ArgumentOutOfRangeException(nameof(value));

        ushort previous;

        lock (_registerLock)
        {
            previous = _registers[1];
            _registers[1] = value;
            GenerateRegistersLocked();
        }

        if (previous == value)
        {
            SimulatorConsole.Log($"MEASURME unchanged: {value}");
            return;
        }

        string description = value switch
        {
            0 => "NONE",
            1 => "US",
            2 => "METRIC",
            _ => "UNREGISTERED / TEST"
        };

        SimulatorConsole.Log(
            $"MEASURME: {previous} -> {value} ({description})");
    }
    /// <summary>
    /// Переключает входные регистры между случайными и фиксированными
    /// значениями для проверки точности декодирования ReadAsync.
    /// </summary>
    public void ToggleFixedValues()
    {
        bool fixedMode;
        lock (_registerLock)
        {
            fixedMode = _fixedValues == 0;
            _fixedValues = fixedMode ? 1 : 0;
            GenerateRegistersLocked();
        }

        SimulatorConsole.Log(fixedMode
            ? "INPUT FIXED: P1=1500 psi / 103.42 bar, RPM=1200"
            : "INPUT RANDOM: values update every second");
    }

    /// <summary>
    /// Возвращает актуальные значения для консоли.
    /// </summary>
    public string GetLiveValues()
    {
        lock (_registerLock)
        {
            float pressure = ReadFloat(PressureAddress);
            float opko = ReadFloat(OpkoInputAddress);
            float rpm = ReadFloat(30);

            return
                $"Gen={_generation} " +
                $"Mode={(_fixedValues == 1 ? "FIXED" : "RANDOM")} " +
                $"Measurme={_registers[1]} " +
                $"P1={pressure:F1} " +
                $"OPKO={opko:F1} " +
                $"RPM={rpm:F1}";
        }
    }

    private float ReadFloat(int address)
    {
        uint bits =
            _registers[address] |
            ((uint)_registers[address + 1] << 16);

        return BitConverter.UInt32BitsToSingle(bits);
    }
    /// <summary>
    /// Выполняет цикл ПЛК после обновления входных сигналов.
    /// </summary>
    public void GenerateRegisters()
    {
        lock (_registerLock)
        {
            GenerateRegistersLocked();
            RunOpkoCycleLocked();
        }
    }

    private void RunOpkoCycleLocked()
    {
        if (_holdingRegisters[SetOpkoAddress] == 1)
        {
            _registers[OpkoInputAddress] = _holdingRegisters[OpkoSetpointAddress];
            _registers[OpkoInputAddress + 1] = _holdingRegisters[OpkoSetpointAddress + 1];
            _opkoSetpointApplied = true;
        }

        if (!_opkoSetpointApplied)
            return;

        float opko = ReadFloat(OpkoInputAddress);
        float pressure = ReadFloat(PressureAddress);
        bool exceeded = pressure > opko && pressure < 22222f;

        if (exceeded)
        {
            _opkoAlarmLatched = true;
            _registers[OpkoStatusAddress] = 1;
            _holdingRegisters[SetOpkoAddress] = 0;
        }

        if (_opkoAlarmLatched && _holdingRegisters[SetOpkoAddress] == 1 && !exceeded)
        {
            _opkoAlarmLatched = false;
            _registers[OpkoStatusAddress] = 0;
            _holdingRegisters[SetOpkoAddress] = 0;
        }
    }

    private void GenerateRegistersLocked()
    {
        // Measurme (адрес 1) изменяется только с клавиатуры.
        // Для проверки UI: готовые значения в системе 1 или 2.
        // Симулятор не задаёт физические коэффициенты SCF -> нм³.
        bool metric = _registers[1] == 2;

        float pressure = _fixedValues == 1 ? 1500f : 1300f + Random.Shared.NextSingle() * 400f;
        if (metric)
            pressure = _fixedValues == 1 ? 103.42f : pressure * 0.0689476f;

        WriteFloat(_registers, PressureAddress, pressure);

        WriteFloat(_registers, 20, _fixedValues == 1 ? 96f : 85f + Random.Shared.NextSingle() * 20f);
        WriteFloat(_registers, 22, _fixedValues == 1 ? 85f : 75f + Random.Shared.NextSingle() * 20f);
        WriteFloat(_registers, 24, _fixedValues == 1 ? 75f : 65f + Random.Shared.NextSingle() * 20f);
        WriteFloat(_registers, 30, _fixedValues == 1 ? 1200f : Random.Shared.NextSingle() * 2000f);
        WriteFloat(_registers, 34, metric
            ? (_fixedValues == 1 ? 100f : Random.Shared.NextSingle() * 200f)
            : (_fixedValues == 1 ? 3500f : Random.Shared.NextSingle() * 7000f));
        WriteFloat(_registers, 42, metric
            ? (_fixedValues == 1 ? 40f : Random.Shared.NextSingle() * 100f)
            : (_fixedValues == 1 ? 1500f : Random.Shared.NextSingle() * 3500f));

        _generation++;
    }

    /// <summary>
    /// IEEE-754 Float32, младшее WORD, затем старшее WORD.
    /// </summary>
    private static void WriteFloat(
        ushort[] registers,
        int address,
        float value)
    {
        uint bits = BitConverter.SingleToUInt32Bits(value);
        registers[address] = (ushort)bits;
        registers[address + 1] = (ushort)(bits >> 16);
    }

    public int GetLength(bool input) => (input ? _registers : _holdingRegisters).Length;

    public void SetPressureLimits(float srsMin, float srsMax, float targetMin, float targetMax)
    {
        lock (_registerLock)
        {
            WriteFloat(_registers, PressureLimitsAddress, srsMin);
            WriteFloat(_registers, PressureLimitsAddress + 2, srsMax);
            WriteFloat(_registers, PressureLimitsAddress + 4, targetMin);
            WriteFloat(_registers, PressureLimitsAddress + 6, targetMax);
        }
    }

    public void Read(bool input, int address, Span<ushort> destination)
    {
        lock (_registerLock)
            (input ? _registers : _holdingRegisters).AsSpan(address, destination.Length).CopyTo(destination);
    }

    public void WriteHolding(int address, ushort value)
    {
        lock (_registerLock)
        {
            _holdingRegisters[address] = value;
            ApplyPressureCommandLocked();
        }
    }

    public void WriteHolding(int address, ReadOnlySpan<ushort> values)
    {
        lock (_registerLock)
        {
            values.CopyTo(_holdingRegisters.AsSpan(address));
            ApplyPressureCommandLocked();
        }
    }

    private void ApplyPressureCommandLocked()
    {
        if (_holdingRegisters[PressureCommandAddress] != 1)
            return;

        _holdingRegisters.AsSpan(PressureLimitsAddress, PressureLimitsWordCount)
            .CopyTo(_registers.AsSpan(PressureLimitsAddress));
        _holdingRegisters[PressureCommandAddress] = 0;
    }

    public (ushort[] Input, ushort[] Holding, long Generation) GetSnapshot()
    {
        lock (_registerLock)
            return ((ushort[])_registers.Clone(), (ushort[])_holdingRegisters.Clone(), _generation);
    }
}
