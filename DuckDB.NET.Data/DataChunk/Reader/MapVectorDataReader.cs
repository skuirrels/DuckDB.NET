using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace DuckDB.NET.Data.DataChunk.Reader;

internal sealed class MapVectorDataReader : VectorDataReaderBase
{
    private static readonly ConcurrentDictionary<Type, IMapMaterializer?> Materializers = new();

    private readonly VectorDataReaderBase keyReader;
    private readonly VectorDataReaderBase valueReader;
    private Type? cachedTargetType;
    private IMapMaterializer? cachedMaterializer;

    internal unsafe MapVectorDataReader(IntPtr vector, void* dataPointer, ulong* validityMaskPointer, DuckDBType columnType, DuckDBLogicalType logicalColumnType, string columnName) 
                    : base(dataPointer, validityMaskPointer, columnType, columnName)
    {
        using var keyTypeLogical = NativeMethods.LogicalType.DuckDBMapTypeKeyType(logicalColumnType);
        using var valueTypeLogical = NativeMethods.LogicalType.DuckDBMapTypeValueType(logicalColumnType);

        var childVector = NativeMethods.Vectors.DuckDBListVectorGetChild(vector);

        var keyVector = NativeMethods.Vectors.DuckDBStructVectorGetChild(childVector, 0);
        var valueVector = NativeMethods.Vectors.DuckDBStructVectorGetChild(childVector, 1);

        keyReader = VectorDataReaderFactory.CreateReader(keyVector, keyTypeLogical, columnName);
        valueReader = VectorDataReaderFactory.CreateReader(valueVector, valueTypeLogical, columnName);
    }

    // Under NativeAOT this needs Dictionary<TKey, TValue> to exist in the image. Reference-type
    // arguments share canonical code, and CreateKnownMaterializer roots the common value-type shapes.
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "See the comment above.")]
    protected override Type GetColumnType()
    {
        return typeof(Dictionary<,>).MakeGenericType(keyReader.ClrType, valueReader.ClrType);
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "See GetColumnType.")]
    protected override Type GetColumnProviderSpecificType()
    {
        return typeof(Dictionary<,>).MakeGenericType(keyReader.ProviderSpecificClrType, valueReader.ProviderSpecificClrType);
    }

    internal override unsafe object GetValue(ulong offset, Type targetType)
    {
        if (DuckDBType != DuckDBType.Map)
        {
            return base.GetValue(offset, targetType);
        }

        var listData = (DuckDBListEntry*)DataPointer + offset;
        var materializer = GetMaterializer(targetType);

        if (materializer != null)
        {
            return materializer.Materialize(keyReader, valueReader, listData->Offset, listData->Length, ColumnName);
        }

        if (CreateInstance(targetType) is not IDictionary instance)
        {
            throw new InvalidOperationException($"Cannot read Map column {ColumnName} in a non-dictionary type");
        }

        var arguments = targetType.GetGenericArguments();
        var allowsNullValues = arguments.Length == 2 && arguments[1].AllowsNullValue(out _, out _);

        // Read each side as the dictionary's own argument type when the reader produces it
        // directly, for example a provider-specific type. Otherwise use the column's CLR type.
        var keyType = arguments.Length == 2 && CanReadDirectly(keyReader, arguments[0])
            ? Nullable.GetUnderlyingType(arguments[0]) ?? arguments[0]
            : keyReader.ClrType;
        var valueType = arguments.Length == 2 && CanReadDirectly(valueReader, arguments[1])
            ? Nullable.GetUnderlyingType(arguments[1]) ?? arguments[1]
            : valueReader.ClrType;

        for (ulong i = 0; i < listData->Length; i++)
        {
            var childOffset = i + listData->Offset;

            var key = keyReader.GetValue(childOffset, keyType);
            var value = valueReader.IsValid(childOffset) ? valueReader.GetValue(childOffset, valueType) : null;

            if (allowsNullValues || value != null)
            {
                instance.Add(key, value);
            }
            else
            {
                throw new InvalidCastException($"The Map in column {ColumnName} contains null value but dictionary does not allow null values");
            }
        }

        return instance;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Fallback for dictionary types without a typed materializer; the type comes from the caller.")]
    private static object? CreateInstance(Type targetType)
    {
        try
        {
            return Activator.CreateInstance(targetType);
        }
        catch (MissingMethodException exception) when (!RuntimeFeature.IsDynamicCodeSupported && !targetType.IsAbstract)
        {
            throw new NotSupportedException(
                $"Reading a MAP as '{targetType}' is not supported under NativeAOT. Use a Dictionary whose key and value are both reference types, " +
                "or one keyed by string, int or long whose value is a reference type or a scalar type the reader returns by default. " +
                "Provider-specific value types such as DuckDBTimestamp are not supported.",
                exception);
        }
    }

    private IMapMaterializer? GetMaterializer(Type targetType)
    {
        if (targetType == cachedTargetType)
        {
            return cachedMaterializer;
        }

        cachedTargetType = targetType;
        cachedMaterializer = null;

        if (!targetType.IsGenericType || targetType.GetGenericTypeDefinition() != typeof(Dictionary<,>))
        {
            return null;
        }

        var arguments = targetType.GetGenericArguments();
        if (!CanReadDirectly(keyReader, arguments[0]) || !CanReadDirectly(valueReader, arguments[1]))
        {
            return null;
        }

        cachedMaterializer = RuntimeFeature.IsDynamicCodeSupported
            ? Materializers.GetOrAdd(targetType, static type => CreateMaterializer(type))
            : Materializers.GetOrAdd(targetType, static type => CreateKnownMaterializer(type));
        return cachedMaterializer;
    }

    private static bool CanReadDirectly(VectorDataReaderBase reader, Type targetType)
    {
        var valueType = Nullable.GetUnderlyingType(targetType) ?? targetType;
        return valueType == reader.ClrType || valueType == reader.ProviderSpecificClrType;
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only called when dynamic code is supported, or for reference-type arguments, which share canonical code under NativeAOT.")]
    private static IMapMaterializer CreateMaterializer(Type targetType)
    {
        var materializerType = typeof(MapMaterializer<,>).MakeGenericType(targetType.GetGenericArguments());
        return (IMapMaterializer)Activator.CreateInstance(materializerType)!;
    }

    // NativeAOT cannot build MapMaterializer<TKey, TValue> for value-type arguments at run time.
    // Reference-type arguments share canonical code. Maps keyed by VARCHAR, INTEGER or BIGINT have
    // closed instantiations below for the scalar values the vector readers produce; the
    // MapMaterializer<TKey, string> instantiation also gives NativeAOT the canonical template for
    // other reference-type values. Other shapes return null and use the non-generic IDictionary
    // path in GetValue.
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The reference-type value instantiations are built from the canonical template rooted below.")]
    private static IMapMaterializer? CreateKnownMaterializer(Type targetType)
    {
        var arguments = targetType.GetGenericArguments();
        var keyType = arguments[0];
        var valueType = arguments[1];

        if (!keyType.IsValueType && !valueType.IsValueType)
        {
            return CreateMaterializer(targetType);
        }

        if (keyType == typeof(string)) return ForKey<string>(targetType, valueType);
        if (keyType == typeof(int)) return ForKey<int>(targetType, valueType);
        if (keyType == typeof(long)) return ForKey<long>(targetType, valueType);

        return null;

        static IMapMaterializer? ForKey<TKey>(Type targetType, Type valueType) where TKey : notnull
        {
            if (valueType == typeof(string)) return new MapMaterializer<TKey, string>();
            if (!valueType.IsValueType) return CreateMaterializer(targetType);

            var underlyingType = Nullable.GetUnderlyingType(valueType);
            var nullable = underlyingType != null;
            var type = underlyingType ?? valueType;

            if (type == typeof(int)) return Create<int>(nullable);
            if (type == typeof(long)) return Create<long>(nullable);
            if (type == typeof(double)) return Create<double>(nullable);
            if (type == typeof(decimal)) return Create<decimal>(nullable);
            if (type == typeof(bool)) return Create<bool>(nullable);
            if (type == typeof(Guid)) return Create<Guid>(nullable);
            if (type == typeof(short)) return Create<short>(nullable);
            if (type == typeof(sbyte)) return Create<sbyte>(nullable);
            if (type == typeof(byte)) return Create<byte>(nullable);
            if (type == typeof(ushort)) return Create<ushort>(nullable);
            if (type == typeof(uint)) return Create<uint>(nullable);
            if (type == typeof(ulong)) return Create<ulong>(nullable);
            if (type == typeof(float)) return Create<float>(nullable);
            if (type == typeof(BigInteger)) return Create<BigInteger>(nullable);
            if (type == typeof(DateTime)) return Create<DateTime>(nullable);
            if (type == typeof(DateTimeOffset)) return Create<DateTimeOffset>(nullable);
            if (type == typeof(DateOnly)) return Create<DateOnly>(nullable);
            if (type == typeof(TimeOnly)) return Create<TimeOnly>(nullable);
            if (type == typeof(TimeSpan)) return Create<TimeSpan>(nullable);

            return null;

            static IMapMaterializer Create<TValue>(bool nullable) where TValue : struct =>
                nullable ? new MapMaterializer<TKey, TValue?>() : new MapMaterializer<TKey, TValue>();
        }
    }

    internal override void Reset(IntPtr vector)
    {
        base.Reset(vector);
        var childVector = NativeMethods.Vectors.DuckDBListVectorGetChild(vector);
        var keyVector = NativeMethods.Vectors.DuckDBStructVectorGetChild(childVector, 0);
        var valueVector = NativeMethods.Vectors.DuckDBStructVectorGetChild(childVector, 1);
        keyReader.Reset(keyVector);
        valueReader.Reset(valueVector);
    }

    public override void Dispose()
    {
        keyReader.Dispose();
        valueReader.Dispose();
        base.Dispose();
    }

    private interface IMapMaterializer
    {
        object Materialize(VectorDataReaderBase keys, VectorDataReaderBase values, ulong offset, ulong length, string columnName);
    }

    private sealed class MapMaterializer<TKey, TValue> : IMapMaterializer where TKey : notnull
    {
        private static readonly bool AllowsNullValues = typeof(TValue).AllowsNullValue(out _, out _);

        public object Materialize(VectorDataReaderBase keys, VectorDataReaderBase values, ulong offset, ulong length, string columnName)
        {
            var result = new Dictionary<TKey, TValue>(checked((int)length));

            for (ulong i = 0; i < length; i++)
            {
                var childOffset = offset + i;
                var key = Read<TKey>(keys, childOffset);

                if (values.IsValid(childOffset))
                {
                    result.Add(key, Read<TValue>(values, childOffset));
                }
                else if (AllowsNullValues)
                {
                    result.Add(key, default!);
                }
                else
                {
                    throw new InvalidCastException($"The Map in column {columnName} contains null value but dictionary does not allow null values");
                }
            }

            return result;
        }

        private static T Read<T>(VectorDataReaderBase reader, ulong offset)
        {
            // Object-valued readers need their natural non-generic path. Concrete value types use
            // the generic path so they can flow into Dictionary<TKey, TValue> without boxing.
            return typeof(T) == typeof(object)
                ? (T)reader.GetValue(offset)
                : reader.GetValueStrict<T>(offset);
        }
    }
}
