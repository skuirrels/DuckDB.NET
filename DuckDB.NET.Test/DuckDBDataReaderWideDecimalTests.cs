using System.Globalization;

namespace DuckDB.NET.Test;

// A DECIMAL of more than 18 digits is stored as a HUGEINT and read through the wide path of DecimalVectorDataReader.
public class DuckDBDataReaderWideDecimalTests(DuckDBDatabaseFixture db) : DuckDBTestBase(db)
{
    [Theory]
    [InlineData("1.5", "1.500000000000")]
    [InlineData("-1.5", "-1.500000000000")]
    [InlineData("0", "0.000000000000")]
    [InlineData("1234567890123456.123456789012", "1234567890123456.123456789012")]
    [InlineData("-1234567890123456.123456789012", "-1234567890123456.123456789012")]
    [InlineData("9999999999999999.999999999999", "9999999999999999.999999999999")]
    [InlineData("0.000000000001", "0.000000000001")]
    public void Decimal28_12ReadsValueWithColumnScale(string literal, string expected)
    {
        var value = ReadSingle($"SELECT {literal}::DECIMAL(28, 12)");

        value.Should().Be(decimal.Parse(expected, CultureInfo.InvariantCulture));
        value.Scale.Should().Be(12);
        value.ToString(CultureInfo.InvariantCulture).Should().Be(expected);
    }

    [Theory]
    [InlineData("1.5", "1.5000000000")]
    [InlineData("-1.5", "-1.5000000000")]
    [InlineData("0", "0.0000000000")]
    [InlineData("123456789012345678.1234567890", "123456789012345678.1234567890")]
    [InlineData("-123456789012345678.1234567890", "-123456789012345678.1234567890")]
    public void Decimal38_10ReadsValueWithColumnScale(string literal, string expected)
    {
        var value = ReadSingle($"SELECT {literal}::DECIMAL(38, 10)");

        value.Should().Be(decimal.Parse(expected, CultureInfo.InvariantCulture));
        value.Scale.Should().Be(10);
        value.ToString(CultureInfo.InvariantCulture).Should().Be(expected);
    }

    [Theory]
    [InlineData(28, 12)]
    [InlineData(38, 0)]
    [InlineData(38, 10)]
    public void NullReadsAsDbNull(int precision, int scale)
    {
        Command.CommandText = $"SELECT NULL::DECIMAL({precision}, {scale}) AS value, -125::DECIMAL({precision}, {scale}) AS other";
        using var reader = Command.ExecuteReader();
        reader.Read().Should().BeTrue();

        reader.IsDBNull(0).Should().BeTrue();
        reader.GetValue(0).Should().Be(DBNull.Value);
        reader.GetFieldValue<decimal?>(0).Should().BeNull();
        reader.Invoking(r => r.GetDecimal(0)).Should().Throw<InvalidCastException>();

        reader.IsDBNull(1).Should().BeFalse();
        reader.GetDecimal(1).Should().Be(-125m);
        reader.GetValue(1).Should().Be(-125m);
        reader.GetFieldValue<decimal?>(1).Should().Be(-125m);
    }

    [Fact]
    public void LargestNinetySixBitValueReadsExactly()
    {
        ReadSingle("SELECT 79228162514264337593543950335::DECIMAL(38, 0)").Should().Be(decimal.MaxValue);
        ReadSingle("SELECT -79228162514264337593543950335::DECIMAL(38, 0)").Should().Be(decimal.MinValue);
        ReadSingle("SELECT 7922816251426433759.3543950335::DECIMAL(38, 10)")
            .Should().Be(new decimal(-1, -1, -1, false, 10));
        ReadSingle("SELECT -7.9228162514264337593543950335::DECIMAL(38, 28)")
            .Should().Be(new decimal(-1, -1, -1, true, 28));
    }

    [Theory]
    [InlineData("7922816251426433759.3543950336", 38, 10)]
    [InlineData("-7922816251426433759.3543950336", 38, 10)]
    [InlineData("7922816251426433759.3543950337", 38, 10)]
    [InlineData("7.9228162514264337593543950336", 38, 28)]
    [InlineData("-7.9228162514264337593543950336", 38, 28)]
    [InlineData("9999999999999999999999999999.9999999999", 38, 10)]
    public void ValueJustBeyondNinetySixBitsMatchesPreviousRead(string literal, int precision, int scale)
    {
        var value = ReadSingle($"SELECT {literal}::DECIMAL({precision}, {scale})");

        value.Should().Be(PreviousRead(ParseUnscaled(literal, scale), scale));
        ((double)value).Should().BeApproximately(double.Parse(literal, CultureInfo.InvariantCulture), Math.Abs(double.Parse(literal, CultureInfo.InvariantCulture)) * 1e-15);
    }

    [Theory]
    [InlineData("1.123456789012345678901234567890", 38, 30)]
    [InlineData("-1.123456789012345678901234567890", 38, 30)]
    [InlineData("0.1234567890123456789012345678901234567", 38, 37)]
    [InlineData("-0.0000000000000000000000000000000000001", 38, 37)]
    [InlineData("0", 38, 37)]
    [InlineData("12345678.123456789012345678901234567890", 38, 30)]
    public void ScaleAboveTwentyEightMatchesPreviousRead(string literal, int precision, int scale)
    {
        var value = ReadSingle($"SELECT {literal}::DECIMAL({precision}, {scale})");

        value.Should().Be(PreviousRead(ParseUnscaled(literal, scale), scale));
        ((double)value).Should().BeApproximately(double.Parse(literal, CultureInfo.InvariantCulture), 1e-15 * Math.Max(1, Math.Abs(double.Parse(literal, CultureInfo.InvariantCulture))));
    }

    [Theory]
    [InlineData("79228162514264337593543950336", 38, 0)]
    [InlineData("-79228162514264337593543950336", 38, 0)]
    [InlineData("99999999999999999999999999999999999999", 38, 0)]
    [InlineData("-99999999999999999999999999999999999999", 38, 0)]
    [InlineData("9999999999999999999999999999999999.9999", 38, 4)]
    public void ValueBeyondSystemDecimalThrowsOverflowException(string literal, int precision, int scale)
    {
        Command.CommandText = $"SELECT {literal}::DECIMAL({precision}, {scale}) AS big_value";
        using var reader = Command.ExecuteReader();
        reader.Read().Should().BeTrue();

        reader.Invoking(r => r.GetDecimal(0)).Should().Throw<OverflowException>()
            .WithMessage("*big_value*System.Decimal*")
            .WithInnerException<OverflowException>();
        reader.Invoking(r => r.GetValue(0)).Should().Throw<OverflowException>();
    }

    [Theory]
    [InlineData(19, 4)]
    [InlineData(28, 12)]
    [InlineData(38, 0)]
    [InlineData(38, 10)]
    [InlineData(38, 20)]
    [InlineData(38, 28)]
    [InlineData(38, 30)]
    [InlineData(38, 37)]
    public void ManyValuesMatchPreviousRead(int precision, int scale)
    {
        const int count = 5000;
        var random = new Random(precision * 100 + scale);
        var expected = new List<BigInteger?>(count);
        var literals = new StringBuilder();

        // The integer part is kept within 28 digits, so every value is within the range of System.Decimal.
        var maxDigits = Math.Min(precision, scale + 28);

        for (var i = 0; i < count; i++)
        {
            if (i > 0) literals.Append(", ");

            if (i % 97 == 0)
            {
                expected.Add(null);
                literals.Append('(').Append(i).Append(", NULL)");
                continue;
            }

            var unscaled = RandomUnscaled(random, maxDigits);
            expected.Add(unscaled);
            literals.Append('(').Append(i).Append(", '").Append(FormatUnscaled(unscaled, scale)).Append("')");
        }

        var table = $"wide_decimal_{precision}_{scale}";
        Command.CommandText = $"CREATE OR REPLACE TABLE {table} (id INTEGER, value DECIMAL({precision}, {scale}))";
        Command.ExecuteNonQuery();
        Command.CommandText = $"INSERT INTO {table} SELECT id, v::DECIMAL({precision}, {scale}) FROM (VALUES {literals}) t(id, v)";
        Command.ExecuteNonQuery();

        Command.CommandText = $"SELECT value FROM {table} ORDER BY id";
        using var reader = Command.ExecuteReader();
        var row = 0;

        while (reader.Read())
        {
            if (expected[row] is { } unscaled)
            {
                var value = reader.GetDecimal(0);
                value.Should().Be(PreviousRead(unscaled, scale), "row {0} holds {1}", row, FormatUnscaled(unscaled, scale));
                reader.GetFieldValue<decimal>(0).Should().Be(value);
                reader.GetValue(0).Should().Be(value);

                if (scale <= 28 && BigInteger.Abs(unscaled) <= MaxNinetySixBits)
                {
                    // Built from its digits and the scale of the column: the same digits, nothing lost.
                    value.Scale.Should().Be((byte)scale);
                    value.ToString(CultureInfo.InvariantCulture).Should().Be(FormatUnscaled(unscaled, scale));
                }
            }
            else
            {
                reader.IsDBNull(0).Should().BeTrue();
            }

            row++;
        }

        row.Should().Be(count);
    }

    private static readonly BigInteger MaxNinetySixBits = (BigInteger.One << 96) - 1;

    private decimal ReadSingle(string sql)
    {
        Command.CommandText = sql;
        using var reader = Command.ExecuteReader();
        reader.Read().Should().BeTrue();

        var value = reader.GetDecimal(0);
        reader.GetFieldValue<decimal>(0).Should().Be(value);
        reader.GetValue(0).Should().Be(value);
        return value;
    }

    // The read of a wide DECIMAL up to 1.5.7: a BigInteger divided by the power of ten of the scale.
    private static decimal PreviousRead(BigInteger unscaled, int scale)
    {
        var result = (decimal)BigInteger.DivRem(unscaled, BigInteger.Pow(10, scale), out var remainder);

        if (scale <= 28)
        {
            result += decimal.Divide((decimal)remainder, PowerOfTen(scale));
        }
        else
        {
            var shiftedRemainder = remainder / BigInteger.Pow(10, scale - 28);
            result += (decimal)shiftedRemainder / PowerOfTen(28);
        }

        return result;
    }

    private static decimal PowerOfTen(int exponent)
    {
        var result = 1m;
        for (var i = 0; i < exponent; i++) result *= 10;
        return result;
    }

    private static BigInteger RandomUnscaled(Random random, int maxDigits)
    {
        var digits = random.Next(1, maxDigits + 1);
        var text = new StringBuilder(digits);
        text.Append((char)('1' + random.Next(9)));
        for (var i = 1; i < digits; i++) text.Append((char)('0' + random.Next(10)));

        var value = BigInteger.Parse(text.ToString(), CultureInfo.InvariantCulture);
        return random.Next(2) == 0 ? value : -value;
    }

    private static BigInteger ParseUnscaled(string literal, int scale)
    {
        var negative = literal.StartsWith('-');
        var parts = literal.TrimStart('-').Split('.');
        var fraction = parts.Length > 1 ? parts[1] : "";
        var value = BigInteger.Parse(parts[0] + fraction.PadRight(scale, '0'), CultureInfo.InvariantCulture);
        return negative ? -value : value;
    }

    private static string FormatUnscaled(BigInteger unscaled, int scale)
    {
        var digits = BigInteger.Abs(unscaled).ToString(CultureInfo.InvariantCulture).PadLeft(scale + 1, '0');
        var text = scale == 0 ? digits : digits[..^scale] + "." + digits[^scale..];
        return unscaled.Sign < 0 ? "-" + text : text;
    }
}
