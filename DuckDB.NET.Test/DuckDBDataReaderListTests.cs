namespace DuckDB.NET.Test;

public class DuckDBDataReaderListTests(DuckDBDatabaseFixture db) : DuckDBTestBase(db)
{
    [Fact]
    public void PreSizesListResults()
    {
        Command.CommandText = "SELECT range(17)::INTEGER[];";
        using var reader = Command.ExecuteReader();

        reader.Read();
        var list = reader.GetFieldValue<List<int>>(0);

        list.Should().HaveCount(17);
        list.Capacity.Should().Be(17);
    }

    [Fact]
    public void PreSizesNonSpecializedListResults()
    {
        Command.CommandText = "SELECT range(17)::BIGINT[];";
        using var reader = Command.ExecuteReader();

        reader.Read();
        var list = reader.GetFieldValue<List<long>>(0);

        list.Should().HaveCount(17);
        list.Capacity.Should().Be(17);
    }

    [Fact]
    public void ReadListOfLongsWithNulls()
    {
        Command.CommandText = "SELECT [1::BIGINT, NULL, 3::BIGINT];";
        using var reader = Command.ExecuteReader();

        reader.Read();
        reader.GetFieldValue<List<long?>>(0).Should().Equal(1, null, 3);
        reader.Invoking(current => current.GetFieldValue<List<long>>(0)).Should().Throw<InvalidCastException>();
    }

    [Fact]
    public void ReadListOfIntegers()
    {
        Command.CommandText = "SELECT [1, 2, 3];";
        using var reader = Command.ExecuteReader();
        reader.Read();
        var list = reader.GetFieldValue<List<int>>(0);
        list.Should().BeEquivalentTo(new List<int> { 1, 2, 3 });
    }

    [Fact]
    public void ReadMultipleListOfIntegers()
    {
        Command.CommandText = "Select * from ( SELECT [1, 2, 3] Union Select [4, 5] Union Select []) order by 1";
        using var reader = Command.ExecuteReader();
        reader.Read();
        var list = reader.GetFieldValue<List<int>>(0);
        list.Should().BeEquivalentTo(new List<int>());

        reader.Read();
        list = reader.GetFieldValue<List<int>>(0);
        list.Should().BeEquivalentTo(new List<int> { 1, 2, 3 });

        reader.Read();
        list = reader.GetFieldValue<List<int>>(0);
        list.Should().BeEquivalentTo(new List<int> { 4, 5 });
    }

    [Fact]
    public void ReadListOfIntegersWithNulls()
    {
        Command.CommandText = "Select * from ( SELECT [1, 2, NULL, 3, NULL] Union Select [NULL, NULL, 4, 5] Union Select null) order by 1";
        using var reader = Command.ExecuteReader();
        reader.Read();
        var list = reader.GetFieldValue<List<int?>>(0);
        list.Should().BeEquivalentTo(new List<int?> { 1, 2, null, 3, null });

        reader.Read();
        reader.Invoking(rd => rd.GetFieldValue<List<int>>(0)).Should().Throw<InvalidCastException>();

        reader.Read();
        reader.IsDBNull(0).Should().BeTrue();
    }

    [Fact]
    public void ReadMultipleListOfDoubles()
    {
        Command.CommandText = "Select * from ( SELECT [1/2, 3/2, 5/2] Union Select [4, 5] Union Select []) order by 1";
        using var reader = Command.ExecuteReader();
        reader.Read();
        var list = reader.GetFieldValue<List<double>>(0);
        list.Should().BeEquivalentTo(new List<double>());

        reader.Read();
        list = reader.GetFieldValue<List<double>>(0);
        list.Should().BeEquivalentTo(new List<double> { 0.5, 1.5, 2.5 });

        reader.Read();
        list = reader.GetFieldValue<List<double>>(0);
        list.Should().BeEquivalentTo(new List<double> { 4, 5 });
    }

    [Fact]
    public void ReadMultipleListOfFloats()
    {
        Command.CommandText = "Select * from ( SELECT [1/2::REAL, 3/2::REAL, 5/2::REAL, NULL] Union Select [4::REAL, 5::REAL] Union Select []) order by 1";
        using var reader = Command.ExecuteReader();
        reader.Read();
        var list = reader.GetFieldValue<List<float>>(0);
        list.Should().BeEquivalentTo(new List<float>());

        reader.Read();
        var listWithNull = reader.GetFieldValue<List<float?>>(0);
        listWithNull.Should().BeEquivalentTo(new List<float?> { 0.5f, 1.5f, 2.5f, null });

        reader.Read();
        list = reader.GetFieldValue<List<float>>(0);
        list.Should().BeEquivalentTo(new List<float> { 4, 5 });
    }

    [Fact]
    public void ReadMultipleListOfStrings()
    {
        Command.CommandText = "Select * from ( SELECT ['hello', NULL, 'world'] Union Select ['from DuckDB.Net', 'client'] Union Select []) order by 1";
        using var reader = Command.ExecuteReader();
        reader.Read();
        var list = reader.GetFieldValue<List<string>>(0);
        list.Should().BeEquivalentTo(new List<string>());

        reader.Read();
        list = reader.GetFieldValue<List<string>>(0);
        list.Should().BeEquivalentTo(new List<string> { "from DuckDB.Net", "client" });

        reader.Read();
        list = reader.GetFieldValue<List<string>>(0);
        list.Should().BeEquivalentTo(new List<string> { "hello", null, "world" });
    }

    [Fact]
    public void ReadMultipleListOfDecimals()
    {
        Command.CommandText = "Select * from ( SELECT [1.1, 2.3456, NULL] Union Select [73.56725, 264387.632673487236]) order by 1";
        var reader = Command.ExecuteReader();

        reader.Read();
        var list = reader.GetFieldValue<List<decimal?>>(0);
        list.Should().BeEquivalentTo(new List<decimal?> { 1.1m, 2.3456m, null });

        reader.Read();
        var value = reader.GetValue(0);
        value.Should().BeEquivalentTo(new List<decimal?> { 73.56725m, 264387.632673487236m });
        reader.Dispose();

        Command.CommandText = "SELECT [1.1, 2.34] ";
        reader = Command.ExecuteReader();

        reader.Read();
        list = reader.GetFieldValue<List<decimal?>>(0);
        list.Should().BeEquivalentTo(new List<decimal?> { 1.1m, 2.34m });
        reader.Dispose();
    }

    [Fact]
    public void ReadListOfTimeStamps()
    {
        Command.CommandText = "SELECT range(date '1992-01-01', date '1992-08-01', interval '1' month);";

        using var reader = Command.ExecuteReader();
        reader.Read();

        var list = reader.GetFieldValue<List<DateTime>>(0);
        list.Should().BeEquivalentTo(Enumerable.Range(0, 7).Select(m => new DateTime(1992, 1, 1).AddMonths(m)));
    }

    [Fact]
    public void ReadListOfDates()
    {
        Command.CommandText = "SELECT [Date '2002-04-06', Date '2008-10-12']";

        using var reader = Command.ExecuteReader();
        reader.Read();

        var list = reader.GetFieldValue<List<DateTime>>(0);
        list.Should().BeEquivalentTo(new List<DateTime> { new(2002, 4, 6), new(2008, 10, 12) });

        var dateList = reader.GetFieldValue<List<DateOnly>>(0);
        dateList.Should().BeEquivalentTo(new List<DateOnly> { new(2002, 4, 6), new(2008, 10, 12) });

        var nullableList = reader.GetFieldValue<List<DateTime?>>(0);
        nullableList.Should().BeEquivalentTo(new List<DateTime> { new(2002, 4, 6), new(2008, 10, 12) });
    }

    [Fact]
    public void ReadListOfTimes()
    {
        Command.CommandText = "SELECT [Time '12:14:16', Time '18:10:12']";

        using var reader = Command.ExecuteReader();
        reader.Read();

        var list = reader.GetFieldValue<List<TimeOnly>>(0);
        list.Should().BeEquivalentTo(new List<TimeOnly> { new(12, 14, 16), new(18, 10, 12) });
    }

    [Fact]
    public void ReadListOfTimesWithNull()
    {
        Command.CommandText = "SELECT [Time '12:14:16', Time '18:10:12', NULL]";

        using var reader = Command.ExecuteReader();
        reader.Read();

        reader.Invoking(r => r.GetFieldValue<List<TimeOnly>>(0)).Should().Throw<InvalidCastException>();
    }

    [Fact]
    public void ReadListWithDapper()
    {
        Command.CommandText = "CREATE TYPE mood AS ENUM ('sad', 'ok', 'happy');";
        Command.ExecuteNonQuery();

        var person = Connection.QueryFirst<Person>("SELECT [1, 2, 3] as Ids, 'happy' as Mood");

        person.Ids.Should().BeEquivalentTo(new List<int> { 1, 2, 3 });
        person.Mood.Should().Be(DuckDBDataReaderEnumTests.Mood.Happy);
    }

    [Fact]
    public void ReadListAsEveryNumericType()
    {
        Command.CommandText = "SELECT [1, 2, 3];";
        using var reader = Command.ExecuteReader();
        reader.Read();

        TestReadValueAs<byte>();
        TestReadValueAs<sbyte>();
        TestReadValueAs<ushort>();
        TestReadValueAs<short>();
        TestReadValueAs<uint>();
        TestReadValueAs<int>();
        TestReadValueAs<ulong>();
        TestReadValueAs<long>();

        void TestReadValueAs<T>()
        {
            var list = reader.GetFieldValue<List<T>>(0);
            list.Should().BeEquivalentTo(new List<long> { 1, 2, 3 });
        }
    }

    [Fact]
    public void ReadListWithLargeValuesAsEveryNumericTypeThrowsException()
    {
        Command.CommandText = $"SELECT [{long.MaxValue - 1}, {long.MaxValue}];";
        using var reader = Command.ExecuteReader();
        reader.Read();

        TestReadValueAs<byte>();
        TestReadValueAs<sbyte>();
        TestReadValueAs<ushort>();
        TestReadValueAs<short>();
        TestReadValueAs<uint>();
        TestReadValueAs<int>();

        void TestReadValueAs<T>()
        {
            reader.Invoking(dataReader => dataReader.GetFieldValue<List<T>>(0)).Should().Throw<InvalidCastException>();
        }
    }

    [Fact]
    public void GetEmptyListType()
    {
        Command.CommandText = "CREATE TABLE embeddings(embedding FLOAT[20]);";
        Command.ExecuteNonQuery();

        Command.CommandText = "SELECT embedding FROM embeddings";

        using var reader = Command.ExecuteReader();
        var type = reader.GetFieldType(0);

        type.Should().Be(typeof(List<float>));
    }

    [Fact]
    public void ReadListAsArray()
    {
        Command.CommandText = "SELECT [1, 2, 3], [1::BIGINT, NULL, 3::BIGINT], ['11111111-2222-3333-4444-555555555555'::UUID], ['a', NULL], [[1, 2], [3]];";
        using var reader = Command.ExecuteReader();
        reader.Read();

        reader.GetFieldValue<int[]>(0).Should().Equal(1, 2, 3);
        reader.GetFieldValue<long[]>(0).Should().Equal(1L, 2L, 3L);
        reader.GetFieldValue<long?[]>(1).Should().Equal(1L, null, 3L);
        reader.Invoking(current => current.GetFieldValue<long[]>(1)).Should().Throw<InvalidCastException>();
        reader.GetFieldValue<Guid[]>(2).Should().Equal(Guid.Parse("11111111-2222-3333-4444-555555555555"));
        reader.GetFieldValue<string?[]>(3).Should().Equal("a", null);
        reader.GetFieldValue<int[][]>(4).Should().BeEquivalentTo(new[] { new[] { 1, 2 }, new[] { 3 } }, options => options.WithStrictOrdering());
        reader.GetFieldValue<List<int[]>>(4).Should().BeEquivalentTo(new List<int[]> { new[] { 1, 2 }, new[] { 3 } }, options => options.WithStrictOrdering());
    }

    [Fact]
    public void ReadListAsMultiDimensionalArrayThrows()
    {
        Command.CommandText = "SELECT [1, 2];";
        using var reader = Command.ExecuteReader();
        reader.Read();

        reader.Invoking(current => current.GetFieldValue<int[,]>(0)).Should().Throw<InvalidCastException>();
    }

    [Fact]
    public void ReadFixedSizeArrayAsArray()
    {
        Command.CommandText = "SELECT [1.5, 2.5, NULL]::DOUBLE[3];";
        using var reader = Command.ExecuteReader();
        reader.Read();

        reader.GetFieldValue<double?[]>(0).Should().Equal(1.5, 2.5, null);
        reader.Invoking(current => current.GetFieldValue<double[]>(0)).Should().Throw<InvalidCastException>();
    }

    [Fact]
    public void ReadEnumListAsArray()
    {
        Command.CommandText = "CREATE TYPE array_mood AS ENUM ('sad', 'ok', 'happy');";
        Command.ExecuteNonQuery();

        Command.CommandText = "SELECT ['happy', 'sad']::array_mood[], ['ok', NULL]::array_mood[];";
        using var reader = Command.ExecuteReader();
        reader.Read();

        reader.GetFieldValue<DuckDBDataReaderEnumTests.Mood[]>(0).Should().Equal(DuckDBDataReaderEnumTests.Mood.Happy, DuckDBDataReaderEnumTests.Mood.Sad);
        reader.GetFieldValue<DuckDBDataReaderEnumTests.Mood?[]>(1).Should().Equal(DuckDBDataReaderEnumTests.Mood.Ok, null);
    }

    class Person
    {
        public List<int> Ids { get; set; }
        public DuckDBDataReaderEnumTests.Mood Mood { get; set; }
    }
}
