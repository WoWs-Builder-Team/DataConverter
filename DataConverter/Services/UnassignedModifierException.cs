using System;
using System.Collections.Generic;

namespace DataConverter.Services;

/// <summary>
/// Thrown if the converted data contains modifiers without an assigned unit or processing kind.
/// </summary>
public sealed class UnassignedModifierException(IReadOnlyCollection<string> modifierNames)
    : Exception($"{modifierNames.Count} modifiers have no assigned unit or processing kind and have to be added to Modifiers.json: {string.Join(", ", modifierNames)}")
{
    public IReadOnlyCollection<string> ModifierNames { get; } = modifierNames;
}
