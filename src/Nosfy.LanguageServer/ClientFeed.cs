using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MiniDsl.LanguageServer.Server;
using Newtonsoft.Json.Linq;
using Nosfy.ExampleRunner;

namespace Nosfy.LanguageServer
{
    /// <summary>
    /// Packages that the editor downloads, for a server that can't or shouldn't reach a feed,
    /// such as one hosted for a browser. The server never reads nuget.config's feeds; it asks the
    /// client for each package it needs:
    /// <list type="bullet">
    /// <item><c>nuget/download</c> with <c>{ id, version }</c> gives <c>{ data }</c>, the .nupkg in
    /// base64, or null when there is no such package.</item>
    /// <item><c>nuget/versions</c> with <c>{ id }</c> gives <c>{ versions }</c>, the package's
    /// versions, empty when there is no such package.</item>
    /// </list>
    /// A client says it answers both with <c>capabilities.experimental.nugetPackages</c>.
    /// </summary>
    public sealed class ClientFeed : IPackageSource
    {
        /// <summary>Where the client's packages and their restores go, apart from the machine's own packages.</summary>
        public static string Directory { get; } = Path.Combine(Path.GetTempPath(), "Nosfy", "client-packages");

        /// <summary>How long the server waits for the client to download one package.</summary>
        private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

        private readonly DslClient _client;

        public ClientFeed(DslClient client) => _client = client;

        /// <summary>A feed in <see cref="Directory"/> of the packages <paramref name="client"/> downloads.</summary>
        public static PackageFeed For(DslClient client) => new(Directory, new ClientFeed(client));

        public async Task<byte[]?> DownloadAsync(string id, string version)
        {
            using var timeout = new CancellationTokenSource(Timeout);
            var result = await _client.RequestAsync<JToken?>("nuget/download", new { id, version }, timeout.Token);
            return result?["data"]?.Value<string>() is { } data ? Convert.FromBase64String(data) : null;
        }

        public async Task<IReadOnlyList<string>> VersionsAsync(string id)
        {
            using var timeout = new CancellationTokenSource(Timeout);
            var result = await _client.RequestAsync<JToken?>("nuget/versions", new { id }, timeout.Token);
            return (IReadOnlyList<string>?)result?["versions"]?.Values<string>().OfType<string>().ToList() ?? Array.Empty<string>();
        }
    }
}
