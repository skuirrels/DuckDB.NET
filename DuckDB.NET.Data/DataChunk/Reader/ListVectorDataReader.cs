using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace DuckDB.NET.Data.DataChunk.Reader;

internal sealed class ListVectorDataReader : VectorDataReaderBase
{
    private readonly ulong arraySize;
    private readonly VectorDataReaderBase listDataReader;
    private Type? cachedListType;
    private ListMaterializer? cachedListMaterializer;

    public bool IsList => DuckDBType == DuckDBType.List;

    internal unsafe ListVectorDataReader(IntPtr vector, void* dataPointer, ulong* validityMaskPointer, DuckDBType columnType, DuckDBLogicalType logicalColumnType, string columnName) 
                    : base(dataPointer, validityMaskPointer, columnType, columnName)
    {
        using var childType = IsList ? NativeMethods.LogicalType.DuckDBListTypeChildType(logicalColumnType) : NativeMethods.LogicalType.DuckDBArrayTypeChildType(logicalColumnType);

        var childVector = IsList ? NativeMethods.Vectors.DuckDBListVectorGetChild(vector) : NativeMethods.Vectors.DuckDBArrayVectorGetChild(vector);

        arraySize = IsList ? 0 : (ulong)NativeMethods.LogicalType.DuckDBArrayVectorGetSize(logicalColumnType);
        listDataReader = VectorDataReaderFactory.CreateReader(childVector, childType, columnName);
    }

    // Under NativeAOT, List<T> exists for every element type a vector reader produces: value
    // types through the closed materializers, reference types through shared canonical code.
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "See the comment above.")]
    protected override Type GetColumnType()
    {
        return typeof(List<>).MakeGenericType(listDataReader.ClrType);
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "See GetColumnType.")]
    protected override Type GetColumnProviderSpecificType()
    {
        return typeof(List<>).MakeGenericType(listDataReader.ProviderSpecificClrType);
    }

    internal override unsafe object GetValue(ulong offset, Type targetType)
    {
        switch (DuckDBType)
        {
            case DuckDBType.List:
                {
                    var listData = (DuckDBListEntry*)DataPointer + offset;

                    return GetList(targetType, listData->Offset, listData->Length);
                }
            case DuckDBType.Array:
                return GetList(targetType, offset * arraySize, arraySize);
            default:
                return base.GetValue(offset, targetType);
        }
    }

    private object GetList(Type returnType, ulong listOffset, ulong length)
    {
        var materializer = GetMaterializer(returnType);

        if (returnType.IsArray)
        {
            if (returnType.GetArrayRank() != 1)
            {
                throw new InvalidCastException($"Cannot read LIST column {ColumnName} into multi-dimensional array type '{returnType}'.");
            }

            var elementType = returnType.GetElementType()!;
            var allowArrayNulls = elementType.AllowsNullValue(out _, out var nullableArrayType);

            return materializer?.MaterializeArray(listDataReader, listOffset, length, allowArrayNulls)
                   ?? BuildArrayCommon(returnType, nullableArrayType ?? elementType, listOffset, length, allowArrayNulls);
        }

        var listType = returnType.GetGenericArguments()[0];
        var allowNulls = listType.AllowsNullValue(out _, out var nullableType);
        var list = materializer?.CreateList(checked((int)length))
                   ?? CreateListInstance(returnType);

        // Keep the established fast paths free of an interface dispatch. Other List<T>
        // shapes use the cached typed materializer below to avoid per-element boxing.
        return list switch
        {
            List<int> typedList => BuildList(typedList),
            List<int?> typedList => BuildList(typedList),
            List<float> typedList => BuildList(typedList),
            List<float?> typedList => BuildList(typedList),
            List<double> typedList => BuildList(typedList),
            List<double?> typedList => BuildList(typedList),
            List<decimal> typedList => BuildList(typedList),
            List<decimal?> typedList => BuildList(typedList),
            _ when materializer is not null =>
                materializer.Materialize(list, listDataReader, listOffset, length, allowNulls),
            _ => BuildListCommon(list, nullableType ?? listType)
        };

        List<T> BuildList<T>(List<T> result)
        {
            for (ulong index = 0; index < length; index++)
            {
                var childOffset = listOffset + index;
                if (listDataReader.IsValid(childOffset))
                {
                    result.Add(listDataReader.GetValueStrict<T>(childOffset));
                }
                else
                {
                    result.Add(allowNulls
                        ? default!
                        : throw new InvalidCastException("The list contains null value"));
                }
            }

            return result;
        }

        IList BuildListCommon(IList result, Type targetType)
        {
            for (ulong index = 0; index < length; index++)
            {
                var childOffset = listOffset + index;
                if (listDataReader.IsValid(childOffset))
                {
                    result.Add(listDataReader.GetValue(childOffset, targetType));
                }
                else
                {
                    result.Add(allowNulls
                        ? null
                        : throw new InvalidCastException("The list contains null value"));
                }
            }

            return result;
        }
    }

    // Used only for element types without a typed materializer, such as an enum array
    // under NativeAOT. The array type itself comes from the caller, so it exists in the image.
    private Array BuildArrayCommon(Type arrayType, Type targetType, ulong listOffset, ulong length, bool allowNulls)
    {
#if NET9_0_OR_GREATER
        var result = Array.CreateInstanceFromArrayType(arrayType, checked((int)length));
#else
        var result = Array.CreateInstance(arrayType.GetElementType()!, checked((int)length));
#endif
        IList items = result;

        for (ulong index = 0; index < length; index++)
        {
            var childOffset = listOffset + index;
            if (listDataReader.IsValid(childOffset))
            {
                items[(int)index] = listDataReader.GetValue(childOffset, targetType);
            }
            else if (!allowNulls)
            {
                throw new InvalidCastException("The list contains null value");
            }
        }

        return result;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "Fallback for list types without a typed materializer; the type comes from the caller.")]
    private static IList CreateListInstance(Type returnType)
    {
        object? instance;
        try
        {
            instance = Activator.CreateInstance(returnType);
        }
        catch (MissingMethodException exception) when (!RuntimeFeature.IsDynamicCodeSupported && !returnType.IsAbstract)
        {
            throw new NotSupportedException(
                $"Reading a LIST as '{returnType}' is not supported under NativeAOT. Read it as an array, such as an enum array, or as a List of a scalar type the reader supports.",
                exception);
        }

        return instance as IList
               ?? throw new ArgumentException(
                   $"The type '{returnType.Name}' specified in parameter {nameof(returnType)} cannot be instantiated as an IList.");
    }

    private ListMaterializer? GetMaterializer(Type returnType)
    {
        if (returnType == cachedListType)
        {
            return cachedListMaterializer;
        }

        cachedListType = returnType;

        Type? elementType = null;
        if (returnType.IsArray)
        {
            if (returnType.GetArrayRank() == 1)
            {
                elementType = returnType.GetElementType();
            }
        }
        else if (returnType.IsGenericType && returnType.GetGenericTypeDefinition() == typeof(List<>))
        {
            elementType = returnType.GetGenericArguments()[0];
        }

        cachedListMaterializer = elementType is null ? null : CreateListMaterializer(elementType);
        return cachedListMaterializer;
    }

    private static ListMaterializer? CreateListMaterializer(Type elementType)
    {
        // NativeAOT cannot build value-type generic instantiations at run time, so it uses
        // the closed instantiations below. The JIT keeps the open MakeGenericType path.
        return RuntimeFeature.IsDynamicCodeSupported
            ? CreateDynamicListMaterializer(elementType)
            : CreateKnownListMaterializer(elementType);
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Only called when dynamic code is supported.")]
    [UnconditionalSuppressMessage("Trimming", "IL2076", Justification = "The materializers have no constructor requirements on T.")]
    private static ListMaterializer CreateDynamicListMaterializer(Type elementType)
    {
        var nullableElementType = Nullable.GetUnderlyingType(elementType);

        Type materializerType;
        if (nullableElementType != null)
        {
            materializerType = (nullableElementType.IsEnum
                    ? typeof(NullableConvertedListMaterializer<>)
                    : typeof(NullableListMaterializer<>))
                .MakeGenericType(nullableElementType);
        }
        else if (elementType.IsEnum || (!elementType.IsValueType && elementType != typeof(string)))
        {
            materializerType = typeof(ConvertedListMaterializer<>).MakeGenericType(elementType);
        }
        else
        {
            materializerType = typeof(ListMaterializer<>).MakeGenericType(elementType);
        }

        return (ListMaterializer)Activator.CreateInstance(materializerType)!;
    }

    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reference-type instantiations share canonical code that NativeAOT compiles ahead of time.")]
    [UnconditionalSuppressMessage("Trimming", "IL2071", Justification = "The materializers have no constructor requirements on T.")]
    private static ListMaterializer? CreateKnownListMaterializer(Type elementType)
    {
        if (elementType == typeof(string))
        {
            return new ListMaterializer<string>();
        }

        if (!elementType.IsValueType)
        {
            // Nested lists, maps, structs and streams. Reference-type instantiations run on
            // shared canonical code, so NativeAOT can construct them at run time.
            return (ListMaterializer)Activator.CreateInstance(typeof(ConvertedListMaterializer<>).MakeGenericType(elementType))!;
        }

        var underlyingType = Nullable.GetUnderlyingType(elementType);
        var nullable = underlyingType != null;

        return KnownValueTypeMaterializer(underlyingType ?? elementType, nullable);
    }

    // The value types the vector readers produce, as natural or provider-specific CLR types.
    // Each is a closed instantiation, so NativeAOT compiles its List<T> and T[] code.
    private static ListMaterializer? KnownValueTypeMaterializer(Type type, bool nullable)
    {
        if (type == typeof(int)) return Create<int>(nullable);
        if (type == typeof(long)) return Create<long>(nullable);
        if (type == typeof(Guid)) return Create<Guid>(nullable);
        if (type == typeof(double)) return Create<double>(nullable);
        if (type == typeof(decimal)) return Create<decimal>(nullable);
        if (type == typeof(bool)) return Create<bool>(nullable);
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
        if (type == typeof(DuckDBTimestamp)) return Create<DuckDBTimestamp>(nullable);
        if (type == typeof(DuckDBDateOnly)) return Create<DuckDBDateOnly>(nullable);
        if (type == typeof(DuckDBTimeOnly)) return Create<DuckDBTimeOnly>(nullable);
        if (type == typeof(DuckDBTimeTz)) return Create<DuckDBTimeTz>(nullable);
        if (type == typeof(DuckDBInterval)) return Create<DuckDBInterval>(nullable);
        if (type == typeof(DuckDBHugeInt)) return Create<DuckDBHugeInt>(nullable);
        if (type == typeof(DuckDBUHugeInt)) return Create<DuckDBUHugeInt>(nullable);

        // Enums and other user value types have no closed instantiation here; the caller
        // falls back to the non-generic path.
        return null;

        static ListMaterializer Create<T>(bool nullable) where T : struct =>
            nullable ? new NullableListMaterializer<T>() : new ListMaterializer<T>();
    }

    internal override void Reset(IntPtr vector)
    {
        base.Reset(vector);
        var childVector = IsList
            ? NativeMethods.Vectors.DuckDBListVectorGetChild(vector)
            : NativeMethods.Vectors.DuckDBArrayVectorGetChild(vector);
        listDataReader.Reset(childVector);
    }

    public override void Dispose()
    {
        listDataReader.Dispose();
        base.Dispose();
    }

    private abstract class ListMaterializer
    {
        public abstract IList CreateList(int capacity);

        public abstract object Materialize(IList list, VectorDataReaderBase reader, ulong offset, ulong length, bool allowNulls);

        public abstract Array MaterializeArray(VectorDataReaderBase reader, ulong offset, ulong length, bool allowNulls);
    }

    private sealed class ListMaterializer<T> : ListMaterializer
    {
        public override IList CreateList(int capacity) => new List<T>(capacity);

        public override object Materialize(IList list, VectorDataReaderBase reader, ulong offset, ulong length, bool allowNulls)
        {
            var result = (List<T>)list;

            for (ulong index = 0; index < length; index++)
            {
                result.Add(Read(reader, offset + index, allowNulls));
            }

            return result;
        }

        public override Array MaterializeArray(VectorDataReaderBase reader, ulong offset, ulong length, bool allowNulls)
        {
            var result = new T[checked((int)length)];

            for (var index = 0; index < result.Length; index++)
            {
                result[index] = Read(reader, offset + (ulong)index, allowNulls);
            }

            return result;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static T Read(VectorDataReaderBase reader, ulong childOffset, bool allowNulls) =>
            reader.IsValid(childOffset)
                ? reader.GetValueStrict<T>(childOffset)
                : allowNulls
                    ? default!
                    : throw new InvalidCastException("The list contains null value");
    }

    private sealed class NullableListMaterializer<T> : ListMaterializer where T : struct
    {
        public override IList CreateList(int capacity) => new List<T?>(capacity);

        public override object Materialize(IList list, VectorDataReaderBase reader, ulong offset, ulong length, bool allowNulls)
        {
            var result = (List<T?>)list;

            for (ulong index = 0; index < length; index++)
            {
                result.Add(Read(reader, offset + index, allowNulls));
            }

            return result;
        }

        public override Array MaterializeArray(VectorDataReaderBase reader, ulong offset, ulong length, bool allowNulls)
        {
            var result = new T?[checked((int)length)];

            for (var index = 0; index < result.Length; index++)
            {
                result[index] = Read(reader, offset + (ulong)index, allowNulls);
            }

            return result;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static T? Read(VectorDataReaderBase reader, ulong childOffset, bool allowNulls) =>
            reader.IsValid(childOffset)
                ? reader.GetValueStrict<T>(childOffset)
                : allowNulls
                    ? null
                    : throw new InvalidCastException("The list contains null value");
    }

    private sealed class NullableConvertedListMaterializer<T> : ListMaterializer where T : struct
    {
        public override IList CreateList(int capacity) => new List<T?>(capacity);

        public override object Materialize(IList list, VectorDataReaderBase reader, ulong offset, ulong length, bool allowNulls)
        {
            var result = (List<T?>)list;

            for (ulong index = 0; index < length; index++)
            {
                result.Add(Read(reader, offset + index, allowNulls));
            }

            return result;
        }

        public override Array MaterializeArray(VectorDataReaderBase reader, ulong offset, ulong length, bool allowNulls)
        {
            var result = new T?[checked((int)length)];

            for (var index = 0; index < result.Length; index++)
            {
                result[index] = Read(reader, offset + (ulong)index, allowNulls);
            }

            return result;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static T? Read(VectorDataReaderBase reader, ulong childOffset, bool allowNulls) =>
            reader.IsValid(childOffset)
                ? (T)reader.GetValue(childOffset, typeof(T))
                : allowNulls
                    ? null
                    : throw new InvalidCastException("The list contains null value");
    }

    private sealed class ConvertedListMaterializer<T> : ListMaterializer
    {
        public override IList CreateList(int capacity) => new List<T>(capacity);

        public override object Materialize(IList list, VectorDataReaderBase reader, ulong offset, ulong length, bool allowNulls)
        {
            var result = (List<T>)list;

            for (ulong index = 0; index < length; index++)
            {
                result.Add(Read(reader, offset + index, allowNulls));
            }

            return result;
        }

        public override Array MaterializeArray(VectorDataReaderBase reader, ulong offset, ulong length, bool allowNulls)
        {
            var result = new T[checked((int)length)];

            for (var index = 0; index < result.Length; index++)
            {
                result[index] = Read(reader, offset + (ulong)index, allowNulls);
            }

            return result;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static T Read(VectorDataReaderBase reader, ulong childOffset, bool allowNulls) =>
            reader.IsValid(childOffset)
                ? (T)reader.GetValue(childOffset, typeof(T))
                : allowNulls
                    ? default!
                    : throw new InvalidCastException("The list contains null value");
    }
}
