using System;

namespace BoldMigrate.Workers.Protocol
{
    /// <summary>
    /// Entry-point contract implemented by the isolated Word and PowerPoint RDL converter assemblies.
    /// Shared through <c>BoldMigrate.Workers.Protocol</c> so the host loads it in the default context
    /// and invokes plugins across isolated <c>AssemblyLoadContext</c> boundaries with no serialization overhead.
    /// </summary>
    public interface IOfficeConverterPlugin
    {
        OfficeWorkerResultDto Execute(OfficeWorkerRequest request, Action<OfficeWorkerEvent>? onEvent = null);
    }
}
