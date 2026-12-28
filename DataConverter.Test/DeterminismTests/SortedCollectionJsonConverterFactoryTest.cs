using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.Json;
using DataConverter.Data;
using FluentAssertions;
using NUnit.Framework;
using WoWsShipBuilder.DataStructures;

namespace DataConverter.Test.DeterminismTests;

[TestFixture]
public class SortedCollectionJsonConverterFactoryTest
{
    // Enough keys that hash code order matching sorted order by chance is practically impossible.
    private static readonly string[] Keys = Enumerable.Range(0, 40).Select(i => $"key{(i * 7919) % 1000:D3}").ToArray();

    [Test]
    public void Write_ImmutableDictionaryWithStringKeys_KeysSortedOrdinal()
    {
        var dictionary = Keys.Concat(["Zulu", "alpha", "_under"]).ToImmutableDictionary(key => key, key => key.Length);
        var expected = dictionary.Keys.Order(System.StringComparer.Ordinal).ToList();

        string json = JsonSerializer.Serialize(dictionary, Constants.SerializerOptions);

        ReadPropertyNames(json).Should().Equal(expected);
    }

    [Test]
    public void Write_ImmutableDictionaryWithEnumKeys_KeysSortedByValueAndWrittenAsBefore()
    {
        var dictionary = new Dictionary<ShipClass, int>
        {
            { ShipClass.Submarine, 1 },
            { ShipClass.Destroyer, 2 },
            { ShipClass.AirCarrier, 3 },
            { ShipClass.Battleship, 4 },
            { ShipClass.Cruiser, 5 },
        }.ToImmutableDictionary();
        var expected = new SortedDictionary<ShipClass, int>(dictionary);

        string json = JsonSerializer.Serialize(dictionary, Constants.SerializerOptions);

        json.Should().Be(JsonSerializer.Serialize(expected, Constants.SerializerOptions));
    }

    [Test]
    public void Write_ImmutableHashSet_ValuesSortedOrdinal()
    {
        var set = Keys.ToImmutableHashSet();

        string json = JsonSerializer.Serialize(set, Constants.SerializerOptions);

        JsonSerializer.Deserialize<List<string>>(json).Should().Equal(Keys.Order(System.StringComparer.Ordinal));
    }

    [Test]
    public void Read_SerializedCollections_RoundTripsContent()
    {
        var dictionary = Keys.ToImmutableDictionary(key => key, key => Keys.Where(k => k != key).Take(3).ToImmutableHashSet());

        string json = JsonSerializer.Serialize(dictionary, Constants.SerializerOptions);
        var result = JsonSerializer.Deserialize<ImmutableDictionary<string, ImmutableHashSet<string>>>(json, Constants.SerializerOptions);

        result.Should().NotBeNull();
        result!.Should().HaveCount(dictionary.Count);
        foreach ((string key, var values) in dictionary)
        {
            result[key].SetEquals(values).Should().BeTrue();
        }
    }

    private static List<string> ReadPropertyNames(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateObject().Select(property => property.Name).ToList();
    }
}
