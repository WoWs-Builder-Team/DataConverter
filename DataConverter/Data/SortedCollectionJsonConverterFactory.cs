using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DataConverter.Data;

/// <summary>
/// Writes immutable dictionaries sorted by key and immutable hash sets sorted by value.
/// </summary>
/// <remarks>
/// Both collections enumerate in hash code order, and .NET randomizes string hash codes per process. Without sorting,
/// converting the same game data twice produces files with the same content in a different order, which changes every
/// checksum in VersionInfo.json and makes clients download every file again. Reading is unaffected.
/// </remarks>
public sealed class SortedCollectionJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert)
    {
        if (!typeToConvert.IsGenericType)
        {
            return false;
        }

        var definition = typeToConvert.GetGenericTypeDefinition();
        return definition == typeof(ImmutableDictionary<,>) || definition == typeof(ImmutableHashSet<>);
    }

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var converterDefinition = typeToConvert.GetGenericTypeDefinition() == typeof(ImmutableDictionary<,>)
            ? typeof(SortedImmutableDictionaryConverter<,>)
            : typeof(SortedImmutableHashSetConverter<>);
        return (JsonConverter)Activator.CreateInstance(converterDefinition.MakeGenericType(typeToConvert.GetGenericArguments()))!;
    }

    private static IComparer<T> CreateComparer<T>() => typeof(T) == typeof(string) ? (IComparer<T>)StringComparer.Ordinal : Comparer<T>.Default;

    private sealed class SortedImmutableDictionaryConverter<TKey, TValue> : JsonConverter<ImmutableDictionary<TKey, TValue>>
        where TKey : notnull
    {
        private readonly IComparer<TKey> comparer = CreateComparer<TKey>();

        public override ImmutableDictionary<TKey, TValue> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return JsonSerializer.Deserialize<Dictionary<TKey, TValue>>(ref reader, options)!.ToImmutableDictionary();
        }

        public override void Write(Utf8JsonWriter writer, ImmutableDictionary<TKey, TValue> value, JsonSerializerOptions options)
        {
            // SortedDictionary is serialized like any other dictionary, so key formatting stays exactly as before.
            JsonSerializer.Serialize(writer, new SortedDictionary<TKey, TValue>(value, comparer), options);
        }
    }

    private sealed class SortedImmutableHashSetConverter<T> : JsonConverter<ImmutableHashSet<T>>
    {
        private readonly IComparer<T> comparer = CreateComparer<T>();

        public override ImmutableHashSet<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return JsonSerializer.Deserialize<List<T>>(ref reader, options)!.ToImmutableHashSet();
        }

        public override void Write(Utf8JsonWriter writer, ImmutableHashSet<T> value, JsonSerializerOptions options)
        {
            JsonSerializer.Serialize(writer, value.Order(comparer).ToList(), options);
        }
    }
}
