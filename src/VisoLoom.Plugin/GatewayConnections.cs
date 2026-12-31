using Eto.Forms;
using System.Text;
using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Providers;
using VisoLoom.Protocol;

namespace VisoLoom.Plugin;

internal enum GatewayConnectionType { OpenRouter, OpenAiCompatible, Langdock, Fal }

internal sealed class GatewayConnection(string providerId, string name, GatewayConnectionType type, Uri apiBase,
    string apiKey, string? manualModelId, IReadOnlyList<ModelCapabilities> models,
    long? maximumInputBytes = null, long? maximumInputPixels = null, DateTimeOffset? refreshedAt = null)
{
    public string ProviderId { get; } = providerId;
    public string Name { get; } = name;
    public GatewayConnectionType Type { get; } = type;
    public Uri ApiBase { get; } = apiBase;
    internal string ApiKey { get; } = apiKey;
    public string? ManualModelId { get; } = manualModelId;
    public IReadOnlyList<ModelCapabilities> Models { get; } = models;
    public long? MaximumInputBytes { get; } = maximumInputBytes;
    public long? MaximumInputPixels { get; } = maximumInputPixels;
    public DateTimeOffset? RefreshedAt { get; } = refreshedAt;
    public bool IsReady => ApiKey.Length != 0;

    // A discovered fal.ai model list is usable for a day. Other gateways
    // keep their existing explicit refresh behavior.
    public bool IsStale => RefreshedAt is not { } refreshed ||
        refreshed < DateTimeOffset.UtcNow - TimeSpan.FromHours(24);
    public bool ShouldRefreshInBackground => Type == GatewayConnectionType.Fal && IsReady && IsStale;
}

internal static class GatewayConnections
{
    private const string SettingsKey = "Gateways.ConnectionsV1";
    private const int MaximumConnections = 32;
    private const int MaximumModels = 512;
    private const int MaximumCacheLength = 4 * 1024 * 1024;
    private static readonly ICredentialStore Credentials = new OsCredentialStore();
    private static readonly object Sync = new();
    public static IReadOnlyList<GatewayConnection> Available { get; private set; } = [];

    internal sealed record SavedConnection(string ProviderId, string Name, GatewayConnectionType Type, string ApiBase,
        string? ManualModelId, IReadOnlyList<ModelCapabilities> Models, long? MaximumInputBytes, long? MaximumInputPixels,
        DateTimeOffset? RefreshedAt = null);

    public static bool IsGateway(string providerId) => providerId.StartsWith("gateway-", StringComparison.Ordinal) &&
        Guid.TryParseExact(providerId["gateway-".Length..], "N", out _);

    public static GatewayConnection? Find(string providerId) => Available.FirstOrDefault(connection => connection.ProviderId == providerId);

    public static string TypeName(GatewayConnectionType type) => type switch
    {
        GatewayConnectionType.OpenRouter => "OpenRouter",
        GatewayConnectionType.OpenAiCompatible => "OpenAI-compatible endpoint",
        GatewayConnectionType.Langdock => "Langdock",
        GatewayConnectionType.Fal => "fal.ai",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    public static Uri NormalizeBase(GatewayConnectionType type, Uri apiBase)
    {
        Uri normalized = CompatibleImageProvider.NormalizeBase(apiBase);
        if (type == GatewayConnectionType.OpenRouter && normalized != OpenRouterImageProvider.Origin ||
            type == GatewayConnectionType.Fal && normalized != FalImageProvider.Origin ||
            type == GatewayConnectionType.Langdock && normalized != CompatibleImageProvider.LangdockBase && normalized != CompatibleImageProvider.LangdockUsBase ||
            !Enum.IsDefined(type))
            throw new ArgumentException("Use an API address supported by this connection type.");
        return normalized;
    }

    public static GatewayConnection Prepare(GatewayConnection? previous, string name, GatewayConnectionType type,
        Uri apiBase, string key, string? manualModelId)
    {
        name = name.Trim();
        ValidateName(previous, name);
        apiBase = NormalizeBase(type, apiBase);
        if (previous is not null && (previous.ApiBase != apiBase || previous.Type != type))
            throw new ArgumentException("Add a new connection to change its API address.");
        if (string.IsNullOrWhiteSpace(key) || key.Length > 4096 || key.Any(char.IsWhiteSpace))
            throw new ArgumentException("Enter a valid API key.");
        manualModelId = string.IsNullOrWhiteSpace(manualModelId) ? null : manualModelId.Trim();
        if (type != GatewayConnectionType.OpenAiCompatible) manualModelId = null;
        if (manualModelId is not null && (!CompatibleImageProvider.IsModelId(manualModelId) || !IsModelIdentifier(manualModelId)))
            throw new ArgumentException("Enter the exact image model ID configured at your gateway.");
        return new(previous?.ProviderId ?? "gateway-" + Guid.NewGuid().ToString("N"), name, type, apiBase,
            key, manualModelId, []);
    }

    public static IRenderProvider CreateProvider(GatewayConnection connection, IImageProcessor images, string? modelId = null) =>
        connection.Type switch
        {
            GatewayConnectionType.OpenRouter => new OpenRouterImageProvider(connection.ProviderId, connection.ApiKey, images, modelId),
            GatewayConnectionType.Fal => new FalImageProvider(connection.ProviderId, connection.ApiKey, images, modelId),
            GatewayConnectionType.OpenAiCompatible or GatewayConnectionType.Langdock => new CompatibleImageProvider(connection.ProviderId,
                connection.ApiBase, connection.ApiKey, images, modelId, connection.ManualModelId),
            _ => throw new ArgumentOutOfRangeException(nameof(connection))
        };

    public static async Task<ProviderCapabilities> RefreshModelsAsync(GatewayConnection connection, CancellationToken token)
    {
        using var provider = CreateProvider(connection, new RhinoImageProcessor());
        return await provider.DiscoverAsync(token).ConfigureAwait(false);
    }

    private static int backgroundRefresh;

    // One coalesced refresh per session at a time. On failure the previous
    // list and its last refresh time stay; Settings shows the next check.
    public static bool ScheduleBackgroundRefresh(GatewayConnection connection)
    {
        if (!connection.ShouldRefreshInBackground || Interlocked.Exchange(ref backgroundRefresh, 1) == 1)
            return false;
        _ = Task.Run(async () =>
        {
            try
            {
                var capabilities = await RefreshModelsAsync(connection, CancellationToken.None).ConfigureAwait(false);
                if (Application.Instance is { } app)
                    app.AsyncInvoke(Publish);
                else
                    Publish();

                void Publish()
                {
                    try { PublishIfCurrent(connection, capabilities); }
                    catch (Exception ex) when (ex is ArgumentException or InvalidOperationException || ConnectionSettings.StoreUnavailable(ex))
                    { PanelTrace.Write("gateway refresh: " + ex.Message); }
                }
            }
            catch (Exception ex) when (ex is ProviderException or HttpRequestException or IOException or OperationCanceledException)
            {
                PanelTrace.Write("gateway refresh: " + ex.Message);
            }
            finally { Interlocked.Exchange(ref backgroundRefresh, 0); }
        });
        return true;
    }

    public static bool PublishIfCurrent(GatewayConnection previous, ProviderCapabilities capabilities)
    {
        lock (Sync)
        {
            if (Find(previous.ProviderId) != previous) return false;
            var connection = WithModels(previous, capabilities);
            var next = Available.Select(item => item == previous ? connection : item).ToArray();
            string json = Serialize(next);
            if (json == Serialize(Available)) return true;
            VisoLoomPlugIn.Instance!.Settings.SetString(SettingsKey, json);
            Available = next;
        }
        ConnectionSettings.NotifyChanged();
        return true;
    }

    private static void ValidateName(GatewayConnection? previous, string name)
    {
        if (name.Length is 0 or > 80 || name.Any(char.IsControl))
            throw new ArgumentException("Enter a connection name of up to 80 characters.");
        if (ReservedName(name) ||
            Available.Any(connection => connection != previous && connection.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("A connection with this name already exists. Choose a different name.");
        if (previous is null && Available.Count >= MaximumConnections)
            throw new ArgumentException("Remove a connection before adding another.");
    }

    private static bool ReservedName(string name) =>
        ProviderCatalogue.All.Any(provider => provider.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            provider.Id.Equals(name, StringComparison.OrdinalIgnoreCase)) ||
        new[] { "Your server", "This computer", "Diagnostics", "Cloud", "Local", "Local models", "Installed models" }
            .Contains(name, StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyList<SavedConnection> ReadSavedRows(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new JsonException("The saved gateway connection list must be an array.");
        var rows = new List<SavedConnection>();
        int count = 0;
        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (++count > MaximumConnections)
                throw new ArgumentException("There are too many saved gateway connections.");
            try
            {
                if (element.Deserialize<SavedConnection>(WireJson.Options) is { } row)
                    rows.Add(row);
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException) { }
        }
        return rows;
    }

    public static void Load()
    {
        lock (Sync)
        {
            Available = [];
            try
            {
                string json = VisoLoomPlugIn.Instance!.Settings.GetString(SettingsKey, "") ?? "";
                if (json.Length is 0 or > MaximumCacheLength) return;
                var loaded = new List<GatewayConnection>();
                foreach (var row in ReadSavedRows(json))
                {
                    try
                    {
                        if (row.ProviderId is null || !IsGateway(row.ProviderId) || row.Name is not { Length: > 0 and <= 80 } ||
                            row.Name.Any(char.IsControl) || ReservedName(row.Name) || !Uri.TryCreate(row.ApiBase, UriKind.Absolute, out var address) ||
                            loaded.Any(connection => connection.ProviderId == row.ProviderId || connection.Name.Equals(row.Name, StringComparison.OrdinalIgnoreCase))) continue;
                        address = NormalizeBase(row.Type, address);
                        string key = "";
                        try { key = Credentials.Read(CredentialId(row.ProviderId, address)) ?? ""; }
                        catch (Exception ex) when (ConnectionSettings.StoreUnavailable(ex)) { }
                        loaded.Add(new(row.ProviderId, row.Name, row.Type, address, key, row.ManualModelId,
                            CachedModels(row.Models), PositiveLimit(row.MaximumInputBytes), PositiveLimit(row.MaximumInputPixels),
                            row.RefreshedAt));
                    }
                    catch (ArgumentException) { }
                }
                Available = loaded.ToArray();
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException || ConnectionSettings.StoreUnavailable(ex)) { }
        }
    }

    public static void Save(GatewayConnection? previous, GatewayConnection prepared, ProviderCapabilities capabilities)
    {
        lock (Sync)
        {
            if (Find(prepared.ProviderId) != previous)
                throw new ArgumentException("The connection changed. Check it again.");
            ValidateName(previous, prepared.Name);
            var connection = WithModels(prepared, capabilities);
            if (prepared.ManualModelId is { } manual && !connection.Models.Any(model => model.Id == manual))
                throw new ArgumentException("The service did not list that compatible image model. Check the exact model ID and its availability.");
            var next = Available.Select(item => item == previous ? connection : item).ToList();
            if (previous is null) next.Add(connection);
            string json = Serialize(next);
            if (previous?.ApiKey == connection.ApiKey && json == Serialize(Available)) return;
            string credential = CredentialId(connection.ProviderId, connection.ApiBase);
            Credentials.Set(credential, connection.ApiKey);
            try { VisoLoomPlugIn.Instance!.Settings.SetString(SettingsKey, json); }
            catch
            {
                if (previous?.IsReady == true) Credentials.Set(credential, previous.ApiKey);
                else Credentials.Forget(credential);
                throw;
            }
            Available = next.ToArray();
        }
        ConnectionSettings.NotifyChanged();
    }

    public static void Remove(GatewayConnection connection)
    {
        lock (Sync)
        {
            if (Find(connection.ProviderId) != connection) return;
            var next = Available.Where(item => item != connection).ToArray();
            string json = Serialize(next);
            string credential = CredentialId(connection.ProviderId, connection.ApiBase);
            Credentials.Forget(credential);
            try { VisoLoomPlugIn.Instance!.Settings.SetString(SettingsKey, json); }
            catch
            {
                if (connection.IsReady) Credentials.Set(credential, connection.ApiKey);
                throw;
            }
            Available = next;
        }
        ConnectionSettings.NotifyChanged();
    }

    public static void ClearSession()
    {
        lock (Sync) Available = [];
    }

    private static string CredentialId(string providerId, Uri apiBase) => "gateway/" + providerId + "/" +
        ContentDigest.Sha256(Encoding.UTF8.GetBytes(apiBase.AbsoluteUri));

    private static string Serialize(IReadOnlyList<GatewayConnection> connections)
    {
        string json = JsonSerializer.Serialize(connections.Select(item => new SavedConnection(item.ProviderId,
            item.Name, item.Type, item.ApiBase.AbsoluteUri, item.ManualModelId, item.Models, item.MaximumInputBytes,
            item.MaximumInputPixels, item.RefreshedAt)), WireJson.Options);
        if (json.Length > MaximumCacheLength) throw new ArgumentException("The combined connection model lists are too large.");
        return json;
    }

    private static GatewayConnection WithModels(GatewayConnection connection, ProviderCapabilities capabilities)
    {
        if (capabilities.ProviderId != connection.ProviderId || capabilities.Models.Count > MaximumModels)
            throw new ArgumentException("The service returned an unsupported model list.");
        return new(connection.ProviderId, connection.Name, connection.Type, connection.ApiBase, connection.ApiKey,
            connection.ManualModelId, CachedModels(capabilities.Models), PositiveLimit(capabilities.MaximumImageBytes),
            PositiveLimit(capabilities.MaximumDecodedPixels), DateTimeOffset.UtcNow);
    }

    private static long? PositiveLimit(long? limit) => limit is > 0 ? limit : null;

    internal static bool IsModelIdentifier(string? value) => value is { Length: > 0 and <= 256 } &&
        value.Split('/').All(ServerModelProfile.IsIdentifier);

    private static IReadOnlyList<ModelCapabilities> CachedModels(IReadOnlyList<ModelCapabilities>? models) =>
        models is { Count: <= MaximumModels }
            ? models.Where(model => model is { DisplayName.Length: > 0 and <= 256, SupportsPrompt: true,
                SupportsPadding: true, SupportsResampling: true, IsDevelopmentPassthrough: false,
                RequiredPasses: [PassKind.Reference],
                Resolution: { IsKnown: true, MinEdge: > 0, MaxEdge: > 0 and <= 16384, MinPixels: > 0,
                    MaxPixels: > 0 and <= ResolutionPlanner.ExportPixelLimit, DimensionMultiple: > 0 and <= 1024,
                    FixedSizes.Count: <= 64, AllowedRatios.Count: <= 64 } limits } &&
                IsModelIdentifier(model.Id) && IsModelIdentifier(model.Version) && !model.DisplayName.Any(char.IsControl) &&
                model.AcceptedPasses?.Contains(PassKind.Reference) == true &&
                limits.MinEdge <= limits.MaxEdge && limits.MinPixels <= limits.MaxPixels &&
                (limits.MaximumAspectRatio is null || double.IsFinite(limits.MaximumAspectRatio.Value) && limits.MaximumAspectRatio >= 1) &&
                limits.FixedSizes.All(size => size.Width > 0 && size.Height > 0 && size.Width <= limits.MaxEdge && size.Height <= limits.MaxEdge) &&
                limits.AllowedRatios.All(size => size.Width > 0 && size.Height > 0 && size.Width <= 16384 && size.Height <= 16384))
                .DistinctBy(model => model.Id, StringComparer.Ordinal).ToArray()
            : [];
}
