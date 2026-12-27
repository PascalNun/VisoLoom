using System.Globalization;
using System.Net;
using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

internal sealed record FalCandidate(string EndpointId, string DisplayName, DateTimeOffset? Updated);

internal sealed record FalDiscovery(IReadOnlyList<ModelCapabilities> Models, IReadOnlyList<FalRejection> Rejections);

/// <summary>Reads the public fal.ai model catalogue and matches compatible image editors. Discovery sends no Rhino data and runs no inference.</summary>
internal static class FalCatalogue
{
    private const string SearchFirstPage = "https://api.fal.ai/v1/models?category=image-to-image&status=active&limit=50&sort=recent";
    private const string FindEndpoint = "https://api.fal.ai/v1/models";
    private const string PricingEndpoint = "https://api.fal.ai/v1/models/pricing";
    private const int MaximumPages = 20;
    private const int DefinitionBatchSize = 10;
    private const long MaximumResponseBytes = 8L * 1024 * 1024;
    private const long MaximumTotalBytes = 64L * 1024 * 1024;
    private static readonly TimeSpan RefreshDeadline = TimeSpan.FromMinutes(10);

    public static async Task<FalDiscovery> DiscoverAsync(HttpClient publicClient, HttpClient pricedClient, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(RefreshDeadline);
        var budget = new ByteBudget(MaximumTotalBytes);
        var candidates = await SearchAsync(publicClient, budget, deadline.Token).ConfigureAwait(false);
        // The reviewed editors and any reviewed exceptions are also looked up
        // directly, so a catalogue categorisation change cannot hide them.
        foreach (var id in FalImageProvider.RecommendedIds.Concat(FalExceptions.Ids))
            candidates.TryAdd(id, new FalCandidate(id, id, null));
        var definitions = await FetchDefinitionsAsync(publicClient, [.. candidates.Keys], budget, deadline.Token).ConfigureAwait(false);
        var matches = new List<(FalCandidate Candidate, FalBinding Binding)>();
        var rejections = new List<FalRejection>();
        foreach (var (candidate, entry) in definitions)
        {
            if (FalModelMatcher.TryMatch(entry, FalExceptions.Exclusions, FalExceptions.NarrowedLimits, out var binding, out var rejection) &&
                binding is not null)
                matches.Add((candidate, binding));
            else
                rejections.Add(new(candidate.EndpointId, rejection));
        }
        var priced = await FetchPricingAsync(pricedClient, matches.Select(match => match.Candidate.EndpointId).ToArray(),
            budget, deadline.Token).ConfigureAwait(false);
        var available = new List<(FalCandidate Candidate, FalBinding Binding)>();
        foreach (var match in matches)
        {
            if (priced.Contains(match.Candidate.EndpointId))
                available.Add(match);
            else
                rejections.Add(new(match.Candidate.EndpointId, "pricingUnavailable"));
        }
        return new(Order(available), rejections.Take(64).ToArray());
    }

    // Resolves one selected endpoint for a render preflight: schema and pricing
    // checks for that public ID only, never published as the connection's full list.
    public static async Task<FalBinding> ResolveAsync(HttpClient publicClient, HttpClient pricedClient, string endpointId, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(RefreshDeadline);
        var budget = new ByteBudget(MaximumTotalBytes);
        var definitions = await FetchDefinitionsAsync(publicClient, [endpointId], budget, deadline.Token).ConfigureAwait(false);
        JsonElement entry = default;
        bool found = false;
        foreach (var definition in definitions)
            if (definition.Candidate.EndpointId == endpointId)
            {
                if (found)
                    throw new ProviderException("invalidResponse", "fal.ai returned ambiguous definitions for the selected model.");
                entry = definition.Entry;
                found = true;
            }
        if (!found || !FalModelMatcher.TryMatch(entry, FalExceptions.Exclusions, FalExceptions.NarrowedLimits, out var binding, out _) || binding is null)
            throw new ProviderException("modelUnavailable", "The selected fal.ai model is no longer available as a supported image editor. Check the connection in Settings and preview again.");
        var priced = await FetchPricingAsync(pricedClient, [endpointId], budget, deadline.Token).ConfigureAwait(false);
        if (!priced.Contains(endpointId))
            throw new ProviderException("pricingUnavailable", "The selected fal.ai model has no confirmed pricing entry. Check your account before rendering.");
        return binding;
    }

    // Recommended editors first in reviewed order, then remaining matches by
    // release date with a stable identifier tie-breaker.
    private static IReadOnlyList<ModelCapabilities> Order(IReadOnlyList<(FalCandidate Candidate, FalBinding Binding)> available)
    {
        var recommended = FalImageProvider.RecommendedIds;
        var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int index = 0; index < recommended.Count; index++)
            ranks[recommended[index]] = recommended.Count - index;
        return available
            .OrderByDescending(match => ranks.TryGetValue(match.Candidate.EndpointId, out var rank) ? rank : 0)
            .ThenByDescending(match => match.Candidate.Updated ?? DateTimeOffset.MinValue)
            .ThenBy(match => match.Candidate.EndpointId, StringComparer.Ordinal)
            .Select(match => FalImageProvider.Capabilities(match.Binding))
            .ToArray();
    }

    private static async Task<Dictionary<string, FalCandidate>> SearchAsync(HttpClient client, ByteBudget budget, CancellationToken ct)
    {
        var candidates = new Dictionary<string, FalCandidate>(StringComparer.Ordinal);
        string? cursor = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int page = 0; page < MaximumPages; page++)
        {
            string url = SearchFirstPage + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
            var body = await GetJsonAsync(client, url, budget, ct).ConfigureAwait(false);
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
                throw new ProviderException("invalidResponse", "fal.ai returned an invalid model catalogue. No connection change was made.");
            foreach (var model in models.EnumerateArray())
            {
                if (model.ValueKind != JsonValueKind.Object || !model.TryGetProperty("endpoint_id", out var idNode) ||
                    idNode.ValueKind != JsonValueKind.String || idNode.GetString() is not { Length: > 0 } id ||
                    !FalImageProvider.IsEndpointId(id))
                    throw new ProviderException("invalidResponse", "fal.ai returned an invalid model catalogue. No connection change was made.");
                var candidate = new FalCandidate(id, ReadDisplayName(model, id), ReadUpdated(model));
                if (candidates.TryGetValue(id, out var existing))
                {
                    if (!string.Equals(existing.DisplayName, candidate.DisplayName, StringComparison.Ordinal))
                        throw new ProviderException("invalidResponse", "fal.ai returned contradictory catalogue entries. No connection change was made.");
                    continue;
                }
                candidates.Add(id, candidate);
            }
            bool hasMore = body.TryGetProperty("has_more", out var more) && more.ValueKind == JsonValueKind.True;
            cursor = body.TryGetProperty("next_cursor", out var next) && next.ValueKind == JsonValueKind.String &&
                next.GetString() is { Length: > 0 } value ? value : null;
            if (!hasMore)
                break;
            if (cursor is null || !seen.Add(cursor))
                throw new ProviderException("invalidResponse", "fal.ai returned contradictory catalogue pagination. No connection change was made.");
        }
        return candidates;
    }

    private static async Task<List<(FalCandidate Candidate, JsonElement Entry)>> FetchDefinitionsAsync(
        HttpClient client, IReadOnlyList<string> endpointIds, ByteBudget budget, CancellationToken ct)
    {
        var definitions = new List<(FalCandidate Candidate, JsonElement Entry)>();
        foreach (var batch in endpointIds.Chunk(DefinitionBatchSize))
        {
            string url = FindEndpoint + "?" + string.Join("&", batch.Select(id => "endpoint_id=" + Uri.EscapeDataString(id))) +
                "&expand=openapi-3.0";
            var body = await GetJsonAsync(client, url, budget, ct).ConfigureAwait(false);
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
                throw new ProviderException("invalidResponse", "fal.ai returned an invalid model catalogue. No connection change was made.");
            // Results are associated by endpoint ID, never array position;
            // unrequested IDs are ignored and a missing definition rejects only that model.
            var requested = batch.ToHashSet(StringComparer.Ordinal);
            foreach (var model in models.EnumerateArray())
            {
                if (model.ValueKind != JsonValueKind.Object || !model.TryGetProperty("endpoint_id", out var idNode) ||
                    idNode.ValueKind != JsonValueKind.String || idNode.GetString() is not { Length: > 0 } id ||
                    !requested.Contains(id))
                    continue;
                definitions.Add((new FalCandidate(id, ReadDisplayName(model, id), ReadUpdated(model)), model.Clone()));
            }
        }
        return definitions;
    }

    // Pricing requires the key and runs no inference. An exact entry is required
    // for a selectable model; missing pricing is recorded separately from an unsupported schema.
    private static async Task<HashSet<string>> FetchPricingAsync(HttpClient client, IReadOnlyList<string> endpointIds,
        ByteBudget budget, CancellationToken ct)
    {
        var priced = new HashSet<string>(StringComparer.Ordinal);
        foreach (var batch in endpointIds.Chunk(DefinitionBatchSize))
        {
            string url = PricingEndpoint + "?" + string.Join("&", batch.Select(id => "endpoint_id=" + Uri.EscapeDataString(id)));
            var body = await GetJsonAsync(client, url, budget, ct).ConfigureAwait(false);
            if (body.ValueKind != JsonValueKind.Object || !body.TryGetProperty("prices", out var prices) || prices.ValueKind != JsonValueKind.Array)
                throw new ProviderException("invalidResponse", "fal.ai returned an invalid pricing response. No connection change was made.");
            foreach (var price in prices.EnumerateArray())
                if (price.ValueKind == JsonValueKind.Object && price.TryGetProperty("endpoint_id", out var idNode) &&
                    idNode.ValueKind == JsonValueKind.String && idNode.GetString() is { Length: > 0 } id &&
                    batch.Contains(id, StringComparer.Ordinal))
                    priced.Add(id);
        }
        return priced;
    }

    private static string ReadDisplayName(JsonElement model, string fallback)
    {
        if (model.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object &&
            metadata.TryGetProperty("display_name", out var nameNode) && nameNode.ValueKind == JsonValueKind.String &&
            nameNode.GetString() is { Length: > 0 and <= 256 } name && !name.Any(char.IsControl))
            return name;
        return fallback;
    }

    private static DateTimeOffset? ReadUpdated(JsonElement model)
    {
        if (model.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object &&
            metadata.TryGetProperty("date", out var dateNode) && dateNode.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(dateNode.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date))
            return date;
        return null;
    }

    // Metadata only: retry once on throttling or a transient server error,
    // respecting Retry-After within the deadline. Inference POSTs are never retried.
    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string url, ByteBudget budget, CancellationToken ct)
    {
        var first = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (first.StatusCode is HttpStatusCode.TooManyRequests or >= (HttpStatusCode)500)
        {
            TimeSpan? delay = null;
            if (first.Headers.TryGetValues("Retry-After", out var values))
                foreach (var value in values)
                    if (int.TryParse(value, out var seconds))
                        delay = TimeSpan.FromSeconds(seconds);
            first.Dispose();
            if (delay is { } wait && wait < RefreshDeadline)
            {
                await Task.Delay(wait, ct).ConfigureAwait(false);
                var retry = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                try { return await ReadAsync(retry, budget, ct).ConfigureAwait(false); }
                finally { retry.Dispose(); }
            }
            throw new ProviderException("connectionLost", "Could not check the fal.ai connection. Check your network and API key.");
        }
        try { return await ReadAsync(first, budget, ct).ConfigureAwait(false); }
        finally { first.Dispose(); }
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, ByteBudget budget, CancellationToken ct)
    {
        GatewayImageEdit.RequireSuccess(response);
        if (response.Content.Headers.ContentType?.MediaType != "application/json" ||
            response.Content.Headers.ContentLength > MaximumResponseBytes)
            throw new ProviderException("invalidResponse", "The service returned an unsupported or oversized response.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var bytes = new MemoryStream();
        byte[] buffer = new byte[81920];
        int count;
        while ((count = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
        {
            if (bytes.Length + count > MaximumResponseBytes)
                throw new ProviderException("invalidResponse", "The service returned an unsupported or oversized response.");
            budget.Spend(count);
            bytes.Write(buffer, 0, count);
        }
        return SubmissionValidator.Deserialize<JsonElement>(bytes.ToArray());
    }

    private sealed class ByteBudget(long maximum)
    {
        private long spent;
        public void Spend(long bytes)
        {
            spent += bytes;
            if (spent > maximum)
                throw new ProviderException("invalidResponse", "fal.ai returned an oversized catalogue response.");
        }
    }
}
