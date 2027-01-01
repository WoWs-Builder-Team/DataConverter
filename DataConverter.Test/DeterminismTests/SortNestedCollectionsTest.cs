using System.Collections;
using System.Collections.Generic;
using FluentAssertions;
using Newtonsoft.Json;
using NUnit.Framework;
using WowsShipBuilder.GameParamsExtractor;

namespace DataConverter.Test.DeterminismTests;

[TestFixture]
public class SortNestedCollectionsTest
{
    [Test]
    public void SortNestedCollections_NestedHashtables_KeysSortedOrdinal()
    {
        var inner = new Hashtable { { "zeta", 1 }, { "Alpha", 2 }, { "beta", 3 }, { "_private", 4 } };
        var outer = new Dictionary<string, object>
        {
            { "list", new ArrayList { inner } },
            { "tuple", new object[] { new Hashtable { { "b", 1 }, { "a", 2 } } } },
            { "dict", inner },
        };

        string json = JsonConvert.SerializeObject(GameParamsUtility.SortNestedCollections(outer));

        json.Should().Be("""
                         {"dict":{"Alpha":2,"_private":4,"beta":3,"zeta":1},"list":[{"Alpha":2,"_private":4,"beta":3,"zeta":1}],"tuple":[{"a":2,"b":1}]}
                         """);
    }

    [Test]
    public void SortNestedCollections_NumericKeys_SortedByValueBeforeText()
    {
        var table = new Hashtable { { 10, "ten" }, { "name", "text" }, { 2, "two" }, { 1.5, "one and a half" } };

        string json = JsonConvert.SerializeObject(GameParamsUtility.SortNestedCollections(table));

        json.Should().Be("""{"1.5":"one and a half","2":"two","10":"ten","name":"text"}""");
    }

    [Test]
    public void SortNestedCollections_Set_WrittenAsSortedArray()
    {
        var set = new HashSet<object> { "c", "a", "b" };

        string json = JsonConvert.SerializeObject(GameParamsUtility.SortNestedCollections(set));

        json.Should().Be("""["a","b","c"]""");
    }

    [Test]
    public void SortNestedCollections_Values_LeftUnchanged()
    {
        var bytes = new byte[] { 1, 2, 3 };

        GameParamsUtility.SortNestedCollections("text").Should().Be("text");
        GameParamsUtility.SortNestedCollections(42).Should().Be(42);
        GameParamsUtility.SortNestedCollections(bytes).Should().BeSameAs(bytes);
        GameParamsUtility.SortNestedCollections(null).Should().BeNull();
    }
}
