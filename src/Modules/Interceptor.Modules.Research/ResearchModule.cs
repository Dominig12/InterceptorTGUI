using System.Text.Json;
using Interceptor.Core;
using Interceptor.Core.Datasets;
using Interceptor.Core.Modules;
using static Interceptor.Core.Datasets.DatasetJson;

namespace Interceptor.Modules.Research;

/// <summary>BlueMoon research display contracts. Only current, visible node state is exported.
/// The compressed global static node/design catalog and action references are intentionally excluded.</summary>
public sealed class ResearchModule : IInterceptorModule
{
    public string Id => "research";
    public string Description => "Research network, server monitor and experimentor display contracts";
    public IReadOnlyList<DatasetRegistration> Datasets { get; } = Array.AsReadOnly(new DatasetRegistration[]
    {
        DatasetRegistration.Create<ResearchTechweb>(new("research","techweb",1,["Techweb","NtosTechweb"],
            ["web_org","sec_protocols","locked","researchable","points","points_last_tick","nodes"],
            "Visible research nodes and research-point balances"),Techweb),
        DatasetRegistration.Create<ResearchServerStatus>(new("research","servers",1,["RDServerControl"],
            ["total_servers","online_servers","network_count","total_income","emagged","servers"],
            "R&D server monitor"),Servers),
        DatasetRegistration.Create<ExperimentorReading>(new("research","experimentor",1,["Experimentor"],
            ["linked_console","loaded_item","is_relic","recently_experimented","boost_data"],
            "Experimentor display"),Experimentor),
        DatasetRegistration.Create<TelescienceReading>(new("research","telescience",1,["Telesci"],
            ["telepad","inserted_gps","temp_msg","rotation","angle","power_possible","crystals","z_coord","last_tele_data"],
            "Telescience telepad control display"),Telescience)
    });

    // BYOND sends empty associative lists as [] in some paths.
    private static bool IsMap(JsonElement value) => value.ValueKind==JsonValueKind.Object ||
        value.ValueKind==JsonValueKind.Array&&value.GetArrayLength()==0;
    private static IEnumerable<string> Keys(JsonElement value) => value.ValueKind==JsonValueKind.Object
        ? value.EnumerateObject().Select(p=>p.Name) : Enumerable.Empty<string>();

    private static ResearchPointBalance[]? Balances(JsonElement points,JsonElement rates)
    {
        if(!IsMap(points)&&!IsMap(rates))return null;
        return Keys(points).Concat(Keys(rates)).Distinct(StringComparer.Ordinal)
            .Select(k=>new ResearchPointBalance(k,Number(points,k),Number(rates,k))).ToArray();
    }
    private static ResearchCost[]? Costs(JsonElement value) => IsMap(value)
        ? Keys(value).Select(k=>new ResearchCost(k,Number(value,k))).ToArray() : null;

    private static ResearchTechweb Techweb(JsonElement d)
    {
        var locked=Flag(d,"locked");
        // Fail closed on locked/unknown state. No derived research data from a locked display.
        if(locked!=false)return new(null,null,locked,null,null,null);
        var nodes=Objects(Get(d,"nodes"),n=>new ResearchNode(
            Identifier(Get(n,"id"))??"",Integer(n,"tier"),Flag(n,"can_unlock"),Costs(Get(n,"costs"))));
        return new(Text(d,"web_org"),Flag(d,"sec_protocols"),locked,Flag(d,"researchable"),
            Balances(Get(d,"points"),Get(d,"points_last_tick")),
            nodes?.Where(n=>!string.IsNullOrWhiteSpace(n.Id)).ToArray());
    }

    private static ResearchServerStatus Servers(JsonElement d) => new(
        Integer(d,"total_servers"),Integer(d,"online_servers"),Integer(d,"network_count"),
        Number(d,"total_income"),Flag(d,"emagged"),
        Objects(Get(d,"servers"),s=>new ResearchServer(Identifier(Get(s,"id")),Text(s,"network"),
            Flag(s,"connected"),Text(s,"location"),Number(s,"income"),Number(s,"temperature"),
            Number(s,"temp_high"),Number(s,"temp_critical"),Text(s,"status"))));

    private static ExperimentorReading Experimentor(JsonElement d) => new(
        Flag(d,"linked_console"),Text(d,"loaded_item"),Flag(d,"is_relic"),
        Flag(d,"recently_experimented"),
        Objects(Get(d,"boost_data"),b=>new ResearchBoost(Text(b,"name"),Number(b,"points"),Text(b,"status"))));
    private static TelescienceReading Telescience(JsonElement d) => new(
        Flag(d,"telepad"),Flag(d,"inserted_gps"),Number(d,"rotation"),Number(d,"angle"),
        Integer(d,"z_coord"),Integer(d,"crystals"),
        ArrayOf(Get(d,"power_possible"),p=>p.ValueKind==JsonValueKind.Array&&p.GetArrayLength()==2&&
            Integer(p[0]) is int power&&Integer(p[1]) is int state&&state is >=0 and <=2
            ? new TelepadPowerOption(power,state) : null)?.OfType<TelepadPowerOption>().ToArray(),
        ArrayOf(Get(d,"temp_msg"),p=>Text(p)),ArrayOf(Get(d,"last_tele_data"),p=>Text(p)));
}
