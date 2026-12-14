namespace Interceptor.Core.Datasets;
public sealed record DispenserChemical(string Id,string? Name,double? PH,string? Category);
public sealed record ChemicalQuantity(string Id,string? Name,double? Volume,double? PH);
public sealed record ChemDispenserReading(int? DispenserType,int? ManipulatorTier,bool? IsDrinkDispenser,
    bool? IsBeakerLoaded,bool? CanStore,bool Recording,int? Amount,int? StepAmount,
    double? Energy,double? MaxEnergy,double? BeakerVolume,double? BeakerCapacity,double? BeakerPH,
    double? StoredVolume,double? StorageCapacity,int[]? TransferAmounts,
    DispenserChemical[]? Chemicals,ChemicalQuantity[]? Beaker,ChemicalQuantity[]? Storage);
