using System.Globalization;
using System.Text.Json;
using Interceptor.Core;
using Interceptor.Core.Datasets;
using Interceptor.Core.Modules;
using static Interceptor.Core.Datasets.DatasetJson;

namespace Interceptor.Modules.Personnel;

public sealed class PersonnelModule : IInterceptorModule
{
    public string Id => "personnel";
    public string Description => "Crew manifest display contracts";
    public IReadOnlyList<DatasetRegistration> Datasets { get; } = Array.AsReadOnly(new DatasetRegistration[]
    {
        DatasetRegistration.Create<CrewManifest>(new("personnel","manifest",1,["CrewManifest","NtosCrewManifest"],
            ["manifest","positions","department_names"],"Authorized manifest display"),Manifest)
    });

    private static CrewMember Member(JsonElement m) => new(Text(m,"name"),Text(m,"rank"),Flag(m,"head"));
    private static CrewMember[]? Members(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Array => Objects(v,Member),
        JsonValueKind.Object => v.EnumerateObject().Where(x=>x.Value.ValueKind==JsonValueKind.Object)
            .Select(x=>Member(x.Value)).ToArray(),
        _ => null
    };
    private static CrewManifest Manifest(JsonElement d)
    {
        var manifest=Get(d,"manifest");
        if(manifest.ValueKind!=JsonValueKind.Object)return new(null);
        var names=Get(d,"department_names");var positions=Get(d,"positions");
        return new(manifest.EnumerateObject().Select(p=>new CrewDepartment(p.Name,
            Text(names,p.Name),Integer(positions,p.Name),Members(p.Value))).ToArray());
    }
}
