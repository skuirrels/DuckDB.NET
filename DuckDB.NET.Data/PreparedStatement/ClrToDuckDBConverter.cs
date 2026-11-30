using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace DuckDB.NET.Data.PreparedStatement;

internal static class ClrToDuckDBConverter
{
    // Weak keys, so caching a reader does not keep types from collectible assemblies alive.
    private static readonly ConditionalWeakTable<Type, Func<object, MapEntry[]>?> MapEntryReaders = new();
    private static readonly MethodInfo DictionaryEntriesMethod =
        typeof(ClrToDuckDBConverter).GetMethod(nameof(GetDictionaryEntries), BindingFlags.Static | BindingFlags.NonPublic)!;

    private static readonly Dictionary<DbType, Func<object, DuckDBValue>> ValueCreators = new()
    {
        { DbType.Guid, value => NativeMethods.Value.DuckDBCreateUuid(((Guid)value).ToHugeInt(false)) },
        { DbType.Currency, value => DecimalToDuckDBValue((decimal)value) },
        { DbType.Boolean, value => NativeMethods.Value.DuckDBCreateBool((bool)value) },
        { DbType.SByte, value => NativeMethods.Value.DuckDBCreateInt8((sbyte)value) },
        { DbType.Int16, value => NativeMethods.Value.DuckDBCreateInt16((short)value) },
        { DbType.Int32, value => NativeMethods.Value.DuckDBCreateInt32((int)value) },
        { DbType.Int64, value => NativeMethods.Value.DuckDBCreateInt64((long)value) },
        { DbType.Byte, value => NativeMethods.Value.DuckDBCreateUInt8((byte)value) },
        { DbType.UInt16, value => NativeMethods.Value.DuckDBCreateUInt16((ushort)value) },
        { DbType.UInt32, value => NativeMethods.Value.DuckDBCreateUInt32((uint)value) },
        { DbType.UInt64, value => NativeMethods.Value.DuckDBCreateUInt64((ulong)value) },
        { DbType.Single, value => NativeMethods.Value.DuckDBCreateFloat((float)value) },
        { DbType.Double, value => NativeMethods.Value.DuckDBCreateDouble((double)value) },
        { DbType.String, value => NativeMethods.Value.DuckDBCreateVarchar((string?)value) },
        { DbType.VarNumeric, value => NativeMethods.Value.DuckDBCreateHugeInt(new((BigInteger)value)) },
        { DbType.Binary, value =>
            {
                var bytes = (byte[])value;
                return NativeMethods.Value.DuckDBCreateBlob(bytes, bytes.Length);
            }
        },
        { DbType.Date, value =>
            {
                var date = (value is DateOnly dateOnly ? (DuckDBDateOnly)dateOnly : (DuckDBDateOnly)value).ToDuckDBDate();
                return NativeMethods.Value.DuckDBCreateDate(date);
            }
        },
        { DbType.Time, value =>
            {
                var time = NativeMethods.DateTimeHelpers.DuckDBToTime(value is TimeOnly timeOnly ? (DuckDBTimeOnly)timeOnly : (DuckDBTimeOnly)value);
                return NativeMethods.Value.DuckDBCreateTime(time);
            }
        },
        { DbType.DateTime, value =>
            {
                var dateTime = (value is DateTime dt ? (DuckDBTimestamp)dt : (DuckDBTimestamp)value).ToDuckDBTimestampStruct();
                return NativeMethods.Value.DuckDBCreateTimestamp(dateTime);
            }
        },
        { DbType.DateTimeOffset, value => NativeMethods.Value.DuckDBCreateTimestampTz(((DateTimeOffset)value).ToTimestampStruct()) },
    };

    public static DuckDBValue ToDuckDBValue(this object? item, DuckDBLogicalType logicalType, DuckDBType duckDBType, DbType dbType)
    {
        if (item.IsNull())
        {
            return NativeMethods.Value.DuckDBCreateNullValue();
        }

        return (duckDBType, item) switch
        {
            (DuckDBType.Boolean, bool value) => NativeMethods.Value.DuckDBCreateBool(value),

            (DuckDBType.TinyInt, _) => TryConvertTo(item, out sbyte result) ? NativeMethods.Value.DuckDBCreateInt8(result) : NativeMethods.Value.DuckDBCreateVarchar(item.ToString()),
            (DuckDBType.SmallInt, _) => TryConvertTo(item, out short result) ? NativeMethods.Value.DuckDBCreateInt16(result) : NativeMethods.Value.DuckDBCreateVarchar(item.ToString()),
            (DuckDBType.Integer, _) => TryConvertTo(item, out int result) ? NativeMethods.Value.DuckDBCreateInt32(result) : NativeMethods.Value.DuckDBCreateVarchar(item.ToString()),
            (DuckDBType.BigInt, _) => TryConvertTo(item, out long result) ? NativeMethods.Value.DuckDBCreateInt64(result) : NativeMethods.Value.DuckDBCreateVarchar(item.ToString()),

            (DuckDBType.UnsignedTinyInt, _) => TryConvertTo(item, out byte result) ? NativeMethods.Value.DuckDBCreateUInt8(result) : NativeMethods.Value.DuckDBCreateVarchar(item.ToString()),
            (DuckDBType.UnsignedSmallInt, _) => TryConvertTo(item, out ushort result) ? NativeMethods.Value.DuckDBCreateUInt16(result) : NativeMethods.Value.DuckDBCreateVarchar(item.ToString()),
            (DuckDBType.UnsignedInteger, _) => TryConvertTo(item, out uint result) ? NativeMethods.Value.DuckDBCreateUInt32(result) : NativeMethods.Value.DuckDBCreateVarchar(item.ToString()),
            (DuckDBType.UnsignedBigInt, _) => TryConvertTo(item, out ulong result) ? NativeMethods.Value.DuckDBCreateUInt64(result) : NativeMethods.Value.DuckDBCreateVarchar(item.ToString()),

            (DuckDBType.Float, float value) => NativeMethods.Value.DuckDBCreateFloat(value),
            (DuckDBType.Double, double value) => NativeMethods.Value.DuckDBCreateDouble(value),

            (DuckDBType.Decimal, decimal value) => DecimalToDuckDBValue(value),
            (DuckDBType.HugeInt, BigInteger value) => NativeMethods.Value.DuckDBCreateHugeInt(new DuckDBHugeInt(value)),

            (DuckDBType.Varchar, string value) => NativeMethods.Value.DuckDBCreateVarchar(value),
            (DuckDBType.Uuid, Guid value) => NativeMethods.Value.DuckDBCreateUuid(value.ToHugeInt(false)),

            (DuckDBType.Timestamp, DateTime value) => NativeMethods.Value.DuckDBCreateTimestamp(value.ToTimestampStruct(duckDBType)),
            (DuckDBType.TimestampS, DateTime value) => NativeMethods.Value.DuckDBCreateTimestampS(value.ToTimestampStruct(duckDBType)),
            (DuckDBType.TimestampMs, DateTime value) => NativeMethods.Value.DuckDBCreateTimestampMs(value.ToTimestampStruct(duckDBType)),
            (DuckDBType.TimestampNs, DateTime value) => NativeMethods.Value.DuckDBCreateTimestampNs(value.ToTimestampStruct(duckDBType)),
            (DuckDBType.TimestampTz, DateTime value) => NativeMethods.Value.DuckDBCreateTimestampTz(value.ToTimestampStruct(duckDBType)),
            (DuckDBType.TimestampTz, DateTimeOffset value) => NativeMethods.Value.DuckDBCreateTimestampTz(value.ToTimestampStruct()),
            (DuckDBType.Interval, TimeSpan value) => NativeMethods.Value.DuckDBCreateInterval(value),
            (DuckDBType.Date, DateTime value) => NativeMethods.Value.DuckDBCreateDate(((DuckDBDateOnly)value).ToDuckDBDate()),
            (DuckDBType.Date, DuckDBDateOnly value) => NativeMethods.Value.DuckDBCreateDate(value.ToDuckDBDate()),
            (DuckDBType.Time, DateTime value) => NativeMethods.Value.DuckDBCreateTime(NativeMethods.DateTimeHelpers.DuckDBToTime((DuckDBTimeOnly)value)),
            (DuckDBType.Time, DuckDBTimeOnly value) => NativeMethods.Value.DuckDBCreateTime(NativeMethods.DateTimeHelpers.DuckDBToTime(value)),
            (DuckDBType.Date, DateOnly value) => NativeMethods.Value.DuckDBCreateDate(((DuckDBDateOnly)value).ToDuckDBDate()),
            (DuckDBType.Time, TimeOnly value) => NativeMethods.Value.DuckDBCreateTime(NativeMethods.DateTimeHelpers.DuckDBToTime(value)),
            (DuckDBType.TimeTz, DateTimeOffset value) => NativeMethods.Value.DuckDBCreateTimeTz(value.ToTimeTzStruct()),
            (DuckDBType.Blob, byte[] value) => NativeMethods.Value.DuckDBCreateBlob(value, value.Length),
            // Dictionaries are collections too, so they must be matched before the LIST and ARRAY cases.
            (DuckDBType.Map, _) when TryGetMapEntries(item, out var entries) => CreateMapValue(logicalType, entries, dbType),
            // Without a MAP target type (for example an inferred parameter), infer MAP(K, V) from a generic dictionary.
            (_, _) when TryGetGenericMapEntries(item, out var entries) => CreateMapFromClrType(item.GetType(), entries, dbType),
            (DuckDBType.List, ICollection value) => CreateCollectionValue(logicalType, value, true, dbType),
            (DuckDBType.Array, ICollection value) => CreateCollectionValue(logicalType, value, false, dbType),
            (_, ICollection value) when item is not byte[] => CreateListFromClrType(value, dbType),
            _ when ValueCreators.TryGetValue(dbType, out var converter) => converter(item),
            _ => NativeMethods.Value.DuckDBCreateVarchar(item.ToString())
        };
    }

    public static bool TryBindScalarValue(this object? item, DuckDBPreparedStatement statement, long index, DuckDBType duckDBType, DbType dbType, out DuckDBState result)
    {
        if (item.IsNull())
        {
            result = NativeMethods.PreparedStatements.DuckDBBindNull(statement, index);
            return true;
        }

        switch (duckDBType, item)
        {
            case (DuckDBType.Boolean, bool booleanValue):
                result = NativeMethods.PreparedStatements.DuckDBBindBoolean(statement, index, booleanValue);
                return true;

            case (DuckDBType.TinyInt, _):
                result = TryConvertTo(item, out sbyte int8Value)
                    ? NativeMethods.PreparedStatements.DuckDBBindInt8(statement, index, int8Value)
                    : NativeMethods.PreparedStatements.DuckDBBindVarchar(statement, index, item.ToString()!);
                return true;
            case (DuckDBType.SmallInt, _):
                result = TryConvertTo(item, out short int16Value)
                    ? NativeMethods.PreparedStatements.DuckDBBindInt16(statement, index, int16Value)
                    : NativeMethods.PreparedStatements.DuckDBBindVarchar(statement, index, item.ToString()!);
                return true;
            case (DuckDBType.Integer, _):
                result = TryConvertTo(item, out int int32Value)
                    ? NativeMethods.PreparedStatements.DuckDBBindInt32(statement, index, int32Value)
                    : NativeMethods.PreparedStatements.DuckDBBindVarchar(statement, index, item.ToString()!);
                return true;
            case (DuckDBType.BigInt, _):
                result = TryConvertTo(item, out long int64Value)
                    ? NativeMethods.PreparedStatements.DuckDBBindInt64(statement, index, int64Value)
                    : NativeMethods.PreparedStatements.DuckDBBindVarchar(statement, index, item.ToString()!);
                return true;

            case (DuckDBType.UnsignedTinyInt, _):
                result = TryConvertTo(item, out byte uint8Value)
                    ? NativeMethods.PreparedStatements.DuckDBBindUInt8(statement, index, uint8Value)
                    : NativeMethods.PreparedStatements.DuckDBBindVarchar(statement, index, item.ToString()!);
                return true;
            case (DuckDBType.UnsignedSmallInt, _):
                result = TryConvertTo(item, out ushort uint16Value)
                    ? NativeMethods.PreparedStatements.DuckDBBindUInt16(statement, index, uint16Value)
                    : NativeMethods.PreparedStatements.DuckDBBindVarchar(statement, index, item.ToString()!);
                return true;
            case (DuckDBType.UnsignedInteger, _):
                result = TryConvertTo(item, out uint uint32Value)
                    ? NativeMethods.PreparedStatements.DuckDBBindUInt32(statement, index, uint32Value)
                    : NativeMethods.PreparedStatements.DuckDBBindVarchar(statement, index, item.ToString()!);
                return true;
            case (DuckDBType.UnsignedBigInt, _):
                result = TryConvertTo(item, out ulong uint64Value)
                    ? NativeMethods.PreparedStatements.DuckDBBindUInt64(statement, index, uint64Value)
                    : NativeMethods.PreparedStatements.DuckDBBindVarchar(statement, index, item.ToString()!);
                return true;

            case (DuckDBType.Float, float floatValue):
                result = NativeMethods.PreparedStatements.DuckDBBindFloat(statement, index, floatValue);
                return true;
            case (DuckDBType.Double, double doubleValue):
                result = NativeMethods.PreparedStatements.DuckDBBindDouble(statement, index, doubleValue);
                return true;
            case (DuckDBType.Decimal, decimal decimalValue):
                result = NativeMethods.PreparedStatements.DuckDBBindDecimal(statement, index, ToDuckDBDecimal(decimalValue));
                return true;
            case (DuckDBType.HugeInt, BigInteger hugeIntValue):
                result = NativeMethods.PreparedStatements.DuckDBBindHugeInt(statement, index, new DuckDBHugeInt(hugeIntValue));
                return true;

            case (DuckDBType.Varchar, string stringValue):
                result = NativeMethods.PreparedStatements.DuckDBBindVarchar(statement, index, stringValue);
                return true;
            case (DuckDBType.Timestamp, DateTime timestampValue):
                result = NativeMethods.PreparedStatements.DuckDBBindTimestamp(statement, index, timestampValue.ToTimestampStruct(duckDBType));
                return true;
            case (DuckDBType.TimestampTz, DateTime timestampTzValue):
                result = NativeMethods.PreparedStatements.DuckDBBindTimestampTz(statement, index, timestampTzValue.ToTimestampStruct(duckDBType));
                return true;
            case (DuckDBType.TimestampTz, DateTimeOffset timestampOffsetValue):
                result = NativeMethods.PreparedStatements.DuckDBBindTimestampTz(statement, index, timestampOffsetValue.ToTimestampStruct());
                return true;
            case (DuckDBType.Interval, TimeSpan intervalValue):
                result = NativeMethods.PreparedStatements.DuckDBBindInterval(statement, index, intervalValue);
                return true;
            case (DuckDBType.Date, DateTime dateTimeValue):
                result = NativeMethods.PreparedStatements.DuckDBBindDate(statement, index, ((DuckDBDateOnly)dateTimeValue).ToDuckDBDate());
                return true;
            case (DuckDBType.Date, DuckDBDateOnly duckDBDateValue):
                result = NativeMethods.PreparedStatements.DuckDBBindDate(statement, index, duckDBDateValue.ToDuckDBDate());
                return true;
            case (DuckDBType.Date, DateOnly dateOnlyValue):
                result = NativeMethods.PreparedStatements.DuckDBBindDate(statement, index, ((DuckDBDateOnly)dateOnlyValue).ToDuckDBDate());
                return true;
            case (DuckDBType.Time, DateTime timeDateTimeValue):
                result = NativeMethods.PreparedStatements.DuckDBBindTime(statement, index, NativeMethods.DateTimeHelpers.DuckDBToTime((DuckDBTimeOnly)timeDateTimeValue));
                return true;
            case (DuckDBType.Time, DuckDBTimeOnly duckDBTimeValue):
                result = NativeMethods.PreparedStatements.DuckDBBindTime(statement, index, NativeMethods.DateTimeHelpers.DuckDBToTime(duckDBTimeValue));
                return true;
            case (DuckDBType.Time, TimeOnly timeOnlyValue):
                result = NativeMethods.PreparedStatements.DuckDBBindTime(statement, index, NativeMethods.DateTimeHelpers.DuckDBToTime(timeOnlyValue));
                return true;
            case (DuckDBType.Blob, byte[] blobValue):
                result = NativeMethods.PreparedStatements.DuckDBBindBlob(statement, index, blobValue, blobValue.LongLength);
                return true;
        }

        // These logical types need the exact duckdb_value representation because the scalar C API
        // has no equivalent binder, or because its timestamp unit differs from duckdb_bind_timestamp.
        if (item is Guid ||
            item is DateTime && duckDBType is DuckDBType.TimestampS or DuckDBType.TimestampMs or DuckDBType.TimestampNs ||
            item is DateTimeOffset && duckDBType == DuckDBType.TimeTz ||
            item is ICollection && (item is not byte[] || duckDBType is DuckDBType.List or DuckDBType.Array))
        {
            result = default;
            return false;
        }

        switch (dbType)
        {
            case DbType.Currency:
                result = NativeMethods.PreparedStatements.DuckDBBindDecimal(statement, index, ToDuckDBDecimal((decimal)item));
                return true;
            case DbType.Boolean:
                result = NativeMethods.PreparedStatements.DuckDBBindBoolean(statement, index, (bool)item);
                return true;
            case DbType.SByte:
                result = NativeMethods.PreparedStatements.DuckDBBindInt8(statement, index, (sbyte)item);
                return true;
            case DbType.Int16:
                result = NativeMethods.PreparedStatements.DuckDBBindInt16(statement, index, (short)item);
                return true;
            case DbType.Int32:
                result = NativeMethods.PreparedStatements.DuckDBBindInt32(statement, index, (int)item);
                return true;
            case DbType.Int64:
                result = NativeMethods.PreparedStatements.DuckDBBindInt64(statement, index, (long)item);
                return true;
            case DbType.Byte:
                result = NativeMethods.PreparedStatements.DuckDBBindUInt8(statement, index, (byte)item);
                return true;
            case DbType.UInt16:
                result = NativeMethods.PreparedStatements.DuckDBBindUInt16(statement, index, (ushort)item);
                return true;
            case DbType.UInt32:
                result = NativeMethods.PreparedStatements.DuckDBBindUInt32(statement, index, (uint)item);
                return true;
            case DbType.UInt64:
                result = NativeMethods.PreparedStatements.DuckDBBindUInt64(statement, index, (ulong)item);
                return true;
            case DbType.Single:
                result = NativeMethods.PreparedStatements.DuckDBBindFloat(statement, index, (float)item);
                return true;
            case DbType.Double:
                result = NativeMethods.PreparedStatements.DuckDBBindDouble(statement, index, (double)item);
                return true;
            case DbType.String:
                result = NativeMethods.PreparedStatements.DuckDBBindVarchar(statement, index, (string)item);
                return true;
            case DbType.VarNumeric:
                result = NativeMethods.PreparedStatements.DuckDBBindHugeInt(statement, index, new DuckDBHugeInt((BigInteger)item));
                return true;
            case DbType.Binary:
                var bytes = (byte[])item;
                result = NativeMethods.PreparedStatements.DuckDBBindBlob(statement, index, bytes, bytes.LongLength);
                return true;
            case DbType.Date:
                var date = (item is DateOnly dateOnly ? (DuckDBDateOnly)dateOnly : (DuckDBDateOnly)item).ToDuckDBDate();
                result = NativeMethods.PreparedStatements.DuckDBBindDate(statement, index, date);
                return true;
            case DbType.Time:
                var time = NativeMethods.DateTimeHelpers.DuckDBToTime(item is TimeOnly timeOnly ? (DuckDBTimeOnly)timeOnly : (DuckDBTimeOnly)item);
                result = NativeMethods.PreparedStatements.DuckDBBindTime(statement, index, time);
                return true;
            case DbType.DateTime:
                var timestamp = (item is DateTime dateTime ? (DuckDBTimestamp)dateTime : (DuckDBTimestamp)item).ToDuckDBTimestampStruct();
                result = NativeMethods.PreparedStatements.DuckDBBindTimestamp(statement, index, timestamp);
                return true;
            case DbType.DateTimeOffset:
                result = NativeMethods.PreparedStatements.DuckDBBindTimestampTz(statement, index, ((DateTimeOffset)item).ToTimestampStruct());
                return true;
            default:
                result = default;
                return false;
        }
    }

    internal static bool TryBindTypedScalarValue<T>(
        T item,
        DuckDBPreparedStatement statement,
        long index,
        DuckDBType duckDBType,
        out DuckDBState result)
    {
        if (item is null)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindNull(statement, index);
            return true;
        }

        if (typeof(T) == typeof(bool) && duckDBType == DuckDBType.Boolean)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindBoolean(
                statement, index, Unsafe.As<T, bool>(ref item));
            return true;
        }

        if (typeof(T) == typeof(sbyte) && duckDBType == DuckDBType.TinyInt)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindInt8(
                statement, index, Unsafe.As<T, sbyte>(ref item));
            return true;
        }

        if (typeof(T) == typeof(short) && duckDBType == DuckDBType.SmallInt)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindInt16(
                statement, index, Unsafe.As<T, short>(ref item));
            return true;
        }

        if (typeof(T) == typeof(int) && duckDBType == DuckDBType.Integer)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindInt32(
                statement, index, Unsafe.As<T, int>(ref item));
            return true;
        }

        if (typeof(T) == typeof(long) && duckDBType == DuckDBType.BigInt)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindInt64(
                statement, index, Unsafe.As<T, long>(ref item));
            return true;
        }

        if (typeof(T) == typeof(byte) && duckDBType == DuckDBType.UnsignedTinyInt)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindUInt8(
                statement, index, Unsafe.As<T, byte>(ref item));
            return true;
        }

        if (typeof(T) == typeof(ushort) && duckDBType == DuckDBType.UnsignedSmallInt)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindUInt16(
                statement, index, Unsafe.As<T, ushort>(ref item));
            return true;
        }

        if (typeof(T) == typeof(uint) && duckDBType == DuckDBType.UnsignedInteger)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindUInt32(
                statement, index, Unsafe.As<T, uint>(ref item));
            return true;
        }

        if (typeof(T) == typeof(ulong) && duckDBType == DuckDBType.UnsignedBigInt)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindUInt64(
                statement, index, Unsafe.As<T, ulong>(ref item));
            return true;
        }

        if (typeof(T) == typeof(float) && duckDBType == DuckDBType.Float)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindFloat(
                statement, index, Unsafe.As<T, float>(ref item));
            return true;
        }

        if (typeof(T) == typeof(double) && duckDBType == DuckDBType.Double)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindDouble(
                statement, index, Unsafe.As<T, double>(ref item));
            return true;
        }

        if (typeof(T) == typeof(decimal) && duckDBType == DuckDBType.Decimal)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindDecimal(
                statement, index, ToDuckDBDecimal(Unsafe.As<T, decimal>(ref item)));
            return true;
        }

        if (typeof(T) == typeof(BigInteger) && duckDBType == DuckDBType.HugeInt)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindHugeInt(
                statement, index, new DuckDBHugeInt(Unsafe.As<T, BigInteger>(ref item)));
            return true;
        }

        if (typeof(T) == typeof(string) && duckDBType == DuckDBType.Varchar)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindVarchar(
                statement, index, Unsafe.As<T, string>(ref item));
            return true;
        }

        if (typeof(T) == typeof(DateTime))
        {
            var value = Unsafe.As<T, DateTime>(ref item);
            switch (duckDBType)
            {
                case DuckDBType.Timestamp:
                    result = NativeMethods.PreparedStatements.DuckDBBindTimestamp(
                        statement, index, value.ToTimestampStruct(duckDBType));
                    return true;
                case DuckDBType.TimestampTz:
                    result = NativeMethods.PreparedStatements.DuckDBBindTimestampTz(
                        statement, index, value.ToTimestampStruct(duckDBType));
                    return true;
                case DuckDBType.Date:
                    result = NativeMethods.PreparedStatements.DuckDBBindDate(
                        statement, index, ((DuckDBDateOnly)value).ToDuckDBDate());
                    return true;
                case DuckDBType.Time:
                    result = NativeMethods.PreparedStatements.DuckDBBindTime(
                        statement, index, NativeMethods.DateTimeHelpers.DuckDBToTime((DuckDBTimeOnly)value));
                    return true;
            }
        }

        if (typeof(T) == typeof(DateTimeOffset) && duckDBType == DuckDBType.TimestampTz)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindTimestampTz(
                statement, index, Unsafe.As<T, DateTimeOffset>(ref item).ToTimestampStruct());
            return true;
        }

        if (typeof(T) == typeof(TimeSpan) && duckDBType == DuckDBType.Interval)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindInterval(
                statement, index, Unsafe.As<T, TimeSpan>(ref item));
            return true;
        }

        if (typeof(T) == typeof(DateOnly) && duckDBType == DuckDBType.Date)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindDate(
                statement, index, ((DuckDBDateOnly)Unsafe.As<T, DateOnly>(ref item)).ToDuckDBDate());
            return true;
        }

        if (typeof(T) == typeof(TimeOnly) && duckDBType == DuckDBType.Time)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindTime(
                statement, index,
                NativeMethods.DateTimeHelpers.DuckDBToTime(Unsafe.As<T, TimeOnly>(ref item)));
            return true;
        }

        if (typeof(T) == typeof(DuckDBDateOnly) && duckDBType == DuckDBType.Date)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindDate(
                statement, index, Unsafe.As<T, DuckDBDateOnly>(ref item).ToDuckDBDate());
            return true;
        }

        if (typeof(T) == typeof(DuckDBTimeOnly) && duckDBType == DuckDBType.Time)
        {
            result = NativeMethods.PreparedStatements.DuckDBBindTime(
                statement, index,
                NativeMethods.DateTimeHelpers.DuckDBToTime(Unsafe.As<T, DuckDBTimeOnly>(ref item)));
            return true;
        }

        if (typeof(T) == typeof(byte[]) && duckDBType == DuckDBType.Blob)
        {
            var value = Unsafe.As<T, byte[]>(ref item);
            result = NativeMethods.PreparedStatements.DuckDBBindBlob(
                statement, index, value, value.LongLength);
            return true;
        }

        result = default;
        return false;
    }

    private static bool TryConvertTo<T>(object item, out T result) where T : struct
    {
        try
        {
            if (item is T parsable)
            {
                result = parsable;
                return true;
            }

            result = (T)Convert.ChangeType(item, typeof(T));
            return true;
        }
        catch (Exception)
        {
            result = default;
            return false;
        }
    }

    private static DuckDBValue CreateCollectionValue(DuckDBLogicalType logicalType, ICollection collection, bool isList, DbType dbType)
    {
        using var childType = isList ? NativeMethods.LogicalType.DuckDBListTypeChildType(logicalType) :
                                       NativeMethods.LogicalType.DuckDBArrayTypeChildType(logicalType);

        var values = BuildValues(childType, collection, dbType);

        return isList ? NativeMethods.Value.DuckDBCreateListValue(childType, values, collection.Count)
                      : NativeMethods.Value.DuckDBCreateArrayValue(childType, values, collection.Count);
    }

    private static DuckDBValue CreateListFromClrType(ICollection collection, DbType dbType)
    {
        var elementType = collection.GetType().GetInterface(typeof(IEnumerable<>).Name)?.GetGenericArguments()[0];

        if (elementType == null)
        {
            return NativeMethods.Value.DuckDBCreateVarchar(collection.ToString());
        }

        using var childType = elementType.GetLogicalType();
        var values = BuildValues(childType, collection, dbType);

        return NativeMethods.Value.DuckDBCreateListValue(childType, values, collection.Count);
    }

    private static DuckDBValue[] BuildValues(DuckDBLogicalType childType, ICollection collection, DbType dbType)
    {
        var childDuckDBType = NativeMethods.LogicalType.DuckDBGetTypeId(childType);
        var values = new DuckDBValue[collection.Count];

        var index = 0;
        foreach (var item in collection)
        {
            values[index++] = item.ToDuckDBValue(childType, childDuckDBType, dbType);
        }

        return values;
    }

    private static DuckDBValue CreateMapValue(DuckDBLogicalType mapType, MapEntry[] entries, DbType dbType)
    {
        using var keyType = NativeMethods.LogicalType.DuckDBMapTypeKeyType(mapType);
        using var valueType = NativeMethods.LogicalType.DuckDBMapTypeValueType(mapType);

        var keyDuckDBType = NativeMethods.LogicalType.DuckDBGetTypeId(keyType);
        var valueDuckDBType = NativeMethods.LogicalType.DuckDBGetTypeId(valueType);

        var keys = new DuckDBValue[entries.Length];
        var values = new DuckDBValue[entries.Length];

        try
        {
            for (var index = 0; index < entries.Length; index++)
            {
                var entry = entries[index];

                if (entry.Key.IsNull())
                {
                    throw new ArgumentException("Cannot bind a dictionary with a null key to a MAP parameter. MAP keys must not be NULL.");
                }

                keys[index] = entry.Key.ToDuckDBValue(keyType, keyDuckDBType, dbType);
                values[index] = entry.Value.ToDuckDBValue(valueType, valueDuckDBType, dbType);
            }
        }
        catch
        {
            DisposeAll(keys);
            DisposeAll(values);
            throw;
        }

        // The MAP value owns the key and value handles from here on and destroys them with itself.
        var mapValue = NativeMethods.Value.DuckDBCreateMapValue(mapType, keys, values);

        if (mapValue.IsInvalid)
        {
            mapValue.Dispose();
            DisposeAll(keys);
            DisposeAll(values);
            throw new InvalidOperationException("DuckDB could not create a MAP value from the dictionary.");
        }

        return mapValue;
    }

    private static DuckDBValue CreateMapFromClrType(Type dictionaryType, MapEntry[] entries, DbType dbType)
    {
        using var mapType = dictionaryType.GetLogicalType();
        return CreateMapValue(mapType, entries, dbType);
    }

    private static bool TryGetMapEntries(object item, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out MapEntry[]? entries)
    {
        if (TryGetGenericMapEntries(item, out entries))
        {
            return true;
        }

        if (item is IDictionary)
        {
            entries = GetNonGenericDictionaryEntries(item);
            return true;
        }

        return false;
    }

    private static MapEntry[] GetNonGenericDictionaryEntries(object item)
    {
        var dictionary = (IDictionary)item;
        var entries = new MapEntry[dictionary.Count];

        var index = 0;
        var enumerator = dictionary.GetEnumerator();
        while (enumerator.MoveNext())
        {
            if (index == entries.Length) ThrowCountMismatch();
            entries[index++] = new MapEntry(enumerator.Key, enumerator.Value);
        }

        if (index != entries.Length) ThrowCountMismatch();
        return entries;
    }

    private static bool TryGetGenericMapEntries(object item, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out MapEntry[]? entries)
    {
        if (item is string or byte[] || item is not IEnumerable)
        {
            entries = null;
            return false;
        }

        var reader = MapEntryReaders.GetValue(item.GetType(), static type =>
            type.TryGetDictionaryTypes(out var keyType, out var valueType)
                ? CreateDictionaryEntriesReader(type, keyType, valueType)
                : null);

        entries = reader?.Invoke(item);
        return entries is not null;
    }

    private static Func<object, MapEntry[]> CreateDictionaryEntriesReader(Type dictionaryType, Type keyType, Type valueType)
    {
        // NativeAOT cannot instantiate GetDictionaryEntries<TKey, TValue> for value-type arguments
        // at run time. Generic dictionaries normally implement IDictionary as well, so read them
        // through it instead.
        if (!RuntimeFeature.IsDynamicCodeSupported && typeof(IDictionary).IsAssignableFrom(dictionaryType))
        {
            return GetNonGenericDictionaryEntries;
        }

        return CreateGenericDictionaryEntriesReader(keyType, valueType);
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Under NativeAOT this is reached only for read-only dictionaries that do not implement IDictionary; reference-type arguments share canonical code.")]
    [UnconditionalSuppressMessage("Trimming", "IL2060", Justification = "GetDictionaryEntries has no trimming requirements on its type arguments.")]
    private static Func<object, MapEntry[]> CreateGenericDictionaryEntriesReader(Type keyType, Type valueType) =>
        DictionaryEntriesMethod.MakeGenericMethod(keyType, valueType).CreateDelegate<Func<object, MapEntry[]>>();

    private static MapEntry[] GetDictionaryEntries<TKey, TValue>(object item)
    {
        // The type implements IDictionary<,> or IReadOnlyDictionary<,>, so one of the two counts is always there.
        var pairs = (IEnumerable<KeyValuePair<TKey, TValue>>)item;
        var count = pairs is ICollection<KeyValuePair<TKey, TValue>> collection
            ? collection.Count
            : ((IReadOnlyCollection<KeyValuePair<TKey, TValue>>)pairs).Count;

        var entries = new MapEntry[count];
        var index = 0;

        foreach (var pair in pairs)
        {
            if (index == entries.Length) ThrowCountMismatch();
            entries[index++] = new MapEntry(pair.Key, pair.Value);
        }

        if (index != entries.Length) ThrowCountMismatch();
        return entries;
    }

    private static void ThrowCountMismatch() =>
        throw new InvalidOperationException("The number of dictionary entries does not match its Count.");

    private static void DisposeAll(DuckDBValue?[] values)
    {
        foreach (var value in values)
        {
            value?.Dispose();
        }
    }

    private readonly record struct MapEntry(object? Key, object? Value);

    private static DuckDBValue DecimalToDuckDBValue(decimal value)
        => NativeMethods.Value.DuckDBCreateDecimal(ToDuckDBDecimal(value));

    private static DuckDBDecimal ToDuckDBDecimal(decimal value)
    {
        var mantissa = value.GetMantissa();

        var width = mantissa.IsZero
            ? value.Scale + 1
            : Math.Max((int)BigInteger.Log10(BigInteger.Abs(mantissa)) + 1, value.Scale + 1);

        return new DuckDBDecimal((byte)width, value.Scale, new DuckDBHugeInt(mantissa));
    }
}
