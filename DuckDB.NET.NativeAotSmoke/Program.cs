using System.Collections;
using System.Runtime.CompilerServices;
using DuckDB.NET.Data;
using DuckDB.NET.Native;

// Reads and writes LIST and MAP values through the driver. Published with NativeAOT, this checks that
// the reader and parameter binding paths do not depend on run-time generic instantiation. It also runs
// under the JIT with `dotnet run`, where every check must pass as well.

var failures = 0;
var firstGuid = Guid.Parse("11111111-2222-3333-4444-555555555555");
var secondGuid = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

using var connection = new DuckDBConnection("DataSource=:memory:");
connection.Open();

Execute("""
    CREATE TYPE mood AS ENUM ('A', 'B');
    CREATE TABLE t(ints INTEGER[], nullable_ints INTEGER[], guids UUID[], fixed INTEGER[3], tags MAP(VARCHAR, INTEGER), optional_tags MAP(VARCHAR, INTEGER));
    """);

using (var command = connection.CreateCommand())
{
    command.CommandText = "INSERT INTO t VALUES ($1, $2, $3, $4, $5, $6)";
    command.Parameters.Add(new DuckDBParameter(new List<int> { 1, 2, 3 }));
    command.Parameters.Add(new DuckDBParameter(new List<int?> { 4, null, 6 }));
    command.Parameters.Add(new DuckDBParameter(new List<Guid> { firstGuid, secondGuid }));
    command.Parameters.Add(new DuckDBParameter(new[] { 7, 8, 9 }));
    command.Parameters.Add(new DuckDBParameter(new Dictionary<string, int> { ["a"] = 1, ["b"] = 2 }));
    command.Parameters.Add(new DuckDBParameter(new Dictionary<string, int?> { ["x"] = null, ["y"] = 5 }));
    Check("bind List, array and Dictionary parameters", () => command.ExecuteNonQuery() == 1);
}

const string Row = "SELECT ints, nullable_ints, guids, fixed, tags, optional_tags FROM t";

Check("GetFieldValue<List<int>>", () => Read(Row, r => r.GetFieldValue<List<int>>(0)).SequenceEqual([1, 2, 3]));
Check("GetFieldValue<int[]>", () => Read(Row, r => r.GetFieldValue<int[]>(0)).SequenceEqual([1, 2, 3]));
Check("GetFieldValue<int[]> from ARRAY", () => Read(Row, r => r.GetFieldValue<int[]>(3)).SequenceEqual([7, 8, 9]));
Check("GetFieldValue<List<Guid>>", () => Read(Row, r => r.GetFieldValue<List<Guid>>(2)).SequenceEqual([firstGuid, secondGuid]));
Check("GetFieldValue<Guid[]>", () => Read(Row, r => r.GetFieldValue<Guid[]>(2)).SequenceEqual([firstGuid, secondGuid]));
Check("GetFieldValue<List<int?>>", () => Read(Row, r => r.GetFieldValue<List<int?>>(1)).SequenceEqual([4, null, 6]));
Check("GetFieldValue<int?[]>", () => Read(Row, r => r.GetFieldValue<int?[]>(1)).SequenceEqual([4, null, 6]));
Check("GetFieldValue<List<long>> converted from INTEGER[]", () => Read(Row, r => r.GetFieldValue<List<long>>(0)).SequenceEqual([1L, 2L, 3L]));
Check("GetFieldValue<List<string?>>", () => Read("SELECT ['a', NULL]", r => r.GetFieldValue<List<string?>>(0)).SequenceEqual(["a", null]));
Check("GetFieldValue<List<DateOnly>>", () => Read("SELECT [DATE '2024-01-02']", r => r.GetFieldValue<List<DateOnly>>(0)).SequenceEqual([new DateOnly(2024, 1, 2)]));
Check("GetFieldValue<DateTime?[]>", () => Read("SELECT [TIMESTAMP '2024-01-02 03:04:05', NULL]", r => r.GetFieldValue<DateTime?[]>(0)) is [{ Year: 2024 }, null]);
Check("GetFieldValue<Mood[]>", () => Read("SELECT ['B', 'A']::mood[]", r => r.GetFieldValue<Mood[]>(0)).SequenceEqual([Mood.B, Mood.A]));
Check("GetFieldValue<Mood?[]>", () => Read("SELECT ['B', NULL]::mood[]", r => r.GetFieldValue<Mood?[]>(0)).SequenceEqual([Mood.B, null]));
Check("GetFieldValue<List<List<int>>>", () => Read("SELECT [[1, 2], [3]]", r => r.GetFieldValue<List<List<int>>>(0))[1][0] == 3);
Check("GetFieldValue<List<int[]>>", () => Read("SELECT [[1, 2], [3]]", r => r.GetFieldValue<List<int[]>>(0))[0][1] == 2);

Check("GetFieldValue<Dictionary<string, int>>", () => Read(Row, r => r.GetFieldValue<Dictionary<string, int>>(4)) is { Count: 2 } d && d["a"] == 1 && d["b"] == 2);
Check("GetFieldValue<Dictionary<string, int?>>", () => Read(Row, r => r.GetFieldValue<Dictionary<string, int?>>(5)) is { Count: 2 } d && d["x"] == null && d["y"] == 5);
Check("GetFieldValue<Dictionary<int, double>>", () => Read("SELECT MAP {1: 1.5::DOUBLE}", r => r.GetFieldValue<Dictionary<int, double>>(0))[1] == 1.5);
Check("GetFieldValue<Dictionary<int, string>>", () => Read("SELECT MAP {1: 'x'}", r => r.GetFieldValue<Dictionary<int, string>>(0))[1] == "x");

Check("GetValue INTEGER[]", () => Read(Row, r => r.GetValue(0)) is List<int> l && l.SequenceEqual([1, 2, 3]));
Check("GetValue UUID[]", () => Read(Row, r => r.GetValue(2)) is List<Guid> l && l.SequenceEqual([firstGuid, secondGuid]));
Check("GetValue INTEGER[3]", () => Read(Row, r => r.GetValue(3)) is List<int> l && l.SequenceEqual([7, 8, 9]));
Check("GetValue DATE[]", () => Read("SELECT [DATE '2024-01-02']", r => r.GetValue(0)) is List<DateOnly> l && l[0] == new DateOnly(2024, 1, 2));
Check("GetValue INTEGER[][]", () => Read("SELECT [[1, 2], [3]]", r => r.GetValue(0)) is List<List<int>> l && l[1][0] == 3);
Check("GetProviderSpecificValue TIMESTAMP[]", () => Read("SELECT [TIMESTAMP '2024-01-02 03:04:05']", r => r.GetProviderSpecificValue(0)) is List<DuckDBTimestamp> { Count: 1 });
Check("GetValue MAP(VARCHAR, INTEGER)", () => Read(Row, r => r.GetValue(4)) is Dictionary<string, int> d && d["b"] == 2);
Check("GetValue MAP(BIGINT, FLOAT)", () => Read("SELECT MAP {7::BIGINT: 2.5::FLOAT}", r => r.GetValue(0)) is Dictionary<long, float> d && d[7] == 2.5f);
Check("GetValue MAP(BIGINT, UUID)", () => Read("SELECT MAP {1::BIGINT: '11111111-2222-3333-4444-555555555555'::UUID}", r => r.GetValue(0)) is Dictionary<long, Guid> d && d[1] == firstGuid);
Check("GetValue MAP(INTEGER, INTEGER[])", () => Read("SELECT MAP {1: [2, 3]}", r => r.GetValue(0)) is Dictionary<int, List<int>> d && d[1][1] == 3);
Check("GetValue MAP(VARCHAR, DECIMAL[])", () => Read("SELECT MAP {'k': [1.5, 2.5]}", r => r.GetValue(0)) is IDictionary { Count: 1 });
Check("GetValue MAP(VARCHAR, INTEGER)[]", () => Read("SELECT [MAP {'a': 1}]", r => r.GetValue(0)) is List<Dictionary<string, int>> l && l[0]["a"] == 1);

Check("GetFieldValue<int?> scalar", () => Read("SELECT 42", r => r.GetFieldValue<int?>(0)) == 42);
Check("GetFieldValue<long?> from HUGEINT", () => Read("SELECT 5::HUGEINT", r => r.GetFieldValue<long?>(0)) == 5);
Check("GetFieldValue<List<int?>> from HUGEINT[]", () => Read("SELECT [5::HUGEINT, NULL]", r => r.GetFieldValue<List<int?>>(0)).SequenceEqual([5, null]));
Check("GetFieldValue<int[,]> reports an invalid cast", () =>
{
    try { Read("SELECT [1, 2]", r => r.GetFieldValue<int[,]>(0)); return false; }
    catch (InvalidCastException) { return true; }
});
Check("List<int> parameter in a predicate", () =>
{
    using var command = connection.CreateCommand();
    command.CommandText = "SELECT count(*) FROM t WHERE list_has_any(ints, $1)";
    command.Parameters.Add(new DuckDBParameter(new List<int> { 3 }));
    return Convert.ToInt64(command.ExecuteScalar()) == 1;
});

// List<TEnum> needs List<TEnum> code that only the app can root, so NativeAOT reports it clearly.
Check("GetFieldValue<List<Mood>>", () =>
{
    try
    {
        return Read("SELECT ['A', 'B']::mood[]", r => r.GetFieldValue<List<Mood>>(0)).SequenceEqual([Mood.A, Mood.B]);
    }
    catch (NotSupportedException) when (!RuntimeFeature.IsDynamicCodeSupported)
    {
        return true;
    }
});

Console.WriteLine(failures == 0 ? "All checks passed." : $"{failures} check(s) failed.");
return failures == 0 ? 0 : 1;

void Execute(string sql)
{
    using var command = connection.CreateCommand();
    command.CommandText = sql;
    command.ExecuteNonQuery();
}

T Read<T>(string sql, Func<DuckDBDataReader, T> read)
{
    using var command = connection.CreateCommand();
    command.CommandText = sql;
    using var reader = (DuckDBDataReader)command.ExecuteReader();
    reader.Read();
    return read(reader);
}

void Check(string name, Func<bool> check)
{
    try
    {
        var passed = check();
        Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}");
        if (!passed) failures++;
    }
    catch (Exception exception)
    {
        failures++;
        Console.WriteLine($"FAIL {name}: {exception.GetType().Name}: {exception.Message}");
    }
}

internal enum Mood
{
    A,
    B
}
