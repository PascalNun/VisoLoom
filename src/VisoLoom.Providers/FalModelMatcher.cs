using System.Text.Json;
using VisoLoom.Core;
using VisoLoom.Protocol;

namespace VisoLoom.Providers;

internal enum FalAdapterKind { SingleReference, ReferenceList }

// Everything needed to build requests and decode results without another
// network call. Derived from the recorded schema only; never executed.
internal sealed record FalBinding(
    string EndpointId,
    string DisplayName,
    FalAdapterKind Kind,
    ResolutionConstraints Limits,
    bool UseStrength,
    bool UseDepth,
    bool SendImageSize,
    bool SendNumImages,
    string Version);

internal sealed record FalRejection(string EndpointId, string Reason);

// Reviewed exception table: exact endpoint IDs with misleading metadata,
// narrower limits or known problems. Exclusions win over any schema match,
// and no exception can bypass input or result validation.
internal static class FalExceptions
{
    internal static readonly IReadOnlyDictionary<string, string> Exclusions =
        new Dictionary<string, string>(StringComparer.Ordinal);

    // Published capabilities use these reviewed limits, so the resolved
    // binding must narrow the schema to the same canvas during submission.
    internal static readonly IReadOnlyDictionary<string, ResolutionConstraints> NarrowedLimits =
        FalImageProvider.ReviewedProfiles.ToDictionary(profile => profile.Id, profile => profile.Resolution, StringComparer.Ordinal);

    internal static IReadOnlyList<string> Ids =>
        Exclusions.Keys.Concat(NarrowedLimits.Keys).Distinct(StringComparer.Ordinal).ToArray();
}

/// <summary>Matches recorded fal.ai OpenAPI definitions against the two supported editing contracts.</summary>
internal static class FalModelMatcher
{
    private const int MaximumReferenceDepth = 16;
    private const int MaximumEdge = 16384;
    private const long MaximumPixels = ResolutionPlanner.ExportPixelLimit;

    // Positive task evidence: known editing families and explicit metadata.
    // A matching set of JSON fields alone cannot distinguish a whole-view
    // edit from a style transfer or a cutout tool, so ambiguous tasks are held for review.
    private static readonly string[] RejectedTags =
        ["upscale", "upscaler", "super-resolution", "background-removal", "video", "training", "style-transfer", "text-to-image"];

    private static readonly string[] ReferenceListEvidence = ["image-editing", "multi-reference"];

    // Required fields a supported request can satisfy from the prepared
    // reference, the reviewed prompt and the fixed canvas options.
    private static readonly string[] SatisfiableRequired =
        ["prompt", "image_url", "image_urls", "image_size", "num_images", "output_format", "sync_mode"];

    public static bool TryMatch(JsonElement entry, IReadOnlyDictionary<string, string> exclusions,
        IReadOnlyDictionary<string, ResolutionConstraints> narrowedLimits, out FalBinding? binding, out string rejection)
    {
        binding = null;
        rejection = "";
        if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("endpoint_id", out var idNode) ||
            idNode.ValueKind != JsonValueKind.String || idNode.GetString() is not { Length: > 0 } endpointId ||
            !FalImageProvider.IsEndpointId(endpointId))
        {
            rejection = "invalidIdentifier";
            return false;
        }
        if (exclusions.TryGetValue(endpointId, out var exclusion))
        {
            rejection = "excluded:" + exclusion;
            return false;
        }
        if (!entry.TryGetProperty("openapi", out var openapi) || openapi.ValueKind != JsonValueKind.Object)
        {
            rejection = "definitionMissing";
            return false;
        }
        string displayName = endpointId;
        string status = "";
        bool knownFamily = IsSeedreamFamily(endpointId) || FalImageProvider.RecommendedIds.Contains(endpointId);
        if (entry.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object)
        {
            if (metadata.TryGetProperty("status", out var statusNode) && statusNode.ValueKind == JsonValueKind.String)
                status = statusNode.GetString()!;
            if (metadata.TryGetProperty("display_name", out var nameNode) && nameNode.ValueKind == JsonValueKind.String &&
                nameNode.GetString() is { Length: > 0 and <= 256 } name && !name.Any(char.IsControl))
                displayName = name;
            if (!knownFamily && metadata.TryGetProperty("category", out var categoryNode) &&
                categoryNode.ValueKind == JsonValueKind.String && categoryNode.GetString() != "image-to-image")
            {
                rejection = "wrongCategory";
                return false;
            }
            if (metadata.TryGetProperty("tags", out var tagsNode) && tagsNode.ValueKind == JsonValueKind.Array)
                foreach (var tag in tagsNode.EnumerateArray())
                    if (tag.ValueKind == JsonValueKind.String && tag.GetString() is { } value &&
                        RejectedTags.Contains(value, StringComparer.Ordinal))
                    {
                        rejection = "excludedTask";
                        return false;
                    }
        }
        if (status.Length != 0 && status != "active")
        {
            rejection = "inactive";
            return false;
        }
        if (!knownFamily && !HasEditingEvidence(entry))
        {
            rejection = "unverifiedTask";
            return false;
        }
        if (!TryGetOperation(openapi, out var operationPath, out var operation, out rejection) ||
            !TryResolveRequest(operation, openapi, out var request, out rejection) ||
            !TryMatchRequest(endpointId, displayName, request, openapi, narrowedLimits,
                out binding, out rejection) ||
            !TryReadResult(operation, operationPath, openapi, out rejection))
            return false;
        return true;
    }

    internal static bool IsSeedreamFamily(string endpointId) =>
        endpointId.StartsWith("bytedance/seedream/", StringComparison.Ordinal) &&
        endpointId.EndsWith("/edit", StringComparison.Ordinal);

    private static bool HasEditingEvidence(JsonElement entry) =>
        entry.TryGetProperty("metadata", out var metadata) && metadata.ValueKind == JsonValueKind.Object &&
        metadata.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array &&
        tags.EnumerateArray().Any(tag => tag.ValueKind == JsonValueKind.String &&
            tag.GetString() is { } value && ReferenceListEvidence.Contains(value, StringComparer.Ordinal));

    // The single generation POST: exactly one is unambiguous, anything else is held for review.
    internal static bool TryGetOperation(JsonElement openapi, out string operationPath, out JsonElement operation, out string rejection)
    {
        operationPath = "";
        operation = default;
        rejection = "";
        if (!openapi.TryGetProperty("paths", out var paths) || paths.ValueKind != JsonValueKind.Object)
        {
            rejection = "invalidDefinition";
            return false;
        }
        List<JsonProperty> posts = [];
        foreach (var path in paths.EnumerateObject())
            if (path.Value.ValueKind == JsonValueKind.Object && path.Value.TryGetProperty("post", out var post) &&
                post.ValueKind == JsonValueKind.Object)
                posts.Add(path);
        if (posts.Count != 1)
        {
            rejection = "ambiguousOperation";
            return false;
        }
        operationPath = posts[0].Name;
        operation = posts[0].Value.GetProperty("post");
        return true;
    }

    internal static bool TryResolveRequest(JsonElement operation, JsonElement openapi, out JsonElement request, out string rejection)
    {
        request = default;
        rejection = "";
        if (!operation.TryGetProperty("requestBody", out var body) || body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("required", out var required) || required.ValueKind != JsonValueKind.True ||
            !TryGetJsonSchema(body, out var schema))
        {
            rejection = "invalidDefinition";
            return false;
        }
        if (!TryResolve(schema, openapi, [], 0, out var resolved, out rejection))
            return false;
        if (resolved.ValueKind != JsonValueKind.Object || !resolved.TryGetProperty("properties", out var properties) ||
            properties.ValueKind != JsonValueKind.Object)
        {
            rejection = "unsupportedRequest";
            return false;
        }
        request = resolved;
        return true;
    }

    internal static bool TryMatchRequest(string endpointId, string displayName, JsonElement request,
        JsonElement openapi, IReadOnlyDictionary<string, ResolutionConstraints> narrowedLimits,
        out FalBinding? binding, out string rejection)
    {
        binding = null;
        rejection = "";
        var properties = request.GetProperty("properties");
        var required = request.TryGetProperty("required", out var requiredNode) && requiredNode.ValueKind == JsonValueKind.Array
            ? requiredNode.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()!).ToHashSet(StringComparer.Ordinal)
            : [];
        if (required.Any(field => field.Contains("mask", StringComparison.OrdinalIgnoreCase)))
        {
            rejection = "maskRequired";
            return false;
        }
        foreach (var field in required)
            if (!SatisfiableRequired.Contains(field, StringComparer.Ordinal))
            {
                rejection = "unknownMandatoryField";
                return false;
            }
        if (!properties.TryGetProperty("prompt", out var prompt) || prompt.ValueKind != JsonValueKind.Object ||
            prompt.TryGetProperty("type", out var promptType) && promptType.ValueKind == JsonValueKind.String && promptType.GetString() != "string")
        {
            rejection = "unsupportedRequest";
            return false;
        }
        bool hasList = properties.TryGetProperty("image_urls", out var listNode) && listNode.ValueKind == JsonValueKind.Object &&
            listNode.TryGetProperty("type", out var listType) && listType.ValueKind == JsonValueKind.String && listType.GetString() == "array";
        bool hasSingle = properties.TryGetProperty("image_url", out var singleNode) && singleNode.ValueKind == JsonValueKind.Object &&
            singleNode.TryGetProperty("type", out var singleType) && singleType.ValueKind == JsonValueKind.String && singleType.GetString() == "string";
        if (hasList == hasSingle)
        {
            rejection = hasList ? "ambiguousImageInput" : "noReferenceInput";
            return false;
        }
        if (hasList)
        {
            if (!required.Contains("image_urls"))
            {
                rejection = "noReferenceInput";
                return false;
            }
            if (listNode.TryGetProperty("minItems", out var minimum) && minimum.ValueKind == JsonValueKind.Number && minimum.GetInt32() > 1)
            {
                rejection = "multipleReferencesRequired";
                return false;
            }
        }
        else if (!required.Contains("image_url"))
        {
            rejection = "noReferenceInput";
            return false;
        }
        var kind = hasList ? FalAdapterKind.ReferenceList : FalAdapterKind.SingleReference;
        if (!TryReadCanvas(properties, openapi, out var limits, out var sendImageSize, out rejection))
            return false;
        bool sendNumImages = properties.TryGetProperty("num_images", out var countNode) && countNode.ValueKind == JsonValueKind.Object &&
            (!countNode.TryGetProperty("maximum", out var maximum) || maximum.ValueKind != JsonValueKind.Number || maximum.GetDouble() >= 1);
        if (!sendNumImages)
        {
            rejection = "outputCountUnsupported";
            return false;
        }
        if (!properties.TryGetProperty("output_format", out var formatNode) || formatNode.ValueKind != JsonValueKind.Object ||
            !formatNode.TryGetProperty("enum", out var formats) || formats.ValueKind != JsonValueKind.Array ||
            !formats.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.GetString() == "png"))
        {
            rejection = "pngNotGuaranteed";
            return false;
        }
        if (!properties.TryGetProperty("sync_mode", out var syncNode) || syncNode.ValueKind != JsonValueKind.Object ||
            syncNode.TryGetProperty("type", out var syncType) && syncType.ValueKind == JsonValueKind.String && syncType.GetString() != "boolean")
        {
            rejection = "urlOnlyResult";
            return false;
        }
        if (narrowedLimits.TryGetValue(endpointId, out var narrower))
            limits = narrower;
        if (limits.MinEdge <= 0 || limits.MaxEdge < limits.MinEdge || limits.MaxEdge > MaximumEdge ||
            limits.MinPixels <= 0 || limits.MaxPixels < limits.MinPixels || limits.MaxPixels > MaximumPixels ||
            limits.DimensionMultiple is <= 0 or > 1024 ||
            limits.MaximumAspectRatio is { } aspect && (!double.IsFinite(aspect) || aspect < 1))
        {
            rejection = "impossibleFraming";
            return false;
        }
        bool legacyFlux = endpointId == FalImageProvider.ModelId;
        binding = new(endpointId, displayName, kind, limits, UseStrength: legacyFlux, UseDepth: legacyFlux,
            SendImageSize: sendImageSize, SendNumImages: sendNumImages, Version: ContractVersion(kind, limits));
        return true;
    }

    private static string ContractVersion(FalAdapterKind kind, ResolutionConstraints limits) => string.Join('/',
        "fal-m1", kind == FalAdapterKind.ReferenceList ? "reference-list" : "single-reference",
        $"p{limits.MinPixels}-{limits.MaxPixels}", $"e{limits.MinEdge}-{limits.MaxEdge}",
        limits.MaximumAspectRatio is { } aspect ? $"a{aspect:0.###}" : "a0", "png");

    // The chosen size variant must accept an explicit width and height, and
    // its documented bounds are intersected with VisoLoom's limits.
    private static bool TryReadCanvas(JsonElement properties, JsonElement openapi, out ResolutionConstraints limits,
        out bool supported, out string rejection)
    {
        limits = new() { IsKnown = false, MinEdge = 0, MaxEdge = 0, MinPixels = 0, MaxPixels = 0 };
        supported = false;
        rejection = "";
        if (!properties.TryGetProperty("image_size", out var sizeProperty) || sizeProperty.ValueKind != JsonValueKind.Object)
        {
            rejection = "framingUnsupported";
            return false;
        }
        if (!TryResolve(sizeProperty, openapi, [], 0, out var variant, out rejection))
            return false;
        if (variant.ValueKind != JsonValueKind.Object || !variant.TryGetProperty("properties", out var dimensions) ||
            dimensions.ValueKind != JsonValueKind.Object ||
            !dimensions.TryGetProperty("width", out var width) || width.ValueKind != JsonValueKind.Object ||
            !dimensions.TryGetProperty("height", out var height) || height.ValueKind != JsonValueKind.Object)
        {
            rejection = "framingUnsupported";
            return false;
        }
        long perDimension = MaximumEdge;
        foreach (var dimension in new[] { width, height })
            if (dimension.TryGetProperty("maximum", out var maximum) && maximum.ValueKind == JsonValueKind.Number &&
                maximum.TryGetInt64(out long bound) && bound > 0)
                perDimension = Math.Min(perDimension, bound);
        long minArea = 1, maxArea = Math.Min(perDimension * perDimension, MaximumPixels);
        double? aspect = null;
        if (sizeProperty.TryGetProperty("x-fal", out var extension) && extension.ValueKind == JsonValueKind.Object)
        {
            if (extension.TryGetProperty("min_area", out var minimumArea) && minimumArea.ValueKind == JsonValueKind.Number &&
                minimumArea.TryGetInt64(out long minimum) && minimum > 0)
                minArea = minimum;
            if (extension.TryGetProperty("max_area", out var maximumArea) && maximumArea.ValueKind == JsonValueKind.Number &&
                maximumArea.TryGetInt64(out long maximum) && maximum > 0)
                maxArea = Math.Min(maximum, MaximumPixels);
            if (extension.TryGetProperty("max_aspect_ratio", out var maximumAspect) && maximumAspect.ValueKind == JsonValueKind.Number &&
                maximumAspect.TryGetDouble(out double ratio) && double.IsFinite(ratio) && ratio >= 1)
                aspect = Math.Floor(ratio);
        }
        if (minArea > maxArea)
        {
            rejection = "impossibleFraming";
            return false;
        }
        limits = new()
        {
            IsKnown = true,
            MinEdge = 64,
            MaxEdge = (int)Math.Min(perDimension, MaximumEdge),
            MinPixels = minArea,
            MaxPixels = maxArea,
            DimensionMultiple = 16,
            MaximumAspectRatio = aspect,
            AllowUpscaling = true,
            AllowFractionalSampling = true
        };
        supported = true;
        return true;
    }

    // Queue-shaped submissions describe only queue status; the generated
    // images live in the matching result GET at the operation's request path.
    internal static bool TryReadResult(JsonElement operation, string operationPath, JsonElement openapi, out string rejection)
    {
        rejection = "";
        if (!operation.TryGetProperty("responses", out var responses) || responses.ValueKind != JsonValueKind.Object ||
            !responses.TryGetProperty("200", out var ok) || ok.ValueKind != JsonValueKind.Object ||
            !TryGetJsonSchema(ok, out var schema) ||
            !TryResolve(schema, openapi, [], 0, out var submission, out rejection))
        {
            rejection = "invalidSubmission";
            return false;
        }
        JsonElement output = submission;
        if (IsQueueStatus(submission))
        {
            if (!openapi.TryGetProperty("paths", out var paths) || paths.ValueKind != JsonValueKind.Object)
            {
                rejection = "resultPaths";
                return false;
            }
            if (!paths.TryGetProperty(operationPath + "/requests/{request_id}", out var result) ||
                result.ValueKind != JsonValueKind.Object)
            {
                rejection = "resultPath:" + operationPath;
                return false;
            }
            if (!result.TryGetProperty("get", out var getResult) || getResult.ValueKind != JsonValueKind.Object)
            {
                rejection = "resultGet";
                return false;
            }
            if (!getResult.TryGetProperty("responses", out var resultResponses) || resultResponses.ValueKind != JsonValueKind.Object ||
                !resultResponses.TryGetProperty("200", out var resultOk) || resultOk.ValueKind != JsonValueKind.Object ||
                !TryGetJsonSchema(resultOk, out var resultSchema))
            {
                rejection = "resultSchema";
                return false;
            }
            if (!TryResolve(resultSchema, openapi, [], 0, out output, out rejection))
                return false;
        }
        if (output.ValueKind != JsonValueKind.Object ||
            !output.TryGetProperty("required", out var required) || required.ValueKind != JsonValueKind.Array ||
            !required.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String && item.GetString() == "images") ||
            !output.TryGetProperty("properties", out var outputProperties) || outputProperties.ValueKind != JsonValueKind.Object ||
            !outputProperties.TryGetProperty("images", out var images) || images.ValueKind != JsonValueKind.Object ||
            !images.TryGetProperty("items", out var item) ||
            !TryResolve(item, openapi, [], 0, out var image, out rejection) ||
            image.ValueKind != JsonValueKind.Object ||
            !image.TryGetProperty("required", out var imageRequired) || imageRequired.ValueKind != JsonValueKind.Array ||
            !imageRequired.EnumerateArray().Any(entry => entry.ValueKind == JsonValueKind.String && entry.GetString() == "url"))
        {
            rejection = "unsupportedResult";
            return false;
        }
        return true;
    }

    private static bool IsQueueStatus(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("required", out var required) ||
            required.ValueKind != JsonValueKind.Array)
            return false;
        var names = required.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString()).ToHashSet(StringComparer.Ordinal);
        return names.Contains("status") && names.Contains("request_id");
    }

    private static bool TryGetJsonSchema(JsonElement container, out JsonElement schema)
    {
        schema = default;
        return container.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Object &&
            content.TryGetProperty("application/json", out var json) && json.ValueKind == JsonValueKind.Object &&
            json.TryGetProperty("schema", out schema);
    }

    // Follows only local component references with a bounded depth and cycle
    // detection. A union is accepted only when exactly one choice is supported.
    internal static bool TryResolve(JsonElement node, JsonElement openapi, HashSet<string> chain, int depth,
        out JsonElement resolved, out string rejection)
    {
        resolved = default;
        rejection = "invalidDefinition";
        if (depth > MaximumReferenceDepth)
        {
            rejection = "referenceDepth";
            return false;
        }
        if (node.ValueKind != JsonValueKind.Object)
            return false;
        if (node.TryGetProperty("$ref", out var reference) && reference.ValueKind == JsonValueKind.String)
        {
            string? target = reference.GetString();
            if (target is null || !target.StartsWith("#/components/", StringComparison.Ordinal) ||
                openapi.ValueKind != JsonValueKind.Object || !chain.Add(target))
            {
                rejection = "externalReference";
                return false;
            }
            try
            {
                JsonElement current = openapi;
                foreach (var segment in target["#/".Length..].Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    // Never alias the out argument with the receiver: TryGetProperty
                    // clears its out parameter before reading the element it enumerates.
                    if (!current.TryGetProperty(segment, out var next))
                    {
                        rejection = "invalidDefinition";
                        return false;
                    }
                    current = next;
                }
                return TryResolve(current, openapi, chain, depth + 1, out resolved, out rejection);
            }
            finally
            {
                chain.Remove(target);
            }
        }
        if (node.TryGetProperty("anyOf", out var anyOf) && anyOf.ValueKind == JsonValueKind.Array && anyOf.GetArrayLength() != 0)
            return TryResolveUnion(anyOf.EnumerateArray(), openapi, chain, depth, out resolved, out rejection);
        if (node.TryGetProperty("oneOf", out var oneOf) && oneOf.ValueKind == JsonValueKind.Array && oneOf.GetArrayLength() != 0)
            return TryResolveUnion(oneOf.EnumerateArray(), openapi, chain, depth, out resolved, out rejection);
        if (node.TryGetProperty("allOf", out var allOf) && allOf.ValueKind == JsonValueKind.Array && allOf.GetArrayLength() != 0)
        {
            rejection = "unsupportedSchema";
            return false;
        }
        resolved = node;
        return true;
    }

    private static bool TryResolveUnion(JsonElement.ArrayEnumerator choices, JsonElement openapi, HashSet<string> chain,
        int depth, out JsonElement resolved, out string rejection)
    {
        resolved = default;
        rejection = "ambiguousSchema";
        List<JsonElement> supported = [];
        foreach (var choice in choices)
        {
            if (!TryResolve(choice, openapi, chain, depth + 1, out var option, out _))
                continue;
            if (option.ValueKind == JsonValueKind.Object && option.TryGetProperty("properties", out _))
                supported.Add(option);
        }
        if (supported.Count == 1)
        {
            resolved = supported[0];
            rejection = "";
            return true;
        }
        return false;
    }
}
