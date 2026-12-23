using System.Collections;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Search.Tests;

namespace soft.square.net.WebApi.Modules.Search.IntegrationTests;

/// <summary>
/// The module unloads: its build output is loaded the way the platform loads it (a collectible AssemblyLoadContext
/// that takes the module's own files, the host-shared ones coming from the default context), a content event is
/// indexed and searched for (Content client, index client and every JSON path), then the container is disposed and the
/// context unloaded. A static, a serializer cache or a timer that outlived the module would keep the context alive and
/// fail the test.
/// </summary>
public sealed class ModuleUnloadTests
{
    private const string Root = "soft.square.net.WebApi.Modules.Search";

    [Fact]
    public async Task The_module_unloads_after_it_indexed_and_searched()
    {
        var cluster = TestCluster.Url;
        var output = ModuleOutput();
        File.Exists(Path.Combine(output, $"{Root}.Infrastructure.dll")).ShouldBeTrue($"Build the module first: {output}");
        var prefix = $"u{Guid.NewGuid():N}"[..13];
        using var content = new FakeContent();
        using var ollama = new FakeOllama();
        content.Posts[("acme", "river")] = [Fixtures.Post("river", "en", "The river floods", "Heavy rains fell all night and the river flooded the villages, farmers were evacuated and the dam was opened.")];

        try
        {
            var context = await LoadUseAndUnloadAsync(output, cluster, content.Url, ollama.Url, prefix);

            for (var i = 0; context.IsAlive && i < 40; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Task.Delay(100, TestContext.Current.CancellationToken);
            }

            context.IsAlive.ShouldBeFalse("Something still holds the module's AssemblyLoadContext.");
        }
        finally
        {
            await TestCluster.DeleteAsync(prefix);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference> LoadUseAndUnloadAsync(string output, string cluster, string contentUrl, string ollamaUrl, string prefix)
    {
        var context = new ModuleContext(output);
        var infrastructure = context.LoadFromAssemblyPath(Path.Combine(output, $"{Root}.Infrastructure.dll"));
        var useCases = context.LoadFromAssemblyName(new AssemblyName($"{Root}.UseCases"));
        useCases.Location.ShouldStartWith(output, Case.Insensitive); // the module's copy, not the test's
        Type Use(string name) => useCases.GetType($"{Root}.UseCases.{name}", throwOnError: true)!;

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOptions();
        services.AddScoped<ITenantContext>(_ => new FixedTenant("acme"));
        infrastructure.GetType($"{Root}.Infrastructure.InfrastructureServiceExtensions", throwOnError: true)!
            .GetMethod("AddInfrastructureServices")!.Invoke(null, [services]);
        // What the Web project's ServiceConfigs adds.
        services.AddScoped(Use("TenantIndex"));
        services.AddScoped(Use("Indexing.PostIndexer"));
        services.AddScoped(Use("Events.PublicationHandler"));
        services.AddScoped(Use("Indexing.TournamentIndexer"));
        services.AddScoped(Use("Events.TournamentHandler"));
        services.AddScoped(Use("Indexing.PropertyIndexer"));
        services.AddScoped(Use("Events.PropertyHandler"));
        services.AddScoped(Use("Query.SearchPostsHandler"));
        services.AddScoped(Use("Query.SimilarTextHandler"));
        services.AddScoped(Use("Indexing.ReindexHandler"));

        await using (var provider = services.BuildServiceProvider())
        {
            var options = provider.GetRequiredService(typeof(IOptions<>).MakeGenericType(Use("SearchOptions")));
            var values = options.GetType().GetProperty("Value")!.GetValue(options)!;
            foreach (var (name, value) in new[] { ("OpenSearchUrl", cluster), ("ApiBaseUrl", contentUrl), ("IndexPrefix", prefix) })
                values.GetType().GetProperty(name)!.SetValue(values, value);
            // Embeddings on, against a fake Ollama: the module's own Ollama client, M.E.AI and the vector paths are loaded too.
            var embeddings = values.GetType().GetProperty("Embeddings")!.GetValue(values)!;
            foreach (var (name, value) in new[] { ("Endpoint", ollamaUrl), ("Model", "concept-5") })
                embeddings.GetType().GetProperty(name)!.SetValue(embeddings, value);
            embeddings.GetType().GetProperty("BackgroundPauseMs")!.SetValue(embeddings, 1);
            values.GetType().GetProperty("MinVectorScore")!.SetValue(values, 0.75);

            await using var scope = provider.CreateAsyncScope();
            var envelope = new IntegrationEnvelope(Guid.NewGuid(), "content.post-published.v1", "acme", "post:1",
                DateTimeOffset.UtcNow, "c", "content",
                JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["publicId"] = "river" }));
            var handler = (IIntegrationEventHandler)scope.ServiceProvider.GetRequiredService(Use("Events.PublicationHandler"));
            await handler.HandleAsync(envelope, TestContext.Current.CancellationToken);

            var query = Activator.CreateInstance(Use("Query.SearchPostsQuery"), "river", null, null, null, 1, 20, null)!;
            var page = await SendAsync(scope.ServiceProvider, "Query.SearchPostsHandler", query);
            ((IEnumerable)page.GetType().GetProperty("Items")!.GetValue(page)!).Cast<object>().ShouldNotBeEmpty();
            page.GetType().GetProperty("Mode")!.GetValue(page).ShouldBe("hybrid"); // the vectors were made and used

            // A draft's passages and a rebuild (alias swap) too.
            var similar = Activator.CreateInstance(Use("Query.SimilarTextQuery"), "The river flooded the villages after the storm", null, 5, 5, 600, 4000, null, null)!;
            var found = await SendAsync(scope.ServiceProvider, "Query.SimilarTextHandler", similar);
            ((IEnumerable)found.GetType().GetProperty("Passages")!.GetValue(found)!).Cast<object>().ShouldNotBeEmpty();
            var step = await SendAsync(scope.ServiceProvider, "Indexing.ReindexHandler", Activator.CreateInstance(Use("Indexing.ReindexCommand"), (string?)null)!);
            step.GetType().GetProperty("Cursor")!.GetValue(step).ShouldNotBeNull();

            async Task<object> SendAsync(IServiceProvider services, string handlerType, object message)
            {
                var handler = services.GetRequiredService(Use(handlerType));
                var pending = handler.GetType().GetMethod("Handle")!.Invoke(handler, [message, CancellationToken.None])!;
                var task = (Task)pending.GetType().GetMethod("AsTask")!.Invoke(pending, null)!;
                await task;
                var result = task.GetType().GetProperty("Result")!.GetValue(task)!;
                return result.GetType().GetProperty("Value")!.GetValue(result)!;
            }
        }

        ClearFrameworkCaches(context);
        var weak = new WeakReference(context);
        context.Unload();
        return weak;
    }

    /// <summary>
    /// What the host does before it unloads a module (WebApi/Modularity/FrameworkCaches): the framework's own caches
    /// that remember types, System.Text.Json's among them, are cleared through their hot-reload hooks.
    /// </summary>
    private static void ClearFrameworkCaches(AssemblyLoadContext context)
    {
        var types = context.Assemblies.SelectMany(a => a.GetTypes()).ToArray();
        foreach (var handler in AppDomain.CurrentDomain.GetAssemblies()
                     .Where(a => !a.IsCollectible && !a.IsDynamic)
                     .SelectMany(a => a.GetCustomAttributes<MetadataUpdateHandlerAttribute>()))
            handler.HandlerType
                .GetMethod("ClearCache", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, [typeof(Type[])])
                ?.Invoke(null, [types]);
    }

    /// <summary>The module's files from its folder; everything else (the host-shared assemblies) from the default context.</summary>
    private sealed class ModuleContext(string folder) : AssemblyLoadContext("search-unload-test", isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName name)
        {
            var path = Path.Combine(folder, name.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }

    /// <summary>src/WebApi.Modules.Search.Web/bin/{configuration}/net10.0/: what the playground and the package take.</summary>
    private static string ModuleOutput()
    {
        var here = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
        var framework = here.Name;
        var configuration = here.Parent!.Name;
        var repo = here;
        while (repo is not null && !Directory.Exists(Path.Combine(repo.FullName, "src", "WebApi.Modules.Search.Web"))) repo = repo.Parent;
        repo.ShouldNotBeNull("The repository root was not found above the test output.");
        return Path.Combine(repo.FullName, "src", "WebApi.Modules.Search.Web", "bin", configuration, framework) + Path.DirectorySeparatorChar;
    }
}
