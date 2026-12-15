using System.Text.Json;
using static Interceptor.Core.Datasets.DatasetJson;

namespace Interceptor.Core.Datasets;

public sealed record DispenserChemical(string Id,string? Name,double? PH,string? Category)
{
    public string? ReagentColor { get; init; }
}
public sealed record ChemicalQuantity(string Id,string? Name,double? Volume,double? PH)
{
    public string? ReagentColor { get; init; }
}
public sealed record ChemDispenserReading(int? DispenserType,int? ManipulatorTier,bool? IsDrinkDispenser,
    bool? IsBeakerLoaded,bool? CanStore,bool Recording,int? Amount,int? StepAmount,
    double? Energy,double? MaxEnergy,double? BeakerVolume,double? BeakerCapacity,double? BeakerPH,
    double? StoredVolume,double? StorageCapacity,int[]? TransferAmounts,
    DispenserChemical[]? Chemicals,ChemicalQuantity[]? Beaker,ChemicalQuantity[]? Storage)
{
    public bool? IsEmagged { get; init; }
    public string? PhAcidName { get; init; }
    public double? PhAcidPH { get; init; }
    public string? PhBaseName { get; init; }
    public double? PhBasePH { get; init; }
}

public static class ChemDispenserControls
{
    // AmountControls in BlueMoon uses AMOUNT_PRESETS for an empty DM list.
    // An absent field can also mean the capture policy excludes it.
    public static int[]? TransferAmounts(JsonElement data)
    {
        var amounts = Get(data, "beakerTransferAmounts");
        JsonElement[]? values = amounts.ValueKind switch
        {
            JsonValueKind.Array => amounts.EnumerateArray().ToArray(),
            JsonValueKind.Object => amounts.EnumerateObject().Select(x => x.Value).ToArray(),
            _ => null
        };
        if (values is { Length: 0 } && Flag(data, "isBeakerLoaded") == true)
            return [1, 5, 10, 15, 20, 25, 30, 40, 50, 60];
        return values?.Select(Integer).OfType<int>().Where(x => x > 0).Distinct().ToArray();
    }

    public static bool Recording(JsonElement data)
    {
        var value = Get(data, "recordingRecipe");
        // BlueMoon sends a list (even when empty) while recording. Missing state is unsafe.
        return value.ValueKind is not (JsonValueKind.Null or JsonValueKind.False)
            && !(value.ValueKind == JsonValueKind.Number && Number(value) == 0);
    }
}
