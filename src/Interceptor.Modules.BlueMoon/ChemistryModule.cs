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
             "storedVol","maxVol","beakerTransferAmounts","chemicals","beakerContents","storedContents"],
            "Available chemicals, dosage, beaker, storage, energy and pH"), Read)
    ];
    private static ChemicalQuantity[]? Contents(JsonElement d,string name) =>
        Objects(Get(d,name),x=>new ChemicalQuantity(Text(x,"id")??"",Text(x,"name"),Number(x,"volume"),Number(x,"pH")))
            ?.Where(x=>x.Id.StartsWith("/datum/reagent/",StringComparison.Ordinal)).ToArray();
    private static ChemDispenserReading Read(JsonElement d)
    {
        var amounts=Get(d,"beakerTransferAmounts");
        var values=amounts.ValueKind switch {
            JsonValueKind.Array=>amounts.EnumerateArray().ToArray(),
            JsonValueKind.Object=>amounts.EnumerateObject().Select(x=>x.Value).ToArray(),
            _=>null
        };
        return new(Integer(d,"dispenserType"),Integer(d,"manipulatorTier"),Flag(d,"isDrinkDispenser"),
            Flag(d,"isBeakerLoaded"),Flag(d,"canStore"),
            Get(d,"recordingRecipe").ValueKind is not (JsonValueKind.Null or JsonValueKind.False),
            Integer(d,"amount"),Integer(d,"stepAmount"),Number(d,"energy"),Number(d,"maxEnergy"),
            Number(d,"beakerCurrentVolume"),Number(d,"beakerMaxVolume"),Number(d,"beakerCurrentpH"),
            Number(d,"storedVol"),Number(d,"maxVol"),
            values?.Select(Integer).OfType<int>().Where(x=>x>0).Distinct().ToArray(),
            Objects(Get(d,"chemicals"),x=>new DispenserChemical(Text(x,"id")??"",Text(x,"title"),Number(x,"pH"),Text(x,"category")))
                ?.Where(x=>x.Id.Length>0).ToArray(),Contents(d,"beakerContents"),Contents(d,"storedContents"));
    }
}
