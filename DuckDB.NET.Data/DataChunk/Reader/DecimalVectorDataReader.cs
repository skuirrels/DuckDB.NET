using System.Runtime.CompilerServices;

namespace DuckDB.NET.Data.DataChunk.Reader;

internal sealed class DecimalVectorDataReader : VectorDataReaderBase
{
    private readonly Int128 remainderShift;
    private readonly DuckDBType decimalType;

    internal unsafe DecimalVectorDataReader(IntPtr vector, void* dataPointer, ulong* validityMaskPointer, DuckDBType columnType, string columnName) : base(dataPointer, validityMaskPointer, columnType, columnName)
    {
        using var logicalType = NativeMethods.Vectors.DuckDBVectorGetColumnType(vector);
        Scale = NativeMethods.LogicalType.DuckDBDecimalScale(logicalType);
        Precision = NativeMethods.LogicalType.DuckDBDecimalWidth(logicalType);
        decimalType = NativeMethods.LogicalType.DuckDBDecimalInternalType(logicalType);

        // SmallInt/Integer/BigInt paths have scale ≤ 18, always within range.
        if (Scale > DecimalExtensions.MaxDecimalScale)
        {
            // Scale > 28: precompute the shift divisor for truncating the remainder to decimal range.
            remainderShift = DecimalExtensions.Int128PowersOfTen[Scale - DecimalExtensions.MaxDecimalScale];
        }
    }

    internal byte Scale { get; }

    internal byte Precision { get; }

    protected override T GetValidValue<T>(ulong offset)
    {
        if (DuckDBType != DuckDBType.Decimal)
        {
            return base.GetValidValue<T>(offset);
        }

        var value = GetDecimal(offset);
        return (T)(object)value; //JIT will optimize the casts at least for not nullable T
    }

    internal override object GetValue(ulong offset, Type targetType)
    {
        if (DuckDBType != DuckDBType.Decimal)
        {
            return base.GetValue(offset, targetType);
        }

        return GetDecimal(offset);
    }

    private decimal GetDecimal(ulong offset)
    {
        switch (decimalType)
        {
            case DuckDBType.SmallInt:
                {
                    var raw = GetFieldData<short>(offset);
                    return new decimal(Math.Abs(raw), 0, 0, raw < 0, Scale);
                }
            case DuckDBType.Integer:
                {
                    var raw = GetFieldData<int>(offset);
                    return new decimal(Math.Abs(raw), 0, 0, raw < 0, Scale);
                }
            case DuckDBType.BigInt:
                {
                    var raw = GetFieldData<long>(offset);
                    var abs = (ulong)Math.Abs(raw);
                    return new decimal((int)abs, (int)(abs >> 32), 0, raw < 0, Scale);
                }
            case DuckDBType.HugeInt:
                return GetWideDecimal(offset);
            default: throw new DuckDBException($"Invalid storage type {decimalType} ({(int)decimalType}) for decimal column {ColumnName}");
        }
    }

    // A DECIMAL of more than 18 digits, which DuckDB stores as a HUGEINT. A method of its own, so that GetDecimal keeps
    // the small frame of the three smaller sizes. A value that fits the 96 bits of a decimal, with a scale a decimal
    // can hold, is built like them: from its digits and the scale, with no division, so it keeps the scale of the
    // column (1.500000000000 from a DECIMAL(28,12), 1.5 before 1.5.8).
    private decimal GetWideDecimal(ulong offset)
    {
        var raw = ToInt128(GetFieldData<DuckDBHugeInt>(offset));
        var abs = (UInt128)Int128.Abs(raw);

        if (abs >> 96 == 0 && Scale <= DecimalExtensions.MaxDecimalScale)
        {
            return new decimal((int)(uint)abs, (int)(uint)(abs >> 32), (int)(uint)(abs >> 64), raw < 0, Scale);
        }

        return DivideWideDecimal(raw);
    }

    // A value beyond the 96 bits of a decimal, or a scale above 28. Not inlined: the division and the try block need a
    // large stack frame, which would otherwise be set up and cleared for every wide value.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private decimal DivideWideDecimal(Int128 raw)
    {
        // Dividing an Int128 allocates nothing; a BigInteger allocates for the value, the quotient and the remainder.
        var (quotient, remainder) = Int128.DivRem(raw, DecimalExtensions.Int128PowersOfTen[Scale]);

        try
        {
            var result = (decimal)quotient;

            if (Scale <= DecimalExtensions.MaxDecimalScale)
            {
                result += decimal.Divide((decimal)remainder, DecimalExtensions.PowersOfTen[Scale]);
            }
            else
            {
                // Scale > 28: remainder can exceed decimal range.
                // Shift it down to fit, losing digits beyond decimal's 28-29 digit precision.
                var shiftedRemainder = remainder / remainderShift;
                result += (decimal)shiftedRemainder / DecimalExtensions.PowersOfTen[DecimalExtensions.MaxDecimalScale];
            }

            return result;
        }
        catch (OverflowException exception)
        {
            throw new OverflowException($"Value in column {ColumnName} exceeds the range of System.Decimal. Cast it to VARCHAR or DOUBLE in the query to read it.", exception);
        }
    }

    // A HUGEINT is a 128-bit integer, which is what Int128 is: the two halves are its two halves.
    private static Int128 ToInt128(DuckDBHugeInt value) => new((ulong)value.Upper, value.Lower);
}
