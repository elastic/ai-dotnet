// Licensed to Elasticsearch B.V under one or more agreements.
// Elasticsearch B.V licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Core.Search;
using Elastic.Clients.Elasticsearch.QueryDsl;
using Elastic.Transport;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;
using Microsoft.Extensions.VectorData.ProviderServices;

namespace Elastic.Elasticsearch.VectorData;

/// <summary>
/// Service for storing and retrieving vector records, that uses Elasticsearch as the underlying storage.
/// </summary>
/// <typeparam name="TRecord">The data model to use for adding, updating and retrieving data from storage.</typeparam>
#pragma warning disable CA1711 // Identifiers should not have incorrect suffix

public class ElasticsearchCollection<TKey, TRecord> :
    VectorStoreCollection<TKey, TRecord>,
    IKeywordHybridSearchable<TRecord>
    where TKey : notnull
    where TRecord : class
#pragma warning restore CA1711 // Identifiers should not have incorrect suffix
{
    /// <summary>The default options for vector search.</summary>
    private static readonly VectorSearchOptions<TRecord> DefaultVectorSearchOptions = new();

    /// <summary>The default options for hybrid vector search.</summary>
    private static readonly HybridSearchOptions<TRecord> DefaultKeywordVectorizedHybridSearchOptions = new();

    /// <summary>Metadata about vector store record collection.</summary>
    private readonly VectorStoreCollectionMetadata _collectionMetadata;

    /// <summary>Elasticsearch client that can be used to manage the collections and documents in an Elasticsearch store.</summary>
    private readonly MockableElasticsearchClient _elasticsearchClient;

    /// <summary>The model for this collection.</summary>
    private readonly CollectionModel _model;

    /// <summary>A mapper to use for converting between Elasticsearch record and consumer models.</summary>
    private readonly IElasticsearchMapper<TRecord, (string? id, JsonObject document)> _mapper;

    private readonly Fields _vectorFields;

    /// <summary>Whether the collection behaves as Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1.</summary>
    private readonly bool _semanticKernelConnectorCompatibility;

    /// <summary>
    /// Initializes a new instance of the <see cref="ElasticsearchCollection{TKey,TRecord}" /> class.
    /// </summary>
    /// <param name="elasticsearchClient">Elasticsearch client that can be used to manage the collections and documents in an Elasticsearch store.</param>
    /// <param name="name">The name of the collection that this <see cref="ElasticsearchCollection{TKey,TRecord}" /> will access.</param>
    /// <param name="ownsClient">A value indicating whether <paramref name="elasticsearchClient"/> is disposed when the collection is disposed.</param>
    /// <param name="options">Optional configuration options for this class.</param>
    /// <exception cref="ArgumentNullException">Thrown if the <paramref name="elasticsearchClient" /> is null.</exception>
    /// <exception cref="ArgumentException">Thrown for any misconfigured options.</exception>
    [RequiresDynamicCode("This constructor is incompatible with NativeAOT. For dynamic mapping via Dictionary<string, object?>, instantiate ElasticsearchDynamicCollection instead.")]
    [RequiresUnreferencedCode("This constructor is incompatible with trimming. For dynamic mapping via Dictionary<string, object?>, instantiate ElasticsearchDynamicCollection instead")]
    public ElasticsearchCollection(ElasticsearchClient elasticsearchClient, string name, bool ownsClient, ElasticsearchCollectionOptions? options = null)
#pragma warning disable CA2000
        : this(() => new MockableElasticsearchClient(elasticsearchClient, ownsClient), name, options)
#pragma warning restore CA2000
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ElasticsearchCollection{TKey, TRecord}"/> class.
    /// </summary>
    /// <param name="clientFactory">Elasticsearch client factory.</param>
    /// <param name="name">The name of the collection that this <see cref="ElasticsearchCollection{TKey, TRecord}"/> will access.</param>
    /// <param name="options">Optional configuration options for this class.</param>
    /// <exception cref="ArgumentNullException">Thrown if the <paramref name="clientFactory"/> is null.</exception>
    /// <exception cref="ArgumentException">Thrown for any misconfigured options.</exception>
    [RequiresDynamicCode("This constructor is incompatible with NativeAOT. For dynamic mapping via Dictionary<string, object?>, instantiate ElasticsearchDynamicCollection instead.")]
    [RequiresUnreferencedCode("This constructor is incompatible with trimming. For dynamic mapping via Dictionary<string, object?>, instantiate ElasticsearchDynamicCollection instead")]
    internal ElasticsearchCollection(Func<MockableElasticsearchClient> clientFactory, string name, ElasticsearchCollectionOptions? options = null)
        : this(
            clientFactory,
            name,
            static (client, options) => typeof(TRecord) == typeof(Dictionary<string, object?>)
                ? throw new NotSupportedException(VectorDataStrings.NonDynamicCollectionWithDictionaryNotSupported(typeof(ElasticsearchDynamicCollection)))
                : new ElasticsearchModelBuilder(client.ElasticsearchClient.ElasticsearchClientSettings).Build(typeof(TRecord), typeof(TKey), options.Definition, options.EmbeddingGenerator),
            options)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="ElasticsearchCollection{TKey,TRecord}" /> class.
    /// </summary>
    /// <param name="clientFactory">Elasticsearch client factory.</param>
    /// <param name="name">The name of the collection that this <see cref="ElasticsearchCollection{TKey,TRecord}" /> will access.</param>
    /// <param name="options">Optional configuration options for this class.</param>
    /// <exception cref="ArgumentNullException">Thrown if the <paramref name="clientFactory" /> is null.</exception>
    /// <exception cref="ArgumentException">Thrown for any misconfigured options.</exception>
    internal ElasticsearchCollection(
        Func<MockableElasticsearchClient> clientFactory,
        string name,
        Func<MockableElasticsearchClient, ElasticsearchCollectionOptions, CollectionModel> modelFactory,
        ElasticsearchCollectionOptions? options = null)
    {
        // Verify.
        Verify.NotNull(clientFactory);
        Verify.NotNullOrWhiteSpace(name);

        options ??= ElasticsearchCollectionOptions.Default;

        // Assign.
        Name = name;
        _elasticsearchClient = clientFactory();

        try
        {
            _model = modelFactory(_elasticsearchClient, options);
        }
        catch
        {
            _elasticsearchClient.Dispose();
            throw;
        }

        var isDynamic = (typeof(TRecord) == typeof(Dictionary<string, object?>));

        _mapper = isDynamic
            ? (new ElasticsearchDynamicMapper(_model, _elasticsearchClient.ElasticsearchClient.ElasticsearchClientSettings, keyAsString: options.SemanticKernelConnectorCompatibility) as IElasticsearchMapper<TRecord, (string? id, JsonObject document)>)!
            : new ElasticsearchMapper<TKey, TRecord>(_model, _elasticsearchClient.ElasticsearchClient.ElasticsearchClientSettings);

        _collectionMetadata = new()
        {
            VectorStoreSystemName = ElasticsearchConstants.VectorStoreSystemName,
            CollectionName = name
        };

        _vectorFields = Fields.FromFields(_model.VectorProperties.Select(x => new Field(x.StorageName)).ToArray());
        _semanticKernelConnectorCompatibility = options.SemanticKernelConnectorCompatibility;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        this._elasticsearchClient.Dispose();
        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override string Name { get; }

    /// <inheritdoc />
    public override Task<bool> CollectionExistsAsync(CancellationToken cancellationToken = default)
    {
        return RunOperationAsync(
            "indices.exists",
            () => _elasticsearchClient.IndexExistsAsync(Name, cancellationToken));
    }

    /// <inheritdoc />
    public override async Task EnsureCollectionExistsAsync(CancellationToken cancellationToken = default)
    {
        // Don't even try to create if the collection already exists.
        if (await CollectionExistsAsync(cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        var propertyMappings = ElasticsearchCollectionCreateMapping.BuildPropertyMappings(_model, _semanticKernelConnectorCompatibility);

        await RunOperationAsync(
            "indices.create",
            () => _elasticsearchClient.CreateIndexAsync(Name, propertyMappings, cancellationToken))
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async Task EnsureCollectionDeletedAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await RunOperationAsync(
                "indices.delete",
                () => _elasticsearchClient.DeleteIndexAsync(Name, cancellationToken))
                .ConfigureAwait(false);
        }
        catch (VectorStoreException e) when (e.InnerException is TransportException { ApiCallDetails.HttpStatusCode: 404 })
        {
            // Swallow "not found" exception.
        }
    }

    /// <inheritdoc />
    public override async Task<TRecord?> GetAsync(TKey key, RecordRetrievalOptions? options = null, CancellationToken cancellationToken = default)
    {
        Verify.NotNull(key);

        var keyValue = ElasticsearchKeyMapping.KeyToElasticsearchId(key);

        var includeVectors = options?.IncludeVectors ?? false;
        if (includeVectors && _model.VectorProperties.Any(p => p.EmbeddingGenerator is not null))
        {
            throw new NotSupportedException(VectorDataStrings.IncludeVectorsNotSupportedWithEmbeddingGeneration);
        }

        var storageModel = await RunOperationAsync(
                "get",
                () => _elasticsearchClient.GetDocumentAsync(
                    Name,
                    keyValue,
                    includeVectors ? null : _vectorFields,
                    cancellationToken))
            .ConfigureAwait(false);

        if (!storageModel.HasValue)
        {
            return default;
        }

        return MapFromStorageToDataModel("get", storageModel.Value, includeVectors);
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<TRecord> GetAsync(IEnumerable<TKey> keys, RecordRetrievalOptions? options = default,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // TODO: Use mget endpoint

        Verify.NotNull(keys);

        foreach (var key in keys)
        {
            var record = await GetAsync(key, options, cancellationToken).ConfigureAwait(false);
            if (record is null)
            {
                continue;
            }

            yield return record;
        }
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<TRecord> GetAsync(Expression<Func<TRecord, bool>> filter, int top, FilteredRecordRetrievalOptions<TRecord>? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Verify.NotNull(filter);
        Verify.NotLessThan(top, 1);

        options ??= new();
        Verify.NotLessThan(options.Skip, 0);

        var translator = new ElasticsearchFilterTranslator(_elasticsearchClient.ElasticsearchClient.ElasticsearchClientSettings, _semanticKernelConnectorCompatibility);
        var translatedFilter = translator.Translate(filter, _model);
        var orderByValues = options.OrderBy?.Invoke(new()).Values;

        List<SortOptions>? sort = null;
        if (orderByValues?.Count is > 0)
        {
            sort = orderByValues
                .Select(sortInfo => new SortOptions
                {
                    Field = new FieldSort(_model.GetDataOrKeyProperty(sortInfo.PropertySelector).StorageName)
                    {
                        Order = sortInfo.Ascending ? SortOrder.Asc : SortOrder.Desc
                    }
                })
                .ToList();
        }

        // Build search query.

        var query = translatedFilter ?? new MatchAllQuery();

        // Execute search query.

        var hits = await RunOperationAsync(
                "search",
                () => _elasticsearchClient.SearchAsync(
                    Name,
                    query,
                    sort,
                    options.IncludeVectors ? null : _vectorFields,
                    options.Skip,
                    top,
                    cancellationToken: cancellationToken))
            .ConfigureAwait(false);

        // Map results.

        var mappedResults = hits.Select(x => MapFromStorageToDataModel("search", (x.Id, x.Source!), options.IncludeVectors));

        foreach (var result in mappedResults)
        {
            yield return result;
        }
    }

    /// <inheritdoc />
    public override async Task DeleteAsync(TKey key, CancellationToken cancellationToken = default)
    {
        Verify.NotNull(key);

        var keyValue = ElasticsearchKeyMapping.KeyToElasticsearchId(key);

        try
        {
            await RunOperationAsync(
                    "delete",
                    () => _elasticsearchClient.DeleteDocumentAsync(Name, keyValue, cancellationToken))
                .ConfigureAwait(false);
        }
        catch (VectorStoreException e) when (e.InnerException is TransportException { ApiCallDetails.HttpStatusCode: 404 })
        {
            // Swallow "not found" exception.
        }
    }

    /// <inheritdoc />
    public override async Task DeleteAsync(IEnumerable<TKey> keys, CancellationToken cancellationToken = default)
    {
        // TODO: Use _bulk endpoint

        Verify.NotNull(keys);

        foreach (var key in keys)
        {
            await DeleteAsync(key, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public override async Task UpsertAsync(TRecord record, CancellationToken cancellationToken = default)
    {
        Verify.NotNull(record);

        // If an embedding generator is defined, invoke it once per property.
        Embedding<float>?[]? generatedEmbeddings = null;

        var vectorPropertyCount = _model.VectorProperties.Count;
        for (var i = 0; i < vectorPropertyCount; i++)
        {
            var vectorProperty = _model.VectorProperties[i];

            if (ElasticsearchModelBuilder.IsVectorPropertyTypeValidCore(vectorProperty.Type, out _))
            {
                continue;
            }

            // We have a vector property whose type isn't natively supported - we need to generate embeddings.
            Debug.Assert(vectorProperty.EmbeddingGenerator is not null);

            // TODO: Ideally we'd group together vector properties using the same generator (and with the same input and output properties),
            //       and generate embeddings for them in a single batch. That's some more complexity though.

            generatedEmbeddings ??= new Embedding<float>?[vectorPropertyCount];
            generatedEmbeddings[i] = (Embedding<float>)await vectorProperty
                .GenerateEmbeddingAsync(vectorProperty.GetValueAsObject(record), cancellationToken)
                .ConfigureAwait(false);
        }

        var keyProperty = _model.KeyProperty;
        if (keyProperty.IsAutoGenerated && (keyProperty.GetValueAsObject(record) is not Guid key || key == Guid.Empty))
        {
            keyProperty.SetValue(record, Guid.NewGuid());
        }

        var (id, document) = _mapper.MapFromDataToStorageModel(record, generatedEmbeddings);

        await RunOperationAsync(
                "index",
                () => _elasticsearchClient.IndexDocumentAsync(Name, id!, document, cancellationToken))
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async Task UpsertAsync(IEnumerable<TRecord> records, CancellationToken cancellationToken = default)
    {
        // TODO: Use _bulk endpoint

        Verify.NotNull(records);

        foreach (var record in records)
        {
            await UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<VectorSearchResult<TRecord>> SearchAsync<TInput>(
        TInput searchValue,
        int top,
        VectorSearchOptions<TRecord>? options = default,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        Verify.NotNull(searchValue);
        Verify.NotLessThan(top, 1);

        options ??= DefaultVectorSearchOptions;
        Verify.NotLessThan(options.Skip, 0);

        if (options.IncludeVectors && _model.EmbeddingGenerationRequired)
        {
            throw new NotSupportedException(VectorDataStrings.IncludeVectorsNotSupportedWithEmbeddingGeneration);
        }

        var vectorProperty = _model.GetVectorPropertyOrSingle(options);
        var searchVector = GetSearchVector(searchValue, vectorProperty);

        // Build filter queries.

        var translator = new ElasticsearchFilterTranslator(_elasticsearchClient.ElasticsearchClient.ElasticsearchClientSettings, _semanticKernelConnectorCompatibility);
        var filter = translator.Translate(options.Filter, _model);
        var k = GetK(top, options.Skip);
        var numCandidates = GetNumCandidates(top, options.Skip);

        // A distance function Elasticsearch has no similarity for is an error of the model, which throws before any request.
        var function = _semanticKernelConnectorCompatibility ? null : ElasticsearchDistanceFunction.Get(vectorProperty);

        // The value of the distance function comes from the similarity the connector creates the index with for it, or is the
        // Elasticsearch _score as 0.3.1 returned it.
        var scoring = function is null ? HitScoring.ElasticsearchScore : new HitScoring(function);

        var queryVector = await searchVector(cancellationToken).ConfigureAwait(false);

        // Build search query.

        // A quantized index (int8, int4) ranks by approximate scores: Elasticsearch scores the best candidates again from their
        // vectors, which it ignores for an index that does not quantize. 0.3.1 returned the _score of the quantized vectors.
        var knnQuery = new KnnQuery(vectorProperty.StorageName)
        {
            QueryVector = queryVector,
            Filter = filter is null ? null : [filter],
            K = k,
            NumCandidates = numCandidates,
            RescoreVector = function is null ? null : new RescoreVector(RescoreOversample)
        };

        // The float _score loses a distance close to the query: a threshold compares the value of the function computed from the
        // vector of each hit, which the search gets for it.
        var exactScores = function is not null && options.ScoreThreshold is not null;

        // Execute search query.

        var hits = await RunOperationAsync(
                "search",
                () => _elasticsearchClient.SearchAsync(
                    Name,
                    knnQuery,
                    null,
                    options.IncludeVectors || exactScores ? null : _vectorFields,
                    options.Skip,
                    top,
                    cancellationToken: cancellationToken))
            .ConfigureAwait(false);

        // Map to date model.

        var scored = exactScores
            ? hits.Select(x => (Hit: x, Score: (double?)function!.Exact(queryVector as IReadOnlyList<float> ?? [.. queryVector], StoredVector(x, vectorProperty))))
                .OrderBy(x => function!.BestFirst(x.Score!.Value))
            : hits.Select(x => (Hit: x, Score: scoring.Score(x.Score)));

        var mappedResults = scored
            .Where(x => options.ScoreThreshold is not { } threshold || scoring.MeetsThreshold(x.Score, threshold))
            .Select(x => new VectorSearchResult<TRecord>(MapFromStorageToDataModel("search", (x.Hit.Id, x.Hit.Source!), options.IncludeVectors), x.Score));

        foreach (var result in mappedResults)
        {
            yield return result;
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<VectorSearchResult<TRecord>> HybridSearchAsync<TInput>(
        TInput searchValue,
        ICollection<string> keywords,
        int top,
        HybridSearchOptions<TRecord>? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
        where TInput : notnull
    {
        Verify.NotLessThan(top, 1);
        Verify.NotNull(keywords);

        // Resolve options.

        options ??= DefaultKeywordVectorizedHybridSearchOptions;
        Verify.NotLessThan(options.Skip, 0);
        ThrowIfScoreThresholdSet(options.ScoreThreshold);

        var vectorProperty = _model.GetVectorPropertyOrSingle<TRecord>(new() { VectorProperty = options.VectorProperty });
        var searchVector = GetSearchVector(searchValue, vectorProperty);
        var textDataProperty = _model.GetFullTextDataPropertyOrSingle(options.AdditionalProperty);

        // Build filter queries.

        var translator = new ElasticsearchFilterTranslator(_elasticsearchClient.ElasticsearchClient.ElasticsearchClientSettings, _semanticKernelConnectorCompatibility);
        var filter = translator.Translate(options.Filter, _model);
        var k = GetK(top, options.Skip);
        var numCandidates = GetNumCandidates(top, options.Skip);

        var queryVector = await searchVector(cancellationToken).ConfigureAwait(false);

        // Build search query.

        var knn = new KnnRetriever(field: vectorProperty.StorageName, k: k, numCandidates: numCandidates)
        {
            QueryVector = queryVector,
            Filter = filter is null ? null : [filter]
        };

        Query query = new MatchQuery(textDataProperty.StorageName, string.Join(" ", keywords));

        if (filter is not null)
        {
            query = new BoolQuery
            {
                Filter = [filter],
                Must = [query]
            };
        }

        // Execute search query.

        var hits = await RunOperationAsync(
                "search",
                () => _elasticsearchClient.HybridSearchAsync(
                    Name,
                    knn,
                    query,
                    options.IncludeVectors ? null : _vectorFields,
                    options.Skip,
                    top,
                    k,
                    cancellationToken: cancellationToken))
            .ConfigureAwait(false);

        // Map to date model.

        var mappedResults = hits.Select(x => new VectorSearchResult<TRecord>(MapFromStorageToDataModel("search", (x.Id, x.Source!), options.IncludeVectors), x.Score));

        foreach (var result in mappedResults)
        {
            yield return result;
        }
    }

    // The candidates Elasticsearch takes for a kNN search, and so the most nearest neighbors it finds.
    private const int MaxCandidates = 10_000;

    // The nearest neighbors a kNN search finds: enough for the records the caller skips and takes, and at least 10.
    private static int GetK(int top, int skip, [CallerArgumentExpression(nameof(skip))] string skipName = "")
    {
        if ((long)top + skip > MaxCandidates)
        {
            // top when it is over the limit alone, Skip when it brings the sum over.
            var message = $"top {top} + Skip {skip} is {(long)top + skip}, and Elasticsearch finds at most {MaxCandidates} nearest neighbors.";
            throw top > MaxCandidates
                ? new ArgumentOutOfRangeException(nameof(top), top, message)
                : new ArgumentOutOfRangeException(skipName, skip, message);
        }

        return Math.Max(10, top + skip);
    }

    // The candidates on each shard: twice the neighbors, at least 20, and no more than Elasticsearch takes.
    private static int GetNumCandidates(int top, int skip, [CallerArgumentExpression(nameof(skip))] string skipName = "")
        => Math.Min(MaxCandidates, Math.Max(20, 2 * GetK(top, skip, skipName)));

    // How a search scores its hits: with the value of the distance function, from the similarity the connector creates the index
    // with for it, or with the Elasticsearch _score, as Elastic.SemanticKernel.Connectors.Elasticsearch 0.3.1 did, with
    // SemanticKernelConnectorCompatibility.
    private sealed class HitScoring(ElasticsearchDistanceFunction? function)
    {
        // The Elasticsearch _score.
        public static HitScoring ElasticsearchScore { get; } = new(null);

        public double? Score(double? score)
            => function is null ? score : function.Score(score);

        // A threshold keeps the records whose score is at least it for a similarity or the Elasticsearch _score, and at most it for a
        // distance. The hits come from the best, so the records it keeps are the best ones of the search.
        public bool MeetsThreshold(double? score, double threshold)
            => score is { } s && (function?.MeetsThreshold(s, threshold) ?? (s >= threshold));
    }

    // How many more candidates than k Elasticsearch scores again from their vectors in a quantized index, as it does for bbq.
    private const float RescoreOversample = 3;

    // The vector of a hit as the document stores it, which a threshold compares the query with.
    private double[] StoredVector(Hit<JsonObject> hit, VectorPropertyModel vectorProperty)
        => hit.Source?[vectorProperty.StorageName] is JsonArray vector && vector.All(value => value is JsonValue)
            ? vector.Select(value => value!.GetValue<double>()).ToArray()
            : throw new InvalidOperationException(
                $"The record '{hit.Id}' of '{Name}' has no vector '{vectorProperty.StorageName}' of numbers in its source, which a score " +
                "threshold compares with the query: the float score of Elasticsearch loses the distances close to the query.");

    // A hybrid search scores with reciprocal rank fusion, not with the distance function: a threshold can't be compared with it.
    private static void ThrowIfScoreThresholdSet(double? scoreThreshold)
    {
        if (scoreThreshold is not null)
        {
            throw new NotSupportedException(
                "HybridSearchAsync does not support ScoreThreshold: Elasticsearch scores a hybrid search with reciprocal rank fusion, " +
                "which follows the ranks of the results, not the value of the distance function. SearchAsync supports ScoreThreshold.");
        }
    }

    // The search vector of a search value, from one look at its type: the value itself where it is a vector, or the vector that
    // the embedding generator of the property makes from it, which usually calls a service. A value that is neither throws here,
    // before the search generates the vector or searches.
    private static Func<CancellationToken, ValueTask<ICollection<float>>> GetSearchVector<TInput>(TInput searchValue, VectorPropertyModel vectorProperty)
        where TInput : notnull
        => searchValue switch
        {
            ICollection<float> collection => _ => new(collection),
            IEnumerable<float> enumerable => _ => new([.. enumerable]),
            ReadOnlyMemory<float> memory => _ => new(AsArray(memory)),
            Embedding<float> embedding => _ => new(AsArray(embedding.Vector)),
            _ when vectorProperty.EmbeddingGenerator is IEmbeddingGenerator<TInput, Embedding<float>> generator
                => async cancellationToken => AsArray(await generator.GenerateVectorAsync(searchValue, cancellationToken: cancellationToken).ConfigureAwait(false)),

            _ => vectorProperty.EmbeddingGenerator is null
                ? throw new NotSupportedException(VectorDataStrings.InvalidSearchInputAndNoEmbeddingGeneratorWasConfigured(searchValue.GetType(), ElasticsearchModelBuilder.SupportedVectorTypes))
                : throw new InvalidOperationException(VectorDataStrings.IncompatibleEmbeddingGeneratorWasConfiguredForInputType(typeof(TInput), vectorProperty.EmbeddingGenerator.GetType()))
        };

    // The vector as an array, without a copy where it fills its array.
    private static float[] AsArray(ReadOnlyMemory<float> memory)
        => MemoryMarshal.TryGetArray(memory, out var segment) && segment.Array is { } array && segment.Count == array.Length
            ? array
            : memory.ToArray();

    /// <inheritdoc />
    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        Verify.NotNull(serviceType);

        return
            serviceKey is not null ? null :
            serviceType == typeof(VectorStoreCollectionMetadata) ? _collectionMetadata :
            serviceType == typeof(ElasticsearchClient) ? _elasticsearchClient.ElasticsearchClient :
            serviceType.IsInstanceOfType(this) ? this :
            null;
    }

    // Maps a document that an operation read to a record. A dynamic collection throws VectorStoreException for a document id that is
    // not a value of the key type; the exception gets the metadata of the operation, as the other exceptions of the collection have.
    private TRecord MapFromStorageToDataModel(string operationName, (string? id, JsonObject document) storageModel, bool includeVectors)
    {
        try
        {
            return _mapper.MapFromStorageToDataModel(storageModel, includeVectors);
        }
        catch (VectorStoreException e) when (e.OperationName is null)
        {
            throw new VectorStoreException(e.Message, e.InnerException)
            {
                VectorStoreSystemName = _collectionMetadata.VectorStoreSystemName,
                VectorStoreName = _collectionMetadata.VectorStoreName,
                CollectionName = _collectionMetadata.CollectionName,
                OperationName = operationName
            };
        }
    }

    /// <summary>
    /// Run the given operation and wrap any <see cref="TransportException"/> with <see cref="VectorStoreException"/>."/>
    /// </summary>
    /// <param name="operationName">The type of database operation being run.</param>
    /// <param name="operation">The operation to run.</param>
    /// <returns>The result of the operation.</returns>
    private Task RunOperationAsync(string operationName, Func<Task> operation)
    {
        return VectorStoreErrorHandler.RunOperationAsync<TransportException>(
            _collectionMetadata,
            operationName,
            operation);
    }

    /// <summary>
    /// Run the given operation and wrap any <see cref="TransportException"/> with <see cref="VectorStoreException"/>."/>
    /// </summary>
    /// <typeparam name="T">The response type of the operation.</typeparam>
    /// <param name="operationName">The type of database operation being run.</param>
    /// <param name="operation">The operation to run.</param>
    /// <returns>The result of the operation.</returns>
    private Task<T> RunOperationAsync<T>(string operationName, Func<Task<T>> operation)
    {
        return VectorStoreErrorHandler.RunOperationAsync<T, TransportException>(
            _collectionMetadata,
            operationName,
            operation);
    }
}
