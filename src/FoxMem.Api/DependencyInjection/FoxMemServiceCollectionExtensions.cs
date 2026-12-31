using FoxMem.ModelManagement;
using System.Net.Http.Headers;
using FoxMem.Api.BackgroundServices;
using FoxMem.Application.Memory;
using FoxMem.Core.Abstractions;
using FoxMem.Providers;
using FoxMem.Providers.Abstractions;
using FoxMem.Providers.OpenAI;
using FoxMem.Storage.Sqlite;
using Microsoft.Data.Sqlite;

namespace FoxMem.Api.DependencyInjection;

public static class FoxMemServiceCollectionExtensions
{
    /// <summary>The key of a memory search that never uses the chat model to rerank its results.</summary>
    internal const string ResolutionCandidates = "resolution-candidates";

    public static IServiceCollection AddFoxMemStorage(this IServiceCollection services, string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);

        var connectionString =
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                ForeignKeys = true
            }.ToString();

        services.AddSingleton(new SqliteMemoryStore(connectionString));
        services.AddSingleton(new SqliteBackup(databasePath));

        services.AddSingleton<IChatSessionStore>(_ => new SqliteChatSessionStore(connectionString));
        services.AddSingleton<IMemoryStore>(
            provider => provider
                .GetRequiredService<SqliteMemoryStore>());

        services.AddSingleton<IVectorStore>(_ => new SqliteVectorStore(connectionString));
        services.AddSingleton<IMemoryCandidateStore>(
            provider =>
            {
                _ = provider.GetRequiredService<SqliteMemoryStore>();

                return new SqliteMemoryCandidateStore(connectionString);
            });

        services.AddSingleton<IMemoryCategoryStore>(
            provider =>
            {
                _ = provider.GetRequiredService<SqliteMemoryStore>();

                return new SqliteMemoryCategoryStore(connectionString);
            });

        services.AddSingleton<IMemoryResolutionStore>(
            provider =>
            {
                _ = provider.GetRequiredService<SqliteMemoryStore>();

                return new SqliteMemoryResolutionStore(connectionString);
            });

        return services;
    }

    public static IServiceCollection AddFoxMemProviders(this IServiceCollection services, IConfiguration configuration)
    {
        RegisterChatProvider(services, configuration);
        var onlineFolder = configuration["FoxMem:Online:Folder"] ?? OnlineAccess.DefaultFolder;
        services.AddSingleton(new OnlineAccess(onlineFolder));
        services.AddSingleton(new OnlineSpending(onlineFolder, TimeProvider.System));
        RegisterOnlineProviders(services);

        var embeddingSection = configuration.GetSection("FoxMem:Embeddings");

        if (embeddingSection.GetValue<bool>("Enabled"))
        {
            RegisterEmbeddingProvider(services, embeddingSection);
        }

        return services;
    }

    public static IServiceCollection AddFoxMemLearning(this IServiceCollection services)
    {
        services.AddSingleton<MemoryExtractionPolicy>();
        services.AddScoped<IMemoryExtractor, OpenAiMemoryExtractor>();
        services.AddScoped<MemoryLearningService>();
        services.AddSingleton<MemoryLearningQueue>();
        services.AddHostedService<MemoryLearningWorker>();
        services.AddSingleton<GeneralMemoryExtractionPolicy>();
        services.AddScoped<IGeneralMemoryExtractor, OpenAiGeneralMemoryExtractor>();
        services.AddScoped<MemoryCandidateLearningService>();

        return services;
    }

    public static IServiceCollection AddFoxMemRetrieval(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddScoped<MemoryContextBuilder>();
        services.AddScoped<OnlineMemorySelector>();

        var section = configuration.GetSection("FoxMem:Embeddings");

        if (!section.GetValue<bool>("Enabled"))
        {
            RegisterMemoryRetriever(
                services,
                configuration,
                provider => provider
                    .GetRequiredService<SqliteMemoryStore>());

            return services;
        }

        var minimumSimilarity = section.GetValue<double>("MinimumSimilarity", 0.60);

        if (!double.IsFinite(minimumSimilarity) || minimumSimilarity is < 0 or > 1)
        {
            throw new InvalidOperationException("Minimum similarity must be between 0 and 1.");
        }

        services.AddScoped<MemoryEmbeddingIndexer>();
        services.AddHostedService<MemoryEmbeddingWorker>();
        services.AddScoped<SemanticMemoryRetriever>(
            provider => new SemanticMemoryRetriever(
                provider.GetRequiredService<IMemoryStore>(),
                provider.GetRequiredService<IVectorStore>(),
                provider.GetRequiredService<IEmbeddingProvider>(),
                minimumSimilarity));

        services.AddScoped<StrictMemoryRetriever>(provider => new StrictMemoryRetriever(
            provider.GetRequiredService<SqliteMemoryStore>(),
            provider.GetRequiredService<SemanticMemoryRetriever>()));

        services.AddScoped<HybridMemoryRetriever>(provider =>
        {
            var logger = provider
                .GetRequiredService<
                    ILogger<HybridMemoryRetriever>>();

            return new HybridMemoryRetriever(
                provider.GetRequiredService<SqliteMemoryStore>(),
                provider.GetRequiredService<SemanticMemoryRetriever>(),
                exception => logger.LogWarning(
                    "Semantic search unavailable ({ExceptionType}). Using keyword search.",
                    exception.InnerException?.GetType().Name));
        });

        RegisterMemoryRetriever(
            services,
            configuration,
            provider => provider
                .GetRequiredService<HybridMemoryRetriever>());

        return services;
    }

    private static void RegisterChatProvider(IServiceCollection services, IConfiguration configuration)
    {
        var server = configuration["FoxMem:Models:Server"];
        if (!string.IsNullOrWhiteSpace(server))
        {
            var folder = configuration["FoxMem:Models:Folder"] ?? ModelLibrary.DefaultFolder;
            services.AddSingleton(_ => new ModelLibrary(folder, configuration["FoxMem:Models:Chat"]));
            services.AddSingleton(sp => new ModelRuntime(sp.GetRequiredService<ModelLibrary>(), server));
            services.AddSingleton(sp => new ModelDownloads(sp.GetRequiredService<ModelLibrary>(),
                new HttpClient(new HttpClientHandler { UseCookies = false })));
            services.AddHttpClient<ILlmProvider, LocalChatProvider>(client =>
            {
                client.BaseAddress = new Uri("http://127.0.0.1:8080/v1/");
                client.Timeout = Timeout.InfiniteTimeSpan;
            }).ConfigurePrimaryHttpMessageHandler(CreateLocalHttpHandler);
            return;
        }

        var baseUrl = configuration["FoxMem:Provider:BaseUrl"] ?? "http://127.0.0.1:8080/v1/";

        var baseUri = GetLocalProviderUri(baseUrl);

        services
            .AddHttpClient<
                ILlmProvider,
                OpenAiCompatibleProvider>(client =>
            {
                client.BaseAddress = baseUri;
                client.Timeout = Timeout.InfiniteTimeSpan;

                var apiKey = configuration["FoxMem:Provider:ApiKey"];

                if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                }
            })
            .ConfigurePrimaryHttpMessageHandler(CreateLocalHttpHandler);
    }

    private static void RegisterOnlineProviders(IServiceCollection services)
    {
        // Anthropic's package also reads keys, addresses and extra headers from these. FoxMem must only use its own.
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>()
            .Where(name => name.StartsWith("ANTHROPIC_", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            Environment.SetEnvironmentVariable(name, null);
        }

        services.AddSingleton<IOnlineChatProvider>(provider => new AnthropicChatProvider(
            CreateOnlineNetwork(),
            provider.GetRequiredService<OnlineAccess>(),
            provider.GetRequiredService<OnlineSpending>(),
            provider.GetRequiredService<ILogger<AnthropicChatProvider>>()));
        services.AddSingleton<IOnlineChatProvider>(provider => new OpenAiChatProvider(
            CreateOnlineNetwork(),
            provider.GetRequiredService<OnlineAccess>(),
            provider.GetRequiredService<OnlineSpending>(),
            provider.GetRequiredService<ILogger<OpenAiChatProvider>>()));
    }

    private static SocketsHttpHandler CreateOnlineNetwork() => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(30),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    };

    private static void RegisterEmbeddingProvider(IServiceCollection services, IConfigurationSection section)
    {
        var baseUrl = section["BaseUrl"] ?? "http://127.0.0.1:8081/v1/";

        var baseUri = GetLocalProviderUri(baseUrl);

        var options = new EmbeddingProviderOptions(
            Model: section["Model"] ?? throw new InvalidOperationException("Embedding model is required."),

            SpaceId: section["SpaceId"] ?? throw new InvalidOperationException("Embedding space ID is required."),

            Dimensions: section.GetValue<int>("Dimensions"),

            DocumentPrefix:
                section["DocumentPrefix"] ?? "",

            QueryPrefix:
                section["QueryPrefix"] ?? "");

        if (options.Dimensions <= 0)
        {
            throw new InvalidOperationException("Embedding dimensions must be positive.");
        }

        services.AddSingleton(options);

        services
            .AddHttpClient<
                IEmbeddingProvider,
                OpenAiEmbeddingProvider>(client =>
            {
                client.BaseAddress = baseUri;
                client.Timeout = TimeSpan.FromSeconds(30);

                // The launcher gives its managed embedding server a key so other local programs cannot use it.
                // A custom embedding server with no key configured keeps working.
                var apiKey = section["ApiKey"];
                if (!string.IsNullOrWhiteSpace(apiKey))
                {
                    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                }
            })
            .ConfigurePrimaryHttpMessageHandler(CreateLocalHttpHandler);
    }

    private static Uri GetLocalProviderUri(string baseUrl)
    {
        var uri = new Uri(baseUrl.TrimEnd('/') + "/", UriKind.Absolute);

        if (!uri.IsLoopback || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new InvalidOperationException("FoxMem requires a local provider.");
        }

        return uri;
    }

    private static HttpMessageHandler CreateLocalHttpHandler()
    {
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false
        };
    }

    private static void RegisterMemoryRetriever(
        IServiceCollection services,
        IConfiguration configuration,
        Func<IServiceProvider, IMemoryRetriever> createInner)
    {
        services.AddKeyedScoped<IMemoryRetriever>(ResolutionCandidates, (provider, _) => createInner(provider));

        var section = configuration.GetSection("FoxMem:Reranking");

        if (!section.GetValue<bool>("Enabled"))
        {
            services.AddScoped<IMemoryRetriever>(createInner);
            return;
        }

        var model = section["Model"];

        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException("Reranking model is required.");
        }

        var candidateLimit = section.GetValue<int>("CandidateLimit", 10);

        if (candidateLimit is < 1 or > 20)
        {
            throw new InvalidOperationException("Reranking candidate limit must be between 1 and 20.");
        }

        services.AddSingleton(
            new MemoryRerankerOptions(Model: model, EnableThinking: section.GetValue<bool?>("EnableThinking")));

        services.AddScoped<IMemoryReranker, OpenAiMemoryReranker>();
        services.AddScoped<IMemoryRetriever>(provider =>
        {
            var logger = provider.GetRequiredService<ILogger<RerankingMemoryRetriever>>();

            return new RerankingMemoryRetriever(
                createInner(provider),
                provider.GetRequiredService<IMemoryReranker>(),
                exception => logger.LogWarning(
                    "Memory reranking failed ({ExceptionType}). Continuing without memory context.",
                    exception.GetType().Name),
                candidateLimit);
        });
    }

    public static IServiceCollection AddFoxMemResolution(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("FoxMem:Resolution");

        if (!section.GetValue<bool>("Enabled"))
        {
            return services;
        }

        var model = section["Model"];

        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException("Memory resolution model is required.");
        }

        var comparisonLimit = section.GetValue<int>("ComparisonLimit", 8);

        if (comparisonLimit is < 1 or > 20)
        {
            throw new InvalidOperationException("Comparison limit must be between 1 and 20.");
        }

        services.AddSingleton(
            new MemoryResolverOptions(Model: model, EnableThinking: section.GetValue<bool?>("EnableThinking")));

        services.AddScoped<IMemoryResolver, OpenAiMemoryResolver>();
        services.AddScoped<IMemoryCategoriser, OpenAiMemoryCategoriser>();
        services.AddScoped<MemoryResolutionService>(provider =>
            new MemoryResolutionService(
                provider.GetRequiredService<IMemoryStore>(),
                provider.GetRequiredKeyedService<IMemoryRetriever>(ResolutionCandidates),
                provider.GetRequiredService<IMemoryResolver>(),
                comparisonLimit));

        return services;
    }
}
