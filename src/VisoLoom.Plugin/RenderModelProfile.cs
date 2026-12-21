using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.Plugin;

internal sealed record RenderModelProfile(string ProviderId, ModelCapabilities Capabilities, long? MaximumInputBytes = null, Uri? ServerOrigin = null, long? MaximumInputPixels = null)
{
    public ProjectModelPin Identity => new(ProviderId == "managed" ? "local" : ProviderId, Capabilities.Id, Capabilities.Version,
        ServerOrigin is null ? null : ConnectionSettings.ServerId(ServerOrigin));

    public ResolutionPlan Plan(PixelSize size) => Plan(size, size);

    // ADR 0030: the ratio itself routes the plan. A final that keeps the
    // capture's linked aspect plans through ADR 0023; a lock-off ratio plans
    // through the safe frame. The server recomputes through the same branch.
    public ResolutionPlan Plan(PixelSize capture, PixelSize output) => Capabilities.IsDevelopmentPassthrough
        ? ResolutionPlanner.ReferencePlan(capture, output)
        : ResolutionPlanner.KeepsLinkedAspect(capture, output)
            ? ResolutionPlanner.Plan(capture, output, Capabilities.Resolution)
            : ResolutionPlanner.PlanFreeFrame(capture, output, Capabilities.Resolution);
}

internal sealed record ProjectModelPin(string ProviderId, string ModelId, string ModelVersion, string? ServerId = null)
{
    public const string DocumentKey = "VisoLoom\\ModelPinV1";

    private static bool IsModelIdentifier(string providerId, string? value) => GatewayConnections.IsGateway(providerId)
        ? GatewayConnections.IsModelIdentifier(value)
        : ServerModelProfile.IsIdentifier(value);

    public static ProjectModelPin? Parse(string? json)
    {
        if (json is null || json.Length is 0 or > 1024)
            return null;
        try
        {
            var pin = JsonSerializer.Deserialize<ProjectModelPin>(json, WireJson.Options);
            return pin is not null && ServerModelProfile.IsIdentifier(pin.ProviderId) &&
                IsModelIdentifier(pin.ProviderId, pin.ModelId) && IsModelIdentifier(pin.ProviderId, pin.ModelVersion) &&
                (pin.ProviderId == "server" ? pin.ServerId is { Length: 64 } id && id.All(Uri.IsHexDigit) : pin.ServerId is null) ? pin : null;
        }
        catch (JsonException) { return null; }
    }
}
