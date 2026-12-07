using System;
using System.Composition.Convention;
using System.Composition.Hosting;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Host;
using Microsoft.CodeAnalysis.Host.Mef;

namespace Nosfy.LanguageServer
{
    /// <summary>
    /// Roslyn's workspace services, for the workspace a run's fixes run in, in a browser as well. A
    /// rename fix finds references, and the find asks for the configuration of Roslyn's persistent
    /// storage. Roslyn's own configuration reads the process's file name, which a browser doesn't
    /// have. This host adds a configuration that names no storage location, so the find keeps its
    /// index in memory, as it does with Roslyn's own services in a workspace without storage.
    /// </summary>
    internal static class FixWorkspaceHost
    {
        /// <summary>Roslyn's interface for the configuration, which it keeps internal.</summary>
        private static readonly Type Configuration =
            typeof(Workspace).Assembly.GetType("Microsoft.CodeAnalysis.Host.IPersistentStorageConfiguration", throwOnError: true)!;

        public static HostServices Create()
        {
            // The export says which service it makes, as [ExportWorkspaceServiceFactory] would; the
            // host's layer comes before Roslyn's default.
            var conventions = new ConventionBuilder();
            conventions.ForType<StorageConfigurationFactory>()
                .Export<IWorkspaceServiceFactory>(export => export
                    .AddMetadata("ServiceType", Configuration.AssemblyQualifiedName)
                    .AddMetadata("Layer", ServiceLayer.Host)
                    .AddMetadata("WorkspaceKinds", Array.Empty<string>()))
                .Shared();

            var container = new ContainerConfiguration()
                .WithAssemblies(MefHostServices.DefaultAssemblies)
                .WithPart(typeof(StorageConfigurationFactory), conventions)
                .CreateContainer();
            return MefHostServices.Create(container);
        }

        public sealed class StorageConfigurationFactory : IWorkspaceServiceFactory
        {
            public IWorkspaceService CreateService(HostWorkspaceServices workspaceServices) =>
                (IWorkspaceService)DispatchProxy.Create(Configuration, typeof(NoStorage));
        }

        /// <summary>
        /// The configuration: no storage location (<c>TryGetStorageLocation</c> gives null) and no
        /// throwing when there is none (<c>ThrowOnFailure</c> is false).
        /// </summary>
        public class NoStorage : DispatchProxy
        {
            protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
                targetMethod?.ReturnType == typeof(bool) ? false : null;
        }
    }
}
