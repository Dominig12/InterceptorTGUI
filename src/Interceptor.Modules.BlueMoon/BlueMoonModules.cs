using Interceptor.Core;
using Interceptor.Core.Datasets;
using Interceptor.Core.Modules;
using Interceptor.Modules.Navigation;
using Interceptor.Modules.Personnel;
using Interceptor.Modules.Engineering;
using Interceptor.Modules.Atmospherics;

namespace Interceptor.Modules.BlueMoon
{
    public static class BlueMoonModules
    {
        public static ModuleCatalog Create() => new(new IInterceptorModule[]
        {
            new NavigationModule(), new PersonnelModule(), new EngineeringModule(), new AtmosphericsModule()
        });
    }
}

// Source-compatible helpers for repository tools and tests referencing the composition assembly.
namespace Interceptor.Core
{
    public static class BuiltInInterfaceCatalog
    {
        public static InterfaceRegistry Create()=>Interceptor.Modules.BlueMoon.BlueMoonModules.Create().Registry;
    }
    public static class BlueMoonProfile
    {
        public static IEnumerable<IStateProjection> CreateProjections()=>
            Interceptor.Modules.BlueMoon.BlueMoonModules.Create().Projections();
        public static IEnumerable<IStateProjection> CreateProjections(InterfaceRegistry registry)=>
            registry.Definitions.Select(d=>new FieldProjection(d.Module,d.Dataset,d.Interfaces.ToArray(),d.Fields.ToArray()));
    }
}
namespace Interceptor.Core.Datasets
{
    public static class BlueMoonDatasets
    {
        public static IEnumerable<IDatasetNormalizer> Create()=>
            Interceptor.Modules.BlueMoon.BlueMoonModules.Create().Normalizers();
    }
}
