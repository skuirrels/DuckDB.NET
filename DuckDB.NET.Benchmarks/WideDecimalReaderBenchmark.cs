using BenchmarkDotNet.Attributes;
using DuckDB.NET.Data;

namespace DuckDB.NET.Benchmarks;

// Reads one DECIMAL column of 2.6 million rows. A DECIMAL of more than 18 digits is stored as a HUGEINT, so
// DECIMAL(28,12) and DECIMAL(38,10) take the wide read path; DECIMAL(18,6) is the 64-bit path for comparison.
[MemoryDiagnoser]
public class WideDecimalReaderBenchmark
{
    private const int RowCount = 2_600_000;

    private DuckDBConnection connection = null!;
    private DuckDBCommand narrowCommand = null!;
    private DuckDBCommand wideCommand = null!;
    private DuckDBCommand widestCommand = null!;

    [GlobalSetup]
    public void Setup()
    {
        connection = PreparedCommandWorkload.OpenVerifiedConnection();

        using (var create = connection.CreateCommand())
        {
            create.CommandText = $"""
                CREATE TABLE decimals AS
                SELECT (i * 1.5 - 1000000)::DECIMAL(18, 6) AS narrow,
                       (i * 1.123456789012 - 1000000)::DECIMAL(28, 12) AS wide,
                       (i * 1.1234567891 - 1000000)::DECIMAL(38, 10) AS widest
                FROM range({RowCount}) t(i)
                """;
            create.ExecuteNonQuery();
        }

        narrowCommand = CreateCommand("narrow");
        wideCommand = CreateCommand("wide");
        widestCommand = CreateCommand("widest");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        narrowCommand.Dispose();
        wideCommand.Dispose();
        widestCommand.Dispose();
        connection.Dispose();
    }

    [Benchmark(Baseline = true)]
    public decimal ReadDecimal18_6() => Sum(narrowCommand);

    [Benchmark]
    public decimal ReadDecimal28_12() => Sum(wideCommand);

    [Benchmark]
    public decimal ReadDecimal38_10() => Sum(widestCommand);

    private DuckDBCommand CreateCommand(string column)
    {
        var command = connection.CreateCommand();
        command.CommandText = $"SELECT {column} FROM decimals";
        return command;
    }

    private static decimal Sum(DuckDBCommand command)
    {
        using var reader = command.ExecuteReader();
        var sum = 0m;
        var rows = 0;

        while (reader.Read())
        {
            sum += reader.GetDecimal(0);
            rows++;
        }

        if (rows != RowCount)
        {
            throw new InvalidOperationException($"Expected {RowCount} rows, read {rows}.");
        }

        return sum;
    }
}
