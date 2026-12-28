using System;
using System.Collections.Immutable;
using DataConverter.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;
using WoWsShipBuilder.DataStructures.Modifiers;

namespace DataConverter.Test.Services;

[TestFixture]
public class ModifierProcessingServiceTest
{
    private readonly ModifierProcessingService service = new(NullLogger<ModifierProcessingService>.Instance);

    [Test]
    public void EnsureModifiersAssigned_AllAssigned_DoesNotThrow()
    {
        Action action = () => service.EnsureModifiersAssigned([CreateModifier("known", Unit.None, DisplayValueProcessingKind.Raw, ValueProcessingKind.None)]);

        action.Should().NotThrow();
    }

    /// <summary>
    /// Mirrors how the converters create a modifier that has no entry in the modifier json.
    /// </summary>
    [Test]
    public void EnsureModifiersAssigned_ModifierWithoutMetadata_ThrowsWithSortedNames()
    {
        var known = CreateModifier("known", Unit.None, DisplayValueProcessingKind.Raw, ValueProcessingKind.None);
        Action action = () => service.EnsureModifiersAssigned([new("newB", 1, "Test", null), known, new("newA", 1, "Test", null)]);

        action.Should().Throw<UnassignedModifierException>().WithMessage("*newA, newB").Which.ModifierNames.Should().Equal("newA", "newB");
    }

    [TestCase(Unit.NotAssigned, DisplayValueProcessingKind.Raw, ValueProcessingKind.None)]
    [TestCase(Unit.None, DisplayValueProcessingKind.NotAssigned, ValueProcessingKind.None)]
    [TestCase(Unit.None, DisplayValueProcessingKind.Raw, ValueProcessingKind.NotAssigned)]
    public void EnsureModifiersAssigned_PartiallyAssigned_Throws(Unit unit, DisplayValueProcessingKind displayKind, ValueProcessingKind valueKind)
    {
        Action action = () => service.EnsureModifiersAssigned([CreateModifier("partial", unit, displayKind, valueKind)]);

        action.Should().Throw<UnassignedModifierException>();
    }

    private static Modifier CreateModifier(string name, Unit unit, DisplayValueProcessingKind displayKind, ValueProcessingKind valueKind)
    {
        return new(name, 1, string.Empty, null, unit, ImmutableHashSet<string>.Empty, displayKind, valueKind);
    }
}
