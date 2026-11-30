using System.Net;

namespace CoreLink.PlcSimulator;

internal static class RegisterMap
{
    private static readonly RegisterInfo[] InputMap =
    [
        new("Measurme", 1, RegisterKind.Word),
        new("Pressure_1", 8, RegisterKind.Float),
        new("Opko_1", 12, RegisterKind.Float),
        new("StatOpko_1", 14, RegisterKind.Int16),
        new("TemperatureOutlet", 20, RegisterKind.Float),
        new("TemperatureVaporizer", 22, RegisterKind.Float),
        new("TemperatureBath", 24, RegisterKind.Float),
        new("PUMP_1RPM", 30, RegisterKind.Float),
        new("PUMP_1SCFStage", 34, RegisterKind.Float),
        new("PUMP_1TotalSCFM", 42, RegisterKind.Float),
        new("Pressure_1 SRS Min", 100, RegisterKind.Float),
        new("Pressure_1 SRS Max", 102, RegisterKind.Float),
        new("Pressure_1 Target Min", 104, RegisterKind.Float),
        new("Pressure_1 Target Max", 106, RegisterKind.Float),
        new("Pressure_1 Command", 108, RegisterKind.Word)
    ];

    /// <summary>
    /// Полная физическая карта Modbus-регистров.
    /// </summary>
    public static void Print(
        IPAddress endpointAddress,
        int port,
        byte unitId,
        (ushort[] Input, ushort[] Holding, long Generation) registers)
    {
        var (snapshot, holdingSnapshot, generation) = registers;

        SimulatorConsole.PrintLocked(() =>
        {
            Console.WriteLine();

            Console.WriteLine(
                "==============================================================");

            Console.WriteLine("PLC PHYSICAL REGISTER MAP");

            Console.WriteLine(
                "==============================================================");

            Console.WriteLine(
                $"Endpoint    : {endpointAddress}:{port}");

            Console.WriteLine(
                $"UnitId      : {unitId}");

            Console.WriteLine(
                "Function    : 04 - Read Input Registers");

            Console.WriteLine(
                "Word order  : LOW WORD -> HIGH WORD");

            Console.WriteLine(
                $"Generation  : {generation}");

            Console.WriteLine(
                $"Registers   : {snapshot.Length}");

            Console.WriteLine();

            Console.WriteLine(
                $"{"ADDR",4}  {"NAME",-24} " +
                $"{"TYPE",-8} {"DEC",6}  {"HEX",4}  BIN");

            Console.WriteLine(new string('-', 65));

            for (int address = 0;
                 address < snapshot.Length;
                 address++)
            {
                var (name, kind) =
                    DescribeAddress(address);

                ushort word = snapshot[address];
                int decimalValue = kind == "INT16" ? unchecked((short)word) : word;

                Console.WriteLine(
                    $"{address,4}  {name,-24} " +
                    $"{kind,-8} {decimalValue,6}  {word:X4}  " +
                    Convert.ToString(word, 2)
                        .PadLeft(16, '0'));
            }

            Console.WriteLine();

            Console.WriteLine("DECODED VALUES");
            Console.WriteLine(new string('-', 65));

            foreach (RegisterInfo register in InputMap)
            {
                if (register.Kind == RegisterKind.Word)
                {
                    Console.WriteLine(
                        $"{register.Name,-24} = " +
                        $"{snapshot[register.Address]} (Word)");
                }
                else if (register.Kind == RegisterKind.Int16)
                {
                    Console.WriteLine(
                        $"{register.Name,-24} = " +
                        $"{unchecked((short)snapshot[register.Address])} (Int16)");
                }
                else
                {
                    uint bits =
                        snapshot[register.Address] |
                        ((uint)snapshot[register.Address + 1] << 16);

                    float value =
                        BitConverter.UInt32BitsToSingle(bits);

                    Console.WriteLine(
                        $"{register.Name,-24} = " +
                        $"{value,12:F3} [0x{bits:X8}]");
                }
            }

            Console.WriteLine(
                "==============================================================");

            Console.WriteLine("HOLDING REGISTERS (FC03 / FC06 / FC16)");
            Console.WriteLine("Addresses 20..23: diagnostic write test block");
            Console.WriteLine(new string('-', 65));
            for (int address = 0; address < holdingSnapshot.Length; address++)
            {
                var (name, kind) = address switch
                {
                    8 => ("OPKO_1.Lo", "FLOAT"),
                    9 => ("OPKO_1.Hi", "FLOAT"),
                    10 => ("SetOpko_1Lo", "INT16"),
                    >= 20 and <= 23 => ($"TestWrite_{address - 20}", "WORD"),
                    _ => DescribeAddress(address)
                };
                ushort word = holdingSnapshot[address];
                int decimalValue = kind == "INT16" ? unchecked((short)word) : word;
                Console.WriteLine(
                    $"{address,4}  {name,-24} {kind,-8} " +
                    $"{decimalValue,6}  {word:X4}");
            }
            Console.WriteLine(
                "==============================================================");

            Console.WriteLine();
        });
    }

    private static (string Name, string Kind)
        DescribeAddress(int address)
    {
        foreach (RegisterInfo register in InputMap)
        {
            if (address == register.Address)
            {
                return register.Kind switch
                {
                    RegisterKind.Word => (register.Name, "WORD"),
                    RegisterKind.Int16 => (register.Name, "INT16"),
                    _ => (register.Name + ".Lo", "FLOAT")
                };
            }

            if (register.Kind == RegisterKind.Float &&
                address == register.Address + 1)
            {
                return (
                    register.Name + ".Hi",
                    "FLOAT");
            }
        }

        return ("-- unused --", "--");
    }

    private readonly record struct RegisterInfo(
        string Name,
        int Address,
        RegisterKind Kind);

    private enum RegisterKind
    {
        Word,
        Int16,
        Float
    }
}
