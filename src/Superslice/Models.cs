using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Superslice
{
    // Statuses, slicers and other enums are plain strings so a new API value never breaks parsing.
    // The constants below name the values known today.

    public static class Slicers
    {
        public const string BambuStudio = "bambu-studio";
        public const string CrealityPrint = "creality-print";
        public const string ElegooSlicer = "elegoo-slicer";
        public const string OrcaSlicer = "orca-slicer";
        public const string PrusaSlicer = "prusa-slicer";
    }

    public static class SliceStatus
    {
        public const string AwaitingModel = "awaiting_model";
        public const string Queued = "queued";
        public const string Processing = "processing";
        public const string Succeeded = "succeeded";
        public const string Failed = "failed";
    }

    public static class ModelSettings
    {
        public const string Preset = "preset";
        public const string Model = "model";
        public const string Both = "both";
    }

    public static class SlicerMode
    {
        public const string Off = "off";
        public const string Latest = "latest";
        public const string Pick = "pick";
    }

    public static class PricingBasis
    {
        public const string Gram = "gram";
        public const string Hour = "hour";
        public const string Order = "order";
        public const string Percent = "percent";
    }

    // ---- requests ----

    /// <summary>A model file to upload.</summary>
    public sealed class SupersliceFile
    {
        internal SupersliceFile(byte[] bytes, string fileName) { Bytes = bytes; FileName = fileName; }
        internal byte[] Bytes { get; }
        public string FileName { get; }

        public static SupersliceFile FromPath(string path) => new(File.ReadAllBytes(path), Path.GetFileName(path));

        public static SupersliceFile FromBytes(byte[] bytes, string fileName) => new(bytes, fileName);

        // The stream is read into memory so a retried upload can be sent again.
        public static SupersliceFile FromStream(Stream stream, string fileName)
        {
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return new SupersliceFile(ms.ToArray(), fileName);
        }
    }

    /// <summary>A preset by system name, or a partner preset by id. A string converts implicitly to a name.</summary>
    [JsonConverter(typeof(PresetRefConverter))]
    public sealed record PresetRef
    {
        public string? Name { get; init; }
        public string? PresetId { get; init; }
        public static PresetRef FromName(string name) => new() { Name = name };
        public static PresetRef FromId(string presetId) => new() { PresetId = presetId };
        public static implicit operator PresetRef(string name) => FromName(name);
    }

    internal sealed class PresetRefConverter : JsonConverter<PresetRef>
    {
        public override PresetRef? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String) return PresetRef.FromName(reader.GetString()!);
            using var doc = JsonDocument.ParseValue(ref reader);
            return doc.RootElement.TryGetProperty("preset_id", out var id) ? PresetRef.FromId(id.GetString()!) : null;
        }

        public override void Write(Utf8JsonWriter writer, PresetRef value, JsonSerializerOptions options)
        {
            if (value.PresetId != null)
            {
                writer.WriteStartObject();
                writer.WriteString("preset_id", value.PresetId);
                writer.WriteEndObject();
            }
            else writer.WriteStringValue(value.Name);
        }
    }

    /// <summary>A model already known to the API, or a file to download.</summary>
    public sealed record ModelRef
    {
        public string? Id { get; init; }
        public string? SourceUrl { get; init; }
        public string? Filename { get; init; }
        public static ModelRef FromId(string id) => new() { Id = id };
        public static ModelRef FromUrl(string sourceUrl, string? filename = null) => new() { SourceUrl = sourceUrl, Filename = filename };
    }

    public sealed record SupportSettings
    {
        public bool? Enabled { get; init; }
        public string? Type { get; init; }
        public bool? BuildPlateOnly { get; init; }
    }

    /// <summary>
    /// Settings for <c>Slices.CreateAsync</c>. Set <see cref="File"/> to upload, or <see cref="Model"/>
    /// to reuse a model or link a file. Exactly one of the two is required.
    /// </summary>
    public sealed record SliceCreateParams
    {
        public string Slicer { get; init; } = "";
        public PresetRef Printer { get; init; } = null!;
        public PresetRef Process { get; init; } = null!;
        public PresetRef Filament { get; init; } = null!;
        public string? EngineRelease { get; init; }
        public string? ModelSettings { get; init; }
        public string? PlateType { get; init; }
        /// <summary>The model's size in percent, 10 to 1000; 100 is as uploaded. Not on creality-print.</summary>
        public double? Scale { get; init; }
        /// <summary>Let the slicer turn the model to print best. bambu-studio, elegoo-slicer and orca-slicer only.</summary>
        public bool? Orient { get; init; }
        public SupportSettings? Supports { get; init; }
        public IDictionary<string, string>? Overrides { get; init; }
        public string? CallbackUrl { get; init; }
        public IDictionary<string, object?>? Metadata { get; init; }
        public ModelRef? Model { get; init; }
        [JsonIgnore] public SupersliceFile? File { get; init; }
    }

    public sealed record SliceListParams
    {
        public int? Limit { get; init; }
        public string? Cursor { get; init; }
    }

    public sealed record SlicerUpdate
    {
        public string Mode { get; init; } = "";
        /// <summary>Pick mode: the app versions to allow and how each tracks presets.</summary>
        public IReadOnlyList<SlicerVersionChoice>? Versions { get; init; }
    }

    public sealed record SlicerVersionChoice
    {
        public string AppVersion { get; init; } = "";
        /// <summary>"latest" (the default when null), or a preset version to stay on.</summary>
        public string? Presets { get; init; }
    }

    /// <summary>
    /// A different amount when a slice matches. Kind "filament", "machine" or "process" uses Slicer and Preset or PresetId;
    /// "supports" uses Value "on" or "off"; "setting" uses Slicer, Key and Value; "metadata" uses Key and Value.
    /// </summary>
    public sealed record PricingVariationRequest
    {
        public string Kind { get; init; } = "";
        public string? Slicer { get; init; }
        public string Amount { get; init; } = "";
        public string? Preset { get; init; }
        public string? PresetId { get; init; }
        public string? Key { get; init; }
        public string? Value { get; init; }
    }

    public sealed record PricingLineRequest
    {
        public string Name { get; init; } = "";
        public string Basis { get; init; } = "";
        public string Amount { get; init; } = "";
        public IReadOnlyList<PricingVariationRequest> Variations { get; init; } = Array.Empty<PricingVariationRequest>();
    }

    public sealed record PricingRulesRequest
    {
        public bool Enabled { get; init; }
        public string Currency { get; init; } = "";
        public string Minimum { get; init; } = "";
        public IReadOnlyList<PricingLineRequest> Lines { get; init; } = Array.Empty<PricingLineRequest>();
    }

    // ---- responses ----

    public sealed record ErrorInfo
    {
        public string Code { get; init; } = "";
        public string? Message { get; init; }
    }

    public sealed record SliceModel
    {
        public string Id { get; init; } = "";
        public string Filename { get; init; } = "";
        public long? Bytes { get; init; }
    }

    public sealed record SliceEngine
    {
        public string Release { get; init; } = "";
        public string Slicer { get; init; } = "";
        public string Version { get; init; } = "";
        public string Profiles { get; init; } = "";
    }

    public sealed record SlicePreset
    {
        public string Printer { get; init; } = "";
        public string Process { get; init; } = "";
        public string Filament { get; init; } = "";
        public string? Plate { get; init; }
    }

    public sealed record SupportResult
    {
        public bool Enabled { get; init; }
        public string? Type { get; init; }
        public bool? BuildPlateOnly { get; init; }
        public double? FilamentG { get; init; }
        public double? PrintTimeS { get; init; }
    }

    public sealed record PlateResult
    {
        public int Index { get; init; }
        public double PrintTimeS { get; init; }
        public double? ModelTimeS { get; init; }
        public double? SilentTimeS { get; init; }
        public double FilamentG { get; init; }
        public double FilamentMm { get; init; }
        public double? SupportFilamentG { get; init; }
    }

    public sealed record SliceResult
    {
        public long PrintTimeS { get; init; }
        public long? ModelTimeS { get; init; }
        public long? SilentTimeS { get; init; }
        public double FilamentG { get; init; }
        public double FilamentMm { get; init; }
        public SupportResult? Support { get; init; }
        public IReadOnlyList<PlateResult> Plates { get; init; } = Array.Empty<PlateResult>();
        public IReadOnlyDictionary<string, string> Applied { get; init; } = new Dictionary<string, string>();
    }

    public sealed record PriceLine
    {
        public string Name { get; init; } = "";
        public string Basis { get; init; } = "";
        public string Amount { get; init; } = "";
        public long AmountMinor { get; init; }
    }

    /// <summary>A price in the currency's minor unit (cents, for example). Never a float.</summary>
    public sealed record Price
    {
        public string Currency { get; init; } = "";
        public long TotalMinor { get; init; }
        public IReadOnlyList<PriceLine> Lines { get; init; } = Array.Empty<PriceLine>();
        public long MinimumAdjustmentMinor { get; init; }
    }

    public sealed record PairedSlice
    {
        public string Id { get; init; } = "";
    }

    public sealed record Slice
    {
        public string Id { get; init; } = "";
        public string Status { get; init; } = "";
        public SliceModel Model { get; init; } = new();
        public SliceEngine Engine { get; init; } = new();
        public SlicePreset Preset { get; init; } = new();
        public IReadOnlyDictionary<string, string> Overrides { get; init; } = new Dictionary<string, string>();
        /// <summary>null when sliced as uploaded.</summary>
        public double? Scale { get; init; }
        public bool Orient { get; init; }
        public SliceResult? Result { get; init; }
        public ErrorInfo? Error { get; init; }
        public Price? Price { get; init; }
        public string? SettingsSource { get; init; }
        public PairedSlice? PairedSlice { get; init; }
        public IReadOnlyDictionary<string, JsonElement>? Metadata { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public DateTimeOffset? FinishedAt { get; init; }
    }

    public sealed record SliceList
    {
        public IReadOnlyList<Slice> Data { get; init; } = Array.Empty<Slice>();
        public string? NextCursor { get; init; }
    }

    public sealed record Model
    {
        public string Id { get; init; } = "";
        public string Status { get; init; } = "";
        public string Filename { get; init; } = "";
        public string Format { get; init; } = "";
        public long? Bytes { get; init; }
        public string? Sha256 { get; init; }
        public string? SourceUrl { get; init; }
        public ErrorInfo? Error { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public DateTimeOffset? ExpiresAt { get; init; }
    }

    public sealed record PresetRelease
    {
        public string EngineRelease { get; init; } = "";
        public string Status { get; init; } = "";
        public ErrorInfo? Error { get; init; }
        public DateTimeOffset? ValidatedAt { get; init; }
    }

    public sealed record Preset
    {
        public string Id { get; init; } = "";
        public string Slicer { get; init; } = "";
        public string Kind { get; init; } = "";
        public string Name { get; init; } = "";
        public string Base { get; init; } = "";
        public IReadOnlyDictionary<string, JsonElement> Settings { get; init; } = new Dictionary<string, JsonElement>();
        public string Status { get; init; } = "";
        public IReadOnlyList<PresetRelease> Releases { get; init; } = Array.Empty<PresetRelease>();
        public IReadOnlyList<string> UsedInPricing { get; init; } = Array.Empty<string>();
        public DateTimeOffset CreatedAt { get; init; }
    }

    public sealed record PricingVariation
    {
        public string Kind { get; init; } = "";
        public string Slicer { get; init; } = "";
        public string Amount { get; init; } = "";
        public string Preset { get; init; } = "";
        public string? PresetId { get; init; }
        public string? PresetStatus { get; init; }
        public string? Key { get; init; }
        public string? Value { get; init; }
    }

    public sealed record PricingLine
    {
        public string Name { get; init; } = "";
        public string Basis { get; init; } = "";
        public string Amount { get; init; } = "";
        public IReadOnlyList<PricingVariation> Variations { get; init; } = Array.Empty<PricingVariation>();
    }

    public sealed record PricingRules
    {
        public bool Enabled { get; init; }
        public string Currency { get; init; } = "";
        public string Minimum { get; init; } = "";
        public IReadOnlyList<PricingLine> Lines { get; init; } = Array.Empty<PricingLine>();
        public DateTimeOffset UpdatedAt { get; init; }
    }

    public sealed record Slicer
    {
        [JsonPropertyName("slicer")] public string Name { get; init; } = "";
        public string Mode { get; init; } = "";
        public IReadOnlyList<string> EngineReleases { get; init; } = Array.Empty<string>();
        public string? DefaultEngineRelease { get; init; }
        public IReadOnlyList<SlicerVersion> Versions { get; init; } = Array.Empty<SlicerVersion>();
    }

    public sealed record SlicerVersion
    {
        public string AppVersion { get; init; } = "";
        /// <summary>"latest", or the preset version this app version stays on.</summary>
        public string Presets { get; init; } = "";
        /// <summary>The release it resolves to now, or null if none is available.</summary>
        public string? EngineRelease { get; init; }
    }

    public sealed record EngineSupports
    {
        public IReadOnlyList<string> Types { get; init; } = Array.Empty<string>();
    }

    public sealed record Engine
    {
        public string Id { get; init; } = "";
        public string Slicer { get; init; } = "";
        public string Version { get; init; } = "";
        public string Profiles { get; init; } = "";
        public string Status { get; init; } = "";
        public EngineSupports Supports { get; init; } = new();
        public DateTimeOffset? ReleasedAt { get; init; }
        /// <summary>When this app version came out. Releases sort by it, newest first.</summary>
        public DateTimeOffset? AppReleasedAt { get; init; }
        public DateTimeOffset? RetiresAt { get; init; }
        /// <summary>The vendor's change notes for this release.</summary>
        public string? Notes { get; init; }
    }

    public sealed record Printer
    {
        public string Name { get; init; } = "";
        public string Vendor { get; init; } = "";
        public string? PrinterModel { get; init; }
        public IReadOnlyList<string>? PlateTypes { get; init; }
        public string? DefaultProcess { get; init; }
        public string? DefaultFilament { get; init; }
        public string? Unsupported { get; init; }
    }

    public sealed record ProcessPreset
    {
        public string Name { get; init; } = "";
        public string Vendor { get; init; } = "";
    }

    public sealed record FilamentPreset
    {
        public string Name { get; init; } = "";
        public string Vendor { get; init; } = "";
        public IReadOnlyList<string>? PlateTypes { get; init; }
        public double? Density { get; init; }
    }

    /// <summary>A verified callback. <see cref="Data"/> is the slice object for slice events.</summary>
    public sealed record WebhookEvent
    {
        public string Event { get; init; } = "";
        public string? EventId { get; init; }
        public DateTimeOffset? CreatedAt { get; init; }
        public JsonElement Data { get; init; }

        /// <summary>Reads <see cref="Data"/> as a <see cref="Slice"/> (for slice.completed and slice.failed).</summary>
        public Slice? GetSlice() => Data.ValueKind == JsonValueKind.Object ? Data.Deserialize<Slice>(Json.Options) : null;
    }
}
