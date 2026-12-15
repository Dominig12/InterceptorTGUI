using System.Text.Json;
using Interceptor.Core;
using Interceptor.Core.Datasets;
using Interceptor.Core.Modules;
using static Interceptor.Core.Datasets.DatasetJson;

namespace Interceptor.Modules.BlueMoon;

public sealed class ChemistryModule : IInterceptorModule
{
    public string Id => "chemistry";
    public string Description => "Visible BlueMoon chemical dispenser state";
    public IReadOnlyList<DatasetRegistration> Datasets { get; } = [
        DatasetRegistration.Create<ChemDispenserReading>(new("chemistry","dispenser",1,["ChemDispenser"],
            ["dispenserType","manipulatorTier","isDrinkDispenser","isBeakerLoaded","canStore","recordingRecipe",
             "amount","stepAmount","energy","maxEnergy","beakerCurrentVolume","beakerMaxVolume","beakerCurrentpH",
             "storedVol","maxVol","beakerTransferAmounts","chemicals","beakerContents","storedContents",
             "isEmagged","phAcidName","phAcidPH","phBaseName","phBasePH"],
            "Available chemicals, dosage, beaker, storage, energy and pH"), Read)
    ];
    private static ChemicalQuantity[]? Contents(JsonElement d,string name) =>
        Objects(Get(d,name),x=>new ChemicalQuantity(Text(x,"id")??"",Text(x,"name"),Number(x,"volume"),Number(x,"pH"))
            { ReagentColor = Text(x, "reagentColor") })
            ?.Where(x=>x.Id.StartsWith("/datum/reagent/",StringComparison.Ordinal)).ToArray();
    private static ChemDispenserReading Read(JsonElement d)
    {
        return new(Integer(d,"dispenserType"),Integer(d,"manipulatorTier"),Flag(d,"isDrinkDispenser"),
            Flag(d,"isBeakerLoaded"),Flag(d,"canStore"),
            ChemDispenserControls.Recording(d),
            Integer(d,"amount"),Integer(d,"stepAmount"),Number(d,"energy"),Number(d,"maxEnergy"),
            Number(d,"beakerCurrentVolume"),Number(d,"beakerMaxVolume"),Number(d,"beakerCurrentpH"),
            Number(d,"storedVol"),Number(d,"maxVol"),
            ChemDispenserControls.TransferAmounts(d),
            Objects(Get(d,"chemicals"),x=>new DispenserChemical(Text(x,"id")??"",Text(x,"title"),Number(x,"pH"),Text(x,"category"))
                { ReagentColor = Text(x, "reagentColor") })
                ?.Where(x=>x.Id.Length>0).ToArray(),Contents(d,"beakerContents"),Contents(d,"storedContents"))
        {
            IsEmagged = Flag(d, "isEmagged"),
            PhAcidName = Text(d, "phAcidName"), PhAcidPH = Number(d, "phAcidPH"),
            PhBaseName = Text(d, "phBaseName"), PhBasePH = Number(d, "phBasePH")
        };
    }
}
