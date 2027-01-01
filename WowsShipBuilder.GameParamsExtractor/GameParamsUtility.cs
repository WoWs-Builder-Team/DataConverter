using System.Collections;
using System.Collections.Specialized;
using System.Globalization;
using System.Text.RegularExpressions;
using ICSharpCode.SharpZipLib.Zip.Compression.Streams;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Razorvine.Pickle;
using Razorvine.Pickle.Objects;
using WowsShipBuilder.GameParamsExtractor.WGStructure;

namespace WowsShipBuilder.GameParamsExtractor;

internal static class GameParamsUtility
{
    private const string ModuleContainerName = "ModulesArmaments";

    // Groups taken whole: every object carrying one of these types has a converter.
    private static readonly string[] GroupsToProcess = { "Exterior", "Ability", "Modernization", "Crew", "Ship", "Aircraft", "Unit", "Projectile" };

    private static readonly Dictionary<string, string> SpeciesMap = new()
    {
        { "Main", "guns" },
        { "Torpedo", "torpedoArray" },
        { "Secondary", "antiAirAndSecondaries" },
        { "DCharge", "depthCharges" },
    };

    public static FilterAndConvertResult FilterAndConvertGameParams(Dictionary<object, Dictionary<string, object>> rawGameParams, bool returnUnfiltered, ILogger? logger = null)
    {
        logger?.LogInformation("Filtering extracted gameparams and converting to WGObject structure");
        ParallelQuery<IGrouping<object, KeyValuePair<object, Dictionary<string, object>>>> groups = rawGameParams
            .AsParallel()
            .Where(x => ShouldProcess(ConvertDataValue(x.Value["typeinfo"])))
            .GroupBy(x => ConvertDataValue(x.Value["typeinfo"])["type"]);

        var data = new Dictionary<string, Dictionary<string, List<WgObject>>>();
        var unfilteredData = new Dictionary<string, Dictionary<string, List<SortedDictionary<string, object>>>>();
        foreach (var group in groups)
        {
            var result = UnpackType(group, returnUnfiltered, logger);
            data.Add(group.Key.ToString()!, result.RefinedData);
            if (returnUnfiltered)
            {
                unfilteredData.Add(group.Key.ToString()!, result.UnfilteredData!);
            }
        }

        logger?.LogInformation("Finished filtering extracted gameparams");
        return new(data, returnUnfiltered ? unfilteredData : null);
    }

    internal static Dictionary<object, Dictionary<string, object>> UnpickleGameParams(string gameParamsPath)
    {
        byte[] gpBytes = File.ReadAllBytes(gameParamsPath);
        Array.Reverse(gpBytes);
        byte[] decompressedGpBytes = Decompress(gpBytes);
        using var unpickler = new Unpickler();
        Unpickler.registerConstructor("copy_reg", "_reconstructor", new PythonDictionaryConstructor());
        var loadedParams = unpickler.loads(decompressedGpBytes);
        var unpickledGp = loadedParams switch
        {
            object[] gpRootArray => (Hashtable)gpRootArray[0],
            Hashtable gpRootTable => (Hashtable)gpRootTable[""]!,
            _ => throw new InvalidOperationException("Unsupported gameparams format")
        };

        Dictionary<object, Dictionary<string, object>> dict = new();
        foreach (DictionaryEntry unpickledJsonEntry in unpickledGp)
        {
            var unpickledJsonEntryKey = unpickledJsonEntry.Key.ToString()!;
            Dictionary<string, object> unpickledJsonEntryValue = ConvertDataValue(unpickledJsonEntry.Value!);
            dict.Add(unpickledJsonEntryKey, unpickledJsonEntryValue);
        }

        GC.Collect();
        return dict;
    }

    /// <summary>
    /// Decides whether a game object is worth extracting, based on its typeinfo.
    /// </summary>
    /// <remarks>
    /// Every entry of <see cref="GroupsToProcess"/> is taken whole. The buff type is the one exception: it is a
    /// grab bag in which only the <see cref="WgBuff.GameParamsSpecies"/> species describes an effect, while the
    /// remaining two thirds (interactive objects, weather, camera paths, ...) have no converter and would only be
    /// reported as an unknown type.
    /// </remarks>
    private static bool ShouldProcess(Dictionary<string, object> typeInfo)
    {
        // The previous Contains(object) check simply returned false for a missing or null type; keep that.
        if (!typeInfo.TryGetValue("type", out object? typeValue) || typeValue?.ToString() is not { } type)
        {
            return false;
        }

        if (GroupsToProcess.Contains(type))
        {
            return true;
        }

        // 2869 objects report a null species, so TryGetValue succeeding does not mean the value is usable.
        // Only "Other" reaches this line, and none of those are null today, but the guard costs nothing.
        return type.Equals(WgBuff.GameParamsType, StringComparison.Ordinal) &&
               typeInfo.TryGetValue("species", out object? species) &&
               WgBuff.GameParamsSpecies.Equals(species?.ToString(), StringComparison.Ordinal);
    }

    private static TypeUnpackResult UnpackType(IGrouping<object, KeyValuePair<object, Dictionary<string, object>>> group, bool returnUnfiltered, ILogger? logger = null)
    {
        logger?.LogInformation("Unpacking type: {}", group.Key);

        //get all elements divided by nation and exclude the Event ones
        var nationGroups = group
            .GroupBy(x => ConvertDataValue(x.Value["typeinfo"])["nation"])
            .Where(x => !x.Key.Equals("Events"));

        var nationsDictionary = new Dictionary<string, List<WgObject>>();
        var unfilteredNationsDictionary = new Dictionary<string, List<SortedDictionary<string, object>>>();
        foreach (var nation in nationGroups)
        {
            var nationObjects = UnpackNation(nation, group.Key.ToString() ?? string.Empty, returnUnfiltered);
            nationsDictionary.Add(nation.Key.ToString()!, nationObjects.RefinedData);
            if (returnUnfiltered)
            {
                unfilteredNationsDictionary.Add(nation.Key.ToString()!, nationObjects.UnfilteredData!);
            }
        }

        return new(nationsDictionary, returnUnfiltered ? unfilteredNationsDictionary : null);
    }

    private static NationUnpackResult UnpackNation(IGrouping<object, KeyValuePair<object, Dictionary<string, object>>> nationGroup, string groupName, bool returnUnfiltered, ILogger? logger = null)
    {
        //we can make this a normal dictionary to reduce overhead. or we can keep it as sorted for easier human reading.
        // The source order comes from a hashtable and a parallel query, so it differs between runs. Sort by object name
        // to keep the order of the converted output stable.
        List<SortedDictionary<string, object>> nationEntries = nationGroup
            .OrderBy(x => x.Key.ToString(), StringComparer.Ordinal)
            .Select(x => new SortedDictionary<string, object>(x.Value))
            .ToList();

        logger?.LogInformation("Number of element for {GroupName} - {Nation}: {Entries}", groupName, nationGroup.Key, nationEntries.Count);

        // process in here the single stuff we improved. Example is joining all the ships armament in one single dictionary

        List<SortedDictionary<string, object>> filteredEntries = groupName switch
        {
            "Ship" => CustomShipProcessing(nationEntries),
            "Ability" => CustomConsumableProcessing(nationEntries),
            "Exterior" => nationEntries.Where(x =>
            {
                var convertedDataValue = ConvertDataValue(x["typeinfo"]);
                var species = convertedDataValue["species"];
                return !species.Equals("Ensign") && !species.Equals("ShipDestruction");
            }).ToList(),
            _ => nationEntries,
        };

        string jsonData = JsonConvert.SerializeObject(SortNestedCollections(filteredEntries));
        // Cleanup for classname properties that seem to mess up deserialization
        var cleanupRegex = new Regex("""
                                     "__class__":"GameParams\.[a-zA-Z]+",?
                                     """);
        jsonData = cleanupRegex.Replace(jsonData, string.Empty);
        var objectList = JsonConvert.DeserializeObject<List<WgObject>>(jsonData);

        logger?.LogInformation("End processing for {GroupName} - {Nation}", groupName, nationGroup.Key);
        return new(objectList ?? throw new InvalidOperationException("Object list was null"), returnUnfiltered ? nationEntries : null);
    }

    /// <summary>
    /// Copies an unpickled value, with every nested dictionary and set sorted by key or value.
    /// </summary>
    /// <remarks>
    /// The unpickler returns Python dicts and sets as hashtables and hash sets, which enumerate in hash code order. .NET
    /// randomizes string hash codes per process, so without sorting every conversion run would produce lists of modifiers,
    /// modules and other values in a different order, even if the game data did not change.
    /// </remarks>
    internal static object? SortNestedCollections(object? value)
    {
        return value switch
        {
            IDictionary dictionary => SortDictionary(dictionary),
            HashSet<object> set => new ArrayList(set.Order(UnpickledKeyComparer.Instance).Select(SortNestedCollections).ToList()),
            object[] array => array.Select(SortNestedCollections).ToArray(),
            IList list and not Array => new ArrayList(list.Cast<object?>().Select(SortNestedCollections).ToList()),
            _ => value,
        };

        static OrderedDictionary SortDictionary(IDictionary dictionary)
        {
            // IDictionary.GetEnumerator yields DictionaryEntry items for generic dictionaries too; a foreach over a generic
            // dictionary yields KeyValuePair items instead. Keys keep their type, so Json.NET writes them as before.
            var entries = new List<DictionaryEntry>(dictionary.Count);
            IDictionaryEnumerator enumerator = dictionary.GetEnumerator();
            while (enumerator.MoveNext())
            {
                entries.Add(enumerator.Entry);
            }

            var sorted = new OrderedDictionary(dictionary.Count);
            foreach (DictionaryEntry entry in entries.OrderBy(entry => entry.Key, UnpickledKeyComparer.Instance))
            {
                sorted.Add(entry.Key, SortNestedCollections(entry.Value));
            }

            return sorted;
        }
    }

    private static byte[] Decompress(byte[] data)
    {
        var outputStream = new MemoryStream();
        using var compressedStream = new MemoryStream(data);
        using var inputStream = new InflaterInputStream(compressedStream);
        inputStream.CopyTo(outputStream);
        outputStream.Position = 0;
        return outputStream.ToArray();
    }

    private static Dictionary<string, object> ConvertDataValue(object objectPass)
    {
        return objectPass switch
        {
            Hashtable hashtable => hashtable.Cast<DictionaryEntry>().ToDictionary(kvp => kvp.Key.ToString()!, kvp => kvp.Value!),
            Dictionary<string, object> dictionary => dictionary,
            _ => throw new ArgumentException("The parameter has an invalid type", nameof(objectPass)),
        };
    }

    private static SortedDictionary<string, object> AggregateGuns(Dictionary<string, object> modulesDict)
    {
        var keysToMove = new SortedDictionary<string, object>();

        //iterate through all the modules
        foreach (var module in modulesDict)
        {
            //get the module data
            var moduleData = ConvertDataValue(module.Value);
            var gunsDictionary = new SortedDictionary<string, object>();
            var atbaGuns = new SortedDictionary<string, object>();
            var gunsName = "";
            bool isAntiAir = false;

            //iterate through all the stats of the module
            foreach (var singleStat in moduleData)
            {
                if (singleStat.Value is Dictionary<string, object> gunData)
                {
                    //if it has typeinfo, it's always a gun and not a dictionary of values.
                    if (gunData.TryGetValue("typeinfo", out object? typeInfo))
                    {
                        if (string.IsNullOrEmpty(gunsName))
                        {
                            var species = ConvertDataValue(typeInfo)["species"];
                            if (species != null && SpeciesMap.ContainsKey(species.ToString()!))
                            {
                                gunsName = SpeciesMap[species.ToString()!];
                            }
                            else if (!isAntiAir && species != null && species.Equals("AAircraft"))
                            {
                                isAntiAir = true;
                            }
                            else
                            {
                                gunsDictionary.Add(singleStat.Key, singleStat.Value);
                                continue;
                            }
                        }

                        atbaGuns.Add(singleStat.Key, singleStat.Value);
                    }
                    else
                    {
                        gunsDictionary.Add(singleStat.Key, singleStat.Value);
                    }
                }
                else
                {
                    gunsDictionary.Add(singleStat.Key, singleStat.Value);

                    // this is needed because there are AA modules with no AA. WG WHY?!
                    if (!isAntiAir && singleStat.Key.Equals("prioritySectorPhases"))
                    {
                        isAntiAir = true;
                    }
                }
            }

            //insert the guns with their own key
            if (!string.IsNullOrEmpty(gunsName))
            {
                gunsDictionary.Add(gunsName, atbaGuns);
            }

            if (isAntiAir)
            {
                gunsDictionary.Add("isAA", true);
            }

            keysToMove.Add(module.Key, gunsDictionary);
        }

        return keysToMove;
    }

    private static List<SortedDictionary<string, object>> CustomConsumableProcessing(IEnumerable<SortedDictionary<string, object>> nationEntries)
    {
        var filteredEntries = new List<SortedDictionary<string, object>>();

        foreach (var consumableData in nationEntries)
        {
            var variants = consumableData
                .Where(dataPair => !dataPair.Key.Equals("typeinfo", StringComparison.OrdinalIgnoreCase))
                .Where(dataPair => dataPair.Value is Dictionary<string, object>)
                .ToDictionary(x => x.Key, x => x.Value);

            consumableData.Add("variants", variants);

            foreach (var keyToRemove in variants.Keys)
            {
                consumableData.Remove(keyToRemove);
            }

            filteredEntries.Add(consumableData);
        }

        return filteredEntries;
    }

    private static List<SortedDictionary<string, object>> CustomShipProcessing(IEnumerable<SortedDictionary<string, object>> nationEntries)
    {
        var filteredEntries = new List<SortedDictionary<string, object>>();

        foreach (SortedDictionary<string, object> shipData in nationEntries)
        {
            var shipType = shipData["group"];
            var shipClass = ConvertDataValue(shipData["typeinfo"])["species"];

            //skip completely the ship that are not relevant
            if (shipClass.Equals("Auxiliary") || shipType.Equals("clan") || shipType.Equals("disabled") ||
                shipType.Equals("preserved") || shipType.Equals("unavailable") || shipType.Equals("event"))
            {
                continue;
            }

            var keysToMove = new Dictionary<string, object>();


            var upgradeInfo = shipData["ShipUpgradeInfo"] as Dictionary<string, object> ?? throw new InvalidOperationException();
            var upgradeDetailEntries = upgradeInfo.Values.OfType<Dictionary<string, object>>().ToList();
            List<string> components = upgradeDetailEntries
                .Select(detailEntry => ConvertDataValue(detailEntry["components"]))
                .SelectMany(componentDict => componentDict.Values)
                .Cast<ArrayList>()
                .SelectMany(x => x.Cast<string>())
                .Distinct().ToList();

            //WARNING: this works on the assumptions that only modules contains "_" as character. It does seems to be always the case, but you never know with WG.
            // A more solid way could be by checking some of the inner dictionaries and such, but it would means checking all the stats for every key.
            // UPDATE: WG is obviously dumb, so for now, there is RetardedModulesNames where to put the naming exceptions wg used in the past. Let's hope they decided on a standard naming convention now.
            // UPDATE2: WG does use even more naming exceptions so now modules are extracted directly from the ship upgrade info property.
            var modules = shipData.Where(dataPair => components.Contains(dataPair.Key)).ToDictionary(x => x.Key, x => x.Value);
            if (modules.Count > 0)
            {
                var aggregatedModules = AggregateGuns(modules);
                keysToMove = keysToMove.Union(aggregatedModules).ToDictionary(x => x.Key, x => x.Value);
            }

            SortedDictionary<string, object> moduleArmaments = new(keysToMove);
            shipData.Add(ModuleContainerName, moduleArmaments);

            foreach (string keyToRemove in keysToMove.Keys)
            {
                shipData.Remove(keyToRemove);
            }

            filteredEntries.Add(shipData);
        }

        return filteredEntries;
    }

    /// <summary>
    /// Sorts numbers by value, ahead of everything else, and everything else by its text in ordinal order.
    /// </summary>
    private sealed class UnpickledKeyComparer : IComparer<object?>
    {
        public static readonly UnpickledKeyComparer Instance = new();

        public int Compare(object? x, object? y)
        {
            bool xIsNumber = TryGetNumber(x, out double xNumber);
            bool yIsNumber = TryGetNumber(y, out double yNumber);
            if (xIsNumber && yIsNumber)
            {
                return xNumber.CompareTo(yNumber);
            }

            if (xIsNumber != yIsNumber)
            {
                return xIsNumber ? -1 : 1;
            }

            return string.CompareOrdinal(Convert.ToString(x, CultureInfo.InvariantCulture), Convert.ToString(y, CultureInfo.InvariantCulture));
        }

        private static bool TryGetNumber(object? value, out double number)
        {
            switch (value)
            {
                case int or long or short or byte or sbyte or uint or ulong or ushort or float or double or decimal:
                    number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                    return true;
                case System.Numerics.BigInteger bigInteger:
                    number = (double)bigInteger;
                    return true;
                default:
                    number = 0;
                    return false;
            }
        }
    }

    private sealed record TypeUnpackResult(Dictionary<string, List<WgObject>> RefinedData, Dictionary<string, List<SortedDictionary<string, object>>>? UnfilteredData);

    private sealed record NationUnpackResult(List<WgObject> RefinedData, List<SortedDictionary<string, object>>? UnfilteredData);

    public sealed record FilterAndConvertResult(Dictionary<string, Dictionary<string, List<WgObject>>> RefinedData, Dictionary<string, Dictionary<string, List<SortedDictionary<string, object>>>>? UnfilteredData);
}
