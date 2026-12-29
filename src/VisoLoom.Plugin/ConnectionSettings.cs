using System.Text.Json;
using Rhino;
using VisoLoom.Core;
using VisoLoom.Providers;
using VisoLoom.Protocol;

namespace VisoLoom.Plugin;

internal static class ConnectionSettings
{
    private const string CredentialOrigin = "openai/https://api.openai.com";
    private const string GoogleCredentialOrigin = "google/https://generativelanguage.googleapis.com";
    private const string XaiCredentialOrigin = "xai/https://api.x.ai";
    private const string BflCredentialOrigin = "bfl/https://api.bfl.ai";
    private const string HuggingFaceCredentialOrigin = "huggingface/https://huggingface.co";
    private const string ServerCredentialOrigin = "visoLoom/server";
    private static string serverToken = "";
    private static readonly ICredentialStore Credentials = new OsCredentialStore();
    private static string apiKey = "";
    private static string googleApiKey = "";
    private static string xaiApiKey = "";
    private static string bflApiKey = "";
    // The download token for gated Hugging Face weights. It is a credential
    // like the provider keys: stored in the OS store, entered by the user,
    // and sent only to pinned huggingface.co files (ADR 0032).
    private static string huggingFaceToken = "";
    private static IReadOnlyList<ModelCapabilities> availableOpenAiModels = [];
    private static IReadOnlyList<ModelCapabilities> availableGoogleModels = [];
    private static IReadOnlyList<ModelCapabilities> availableXaiModels = [];
    private static IReadOnlyList<ModelCapabilities> availableBflModels = [];
    // The image models the account listed at the most recent successful
    // connection check. The Model menu offers exactly these.
    public static IReadOnlyList<ModelCapabilities> AvailableOpenAiModels => availableOpenAiModels;
    public static IReadOnlyList<ModelCapabilities> AvailableGoogleModels => availableGoogleModels;
    public static IReadOnlyList<ModelCapabilities> AvailableXaiModels => availableXaiModels;
    public static IReadOnlyList<ModelCapabilities> AvailableBflModels => availableBflModels;
    public static bool IncludeNames { get; private set; }
    public static long Revision { get; private set; }
    // A stored key is a connection; connecting is the consent to render.
    public static bool IsReady => apiKey.Length != 0;
    public static bool GoogleIsReady => googleApiKey.Length != 0;
    public static bool XaiIsReady => xaiApiKey.Length != 0;
    public static bool BflIsReady => bflApiKey.Length != 0;
    public static bool HuggingFaceIsReady => huggingFaceToken.Length != 0;
    public static string ApiKey => apiKey;
    public static string GoogleApiKey => googleApiKey;
    public static string XaiApiKey => xaiApiKey;
    public static string BflApiKey => bflApiKey;
    public static string HuggingFaceToken => huggingFaceToken;
    public static string ServerAddress { get; private set; } = "";
    public static string ServerToken => serverToken;
    // A server is connected once a check of this Rhino session confirmed it.
    public static bool ServerConnected { get; private set; }
    public static CapabilitiesResponse? ServerCapabilities { get; private set; }
    public static Uri? ServerOrigin => Uri.TryCreate(ServerAddress, UriKind.Absolute, out var origin) && origin.Scheme == Uri.UriSchemeHttps
        ? origin : null;

    public static string ServerId(Uri origin) => ContentDigest.Sha256(System.Text.Encoding.UTF8.GetBytes(origin.GetLeftPart(UriPartial.Authority)));
    private static string ServerCredential(Uri origin) => ServerCredentialOrigin + "/" + ServerId(origin);
    public static event EventHandler? Changed;
    // The fixture assembly has no registered plug-in; dereference fails
    // loudly there instead of silently reading nothing.
    private static PersistentSettings Preferences => VisoLoomPlugIn.Instance!.Settings;

    public static void SetAvailableOpenAiModels(IReadOnlyList<ModelCapabilities> models)
    {
        availableOpenAiModels = models;
        WriteListedModels(OpenAiListedKey, models);
        NotifyChanged();
    }

    public static void SetAvailableGoogleModels(IReadOnlyList<ModelCapabilities> models)
    {
        availableGoogleModels = models;
        WriteListedModels(GoogleListedKey, models);
        NotifyChanged();
    }

    public static void SetAvailableXaiModels(IReadOnlyList<ModelCapabilities> models)
    {
        availableXaiModels = models;
        WriteListedModels(XaiListedKey, models);
        NotifyChanged();
    }

    public static void SetAvailableBflModels(IReadOnlyList<ModelCapabilities> models)
    {
        availableBflModels = models;
        WriteListedModels(BflListedKey, models);
        NotifyChanged();
    }

    public static void Load()
    {
        IncludeNames = Preferences.GetBool("OpenAI.IncludeNames", false);
        apiKey = ReadKey(CredentialOrigin);
        googleApiKey = ReadKey(GoogleCredentialOrigin);
        xaiApiKey = ReadKey(XaiCredentialOrigin);
        bflApiKey = ReadKey(BflCredentialOrigin);
        huggingFaceToken = ReadKey(HuggingFaceCredentialOrigin);
        ServerAddress = Preferences.GetString("Server.Address", "") ?? "";
        serverToken = "";
        ServerCapabilities = null;
        ServerConnected = false;
        if (ServerOrigin is { } origin)
        {
            try
            {
                EndpointPolicy.RequireUserServerEndpoint(origin);
                bool legacy = !Preferences.GetBool("Server.ScopedCredential", false);
                serverToken = ReadKey(legacy ? ServerCredentialOrigin : ServerCredential(origin));
                if (serverToken.Length > 0 && Preferences.GetString("Server.Capabilities", "") is { Length: > 0 and <= 524288 } saved)
                {
                    var cache = JsonSerializer.Deserialize<ServerCache>(saved, WireJson.Options);
                    if (cache?.Capabilities is not null && cache.ServerId == ServerId(origin))
                        ServerCapabilities = LocalProviderClient.CompatibleServerCapabilities(cache.Capabilities);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or JsonException or ProviderException) { }
        }
        // The last successful model lists are the session's starting menu: the
        // background refresh (AccountListRefresh) keeps them current online.
        availableOpenAiModels = ReadListedModels(OpenAiListedKey);
        availableGoogleModels = ReadListedModels(GoogleListedKey);
        availableXaiModels = ReadListedModels(XaiListedKey);
        availableBflModels = ReadListedModels(BflListedKey);
        GatewayConnections.Load();
    }

    public static string Configure(string key, bool includeNames) => Connect(ref apiKey, CredentialOrigin, key, includeNames);

    public static string ConfigureGoogle(string key) => Connect(ref googleApiKey, GoogleCredentialOrigin, key);

    public static string ConfigureXai(string key) => Connect(ref xaiApiKey, XaiCredentialOrigin, key);

    public static string ConfigureBfl(string key) => Connect(ref bflApiKey, BflCredentialOrigin, key);

    public static void Disconnect()
    {
        apiKey = "";
        availableOpenAiModels = [];
        SetIncludeNames(false);
        NotifyChanged();
        Credentials.Forget(CredentialOrigin);
        Preferences.SetString(OpenAiListedKey, "");
    }

    public static void DisconnectGoogle()
    {
        googleApiKey = "";
        availableGoogleModels = [];
        NotifyChanged();
        Credentials.Forget(GoogleCredentialOrigin);
        Preferences.SetString(GoogleListedKey, "");
    }

    public static void DisconnectXai()
    {
        xaiApiKey = "";
        availableXaiModels = [];
        NotifyChanged();
        Credentials.Forget(XaiCredentialOrigin);
        Preferences.SetString(XaiListedKey, "");
    }

    public static void DisconnectBfl()
    {
        bflApiKey = "";
        availableBflModels = [];
        NotifyChanged();
        Credentials.Forget(BflCredentialOrigin);
        Preferences.SetString(BflListedKey, "");
    }

    public static void ClearSession()
    {
        apiKey = "";
        googleApiKey = "";
        xaiApiKey = "";
        bflApiKey = "";
        availableOpenAiModels = [];
        availableGoogleModels = [];
        availableXaiModels = [];
        availableBflModels = [];
        serverToken = "";
        ServerConnected = false;
        ServerCapabilities = null;
        GatewayConnections.ClearSession();
        NotifyChanged();
    }

    public static void ConfigureServer(Uri origin, string token, CapabilitiesResponse capabilities)
    {
        string cache = JsonSerializer.Serialize(new ServerCache(ServerId(origin), capabilities), WireJson.Options);
        var oldOrigin = ServerOrigin;
        Credentials.Set(ServerCredential(origin), token);
        Preferences.SetBool("Server.ScopedCredential", true);
        Preferences.SetString("Server.Address", origin.AbsoluteUri);
        Preferences.SetString("Server.Capabilities", cache);
        ServerAddress = origin.AbsoluteUri;
        serverToken = token;
        ServerCapabilities = capabilities;
        ServerConnected = true;
        ForgetServerCredential(ServerCredentialOrigin);
        if (oldOrigin is not null && oldOrigin != origin) ForgetServerCredential(ServerCredential(oldOrigin));
        NotifyChanged();
    }

    private static void ForgetServerCredential(string origin)
    {
        try { Credentials.Forget(origin); }
        catch (Exception ex) when (StoreUnavailable(ex)) { }
    }

    private sealed record ServerCache(string ServerId, CapabilitiesResponse Capabilities);

    // Entering the token consents only to use the credential (ADR 0032); it
    // is not licence acceptance, which stays with the publisher and user.
    // A failed deletion leaves the session unchanged and reports that the
    // saved credential still exists, rather than claiming it was forgotten.
    public static void SetHuggingFaceToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            try { Credentials.Forget(HuggingFaceCredentialOrigin); }
            catch (Exception ex) when (StoreUnavailable(ex))
            {
                throw new InvalidOperationException("The saved token could not be removed. Try again or remove it in this computer's credential store; it is still saved.");
            }
            huggingFaceToken = "";
        }
        else
        {
            try { Credentials.Set(HuggingFaceCredentialOrigin, token); }
            catch (Exception ex) when (StoreUnavailable(ex)) { throw new InvalidOperationException("This computer's credential store is unavailable. The token was not saved."); }
            huggingFaceToken = token;
        }
        NotifyChanged();
    }

    public static void DisconnectServer()
    {
        if (ServerOrigin is { } origin) Credentials.Forget(ServerCredential(origin));
        if (!Preferences.GetBool("Server.ScopedCredential", false)) Credentials.Forget(ServerCredentialOrigin);
        Preferences.SetString("Server.Address", "");
        Preferences.SetString("Server.Capabilities", "");
        ServerAddress = "";
        serverToken = "";
        ServerConnected = false;
        ServerCapabilities = null;
        NotifyChanged();
    }

    private static string Connect(ref string current, string origin, string key, bool? includeNames = null)
    {
        // The key is stored, not remembered: saving is the default and a
        // store failure stops the connection instead of a plaintext copy.
        Credentials.Set(origin, key);
        current = key;
        if (includeNames.HasValue) SetIncludeNames(includeNames.Value);
        NotifyChanged();
        return "Connected. API key saved in this computer's credential store.";
    }

    private static string ReadKey(string origin)
    {
        try
        { return Credentials.Read(origin) ?? ""; }
        catch (Exception ex) when (StoreUnavailable(ex)) { return ""; }
    }

    internal static void NotifyChanged()
    {
        Revision++;
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static void SetIncludeNames(bool enabled)
    {
        IncludeNames = enabled;
        Preferences.SetBool("OpenAI.IncludeNames", enabled);
    }

    private const string OpenAiListedKey = "OpenAI.ListedModels";
    private const string GoogleListedKey = "Google.ListedModels";
    private const string XaiListedKey = "Xai.ListedModels";
    private const string BflListedKey = "Bfl.ListedModels";

    private static IReadOnlyList<ModelCapabilities> ReadListedModels(string key)
    {
        try
        {
            string json = Preferences.GetString(key, "") ?? "";
            if (json.Length == 0) return [];
            return JsonSerializer.Deserialize<ModelCapabilities[]>(json, WireJson.Options) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // A stale cache is better lost than fatal: the menu falls back to
            // the compiled rows until the next refresh.
            return [];
        }
    }

    private static void WriteListedModels(string key, IReadOnlyList<ModelCapabilities> models)
    {
        try { Preferences.SetString(key, JsonSerializer.Serialize(models, WireJson.Options)); }
        catch (Exception ex) when (ex is JsonException or ArgumentException || StoreUnavailable(ex)) { }
    }

    internal static bool StoreUnavailable(Exception ex) => ex is InvalidOperationException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException or TypeInitializationException;
}
