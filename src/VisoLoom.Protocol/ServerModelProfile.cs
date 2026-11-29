using System.Text;
using VisoLoom.Core;

namespace VisoLoom.Protocol;

/// <summary>The prepared, single-reference edit supported by the v1 server client.</summary>
public static class ServerModelProfile
{
    public const int MaximumPromptBytes = 16_384;

    public static bool IsIdentifier(string? value) => value is { Length: > 0 and < 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or ':' or '+' or '@');

    public static bool CanEdit(ModelCapabilities? model) =>
        model is { SupportsPrompt: true, SupportsCancellation: true, SupportsPadding: true,
            SupportsResampling: true, IsDevelopmentPassthrough: false } &&
        IsIdentifier(model.Id) && IsIdentifier(model.Version) &&
        model.DisplayName is { Length: > 0 and <= 128 } && !model.DisplayName.Any(char.IsControl) &&
        model.RequiredPasses is [PassKind.Reference] &&
        model.AcceptedPasses?.Contains(PassKind.Reference) == true &&
        model.Resolution is { IsKnown: true, MinEdge: > 0, MaxEdge: > 0 and <= 16384, MinPixels: > 0,
            MaxPixels: > 0 and <= ResolutionPlanner.ExportPixelLimit, DimensionMultiple: > 0 and <= 1024,
            FixedSizes.Count: <= 64, AllowedRatios.Count: <= 64 } limits &&
        limits.MinEdge <= limits.MaxEdge && limits.MinPixels <= limits.MaxPixels &&
        (limits.MaximumAspectRatio is null || double.IsFinite(limits.MaximumAspectRatio.Value) && limits.MaximumAspectRatio >= 1) &&
        limits.FixedSizes.All(size => size.Width > 0 && size.Height > 0 && size.Width <= limits.MaxEdge && size.Height <= limits.MaxEdge) &&
        limits.AllowedRatios.All(size => size.Width > 0 && size.Height > 0 && size.Width <= 16384 && size.Height <= 16384);

    public static RenderIntent Compose(RepresentationPreset preset, string userPrompt, PixelSize output)
    {
        if (preset.RequiredPasses.Any(pass => pass != PassKind.Reference))
            throw new ArgumentException("This server model accepts only the captured reference image.");
        string prompt = string.Join("\n\n", new[] { preset.BaseInstruction, PreservationRules.Objective, preset.VegetationPolicy, userPrompt }
            .Where(text => !string.IsNullOrWhiteSpace(text)));
        if (prompt.Contains('\0') || Encoding.UTF8.GetByteCount(prompt) > MaximumPromptBytes)
            throw new ArgumentException("The editing prompt is too long. Shorten it and preview again.");
        return new() { PresetId = preset.Id, PresetRevision = preset.Revision, UserPrompt = userPrompt,
            EffectivePrompt = prompt, RequestedOutput = output };
    }
}
