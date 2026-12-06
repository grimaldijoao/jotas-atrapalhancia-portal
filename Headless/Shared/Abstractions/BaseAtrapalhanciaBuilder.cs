using System.Reflection;

namespace Headless.Shared.Abstractions
{
    public abstract class BaseAtrapalhanciaBuilder<T>
    {
        private static Assembly? CurrentDomain_AssemblyResolve(object? sender, ResolveEventArgs args)
        {
            return AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(x => x.FullName == args.Name);
        }

        static BaseAtrapalhanciaBuilder() => AppDomain.CurrentDomain.AssemblyResolve += CurrentDomain_AssemblyResolve;

        protected virtual IEnumerable<MethodInfo> ProcessAssembly(string assemblyPath)
        {
            Assembly.Load(File.ReadAllBytes(Environment.CurrentDirectory + $"/Atrapalhancias/AtrapalhanciasBase.dll"));
            var atrapalhanciaAssembly = Assembly.Load(File.ReadAllBytes(assemblyPath));

            var atrapalhancias = atrapalhanciaAssembly.ExportedTypes.First(x => x.BaseType?.Name.Equals("BaseAtrapalhanciaGame", StringComparison.OrdinalIgnoreCase) == true);

            return atrapalhancias.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(p => p.ReturnType == typeof(Task) && p.CustomAttributes.Any(x => x.AttributeType.Name is "Atrapalhancia" or "AtrapalhanciaAttribute"));
        }

        protected abstract T ParseAtrapalhanciaAssemblies(IEnumerable<MethodInfo> taskMethodInfos);

        public T BuildAtrapalhanciasFromFile(string assemblyPath)
        {
            var taskMethodInfos = ProcessAssembly(assemblyPath);
            return ParseAtrapalhanciaAssemblies(taskMethodInfos);
        }
    }
}
