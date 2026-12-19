using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aris.Compiler.Cli;

internal sealed record GenerationIds(string ProfileId, string SnapshotId);
internal sealed record InitializeResult(int ProtocolVersion, string CompilerVersion, string Phase, string[] Capabilities,
    string ProfileId, string SnapshotId, int TransitionCount, int BgmCount, string[] Warnings);
internal sealed record Diagnostic(string Severity, int? SourceLine, string Message, string Code,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Key = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Category = null);
internal sealed record DiagnosticsResult(string? DocId, long Revision, long DocVersion, string SourceSha256,
    string ProfileId, string SnapshotId, Diagnostic[] Diagnostics, List<string> ImplicitPreloads,
    int ExpandedLineCount, int BeatCount);
internal sealed record TransitionResult(string ProfileId, string SnapshotId, string IdToken, string Status,
    string FailedPhase, string? FailedType, string? CoverType, string? RevealType, float CoverSeconds, float RevealSeconds);
internal sealed record TypeSupport(string ProfileId, string SnapshotId, string Type, bool Supported);
internal sealed record BgmResult(string ProfileId, string SnapshotId, bool Found, string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Row);
internal sealed record TablesResult(string ProfileId, string SnapshotId, JsonElement Transitions, JsonElement Bgms);
internal sealed record ReloadResult(GenerationIds Old, GenerationIds New, string OldProfileId, string NewProfileId,
    string OldSnapshotId, string NewSnapshotId, bool Changed, string[] Warnings);
internal sealed record ErrorData(string Reason, string? ProfileId, string? SnapshotId);
internal sealed record RpcError(int Code, string Message, ErrorData Data);
internal sealed record Success(string Jsonrpc, JsonElement? Id, JsonElement? Result);
internal sealed record Failure(string Jsonrpc, JsonElement? Id, RpcError Error);
internal sealed record Notification(string Jsonrpc, string Method, GenerationIds Params);

internal sealed record Request(string Jsonrpc, string Method, JsonElement Id = default, JsonElement Params = default);
internal sealed record Document(string DocId, long Revision, string Text);
internal sealed record DiagnosticParams(string? Text = null, long? DocVersion = null, string EntryMode = "normal",
    Document? Document = null, string? DocId = null, long? Revision = null);
internal sealed record TransitionParams(string? IdToken = null, string? Type = null);
internal sealed record BgmParams(int Id);
internal sealed record SpanDto(int Start, int Length)
{
    internal static SpanDto From(TextSpan span) => new(span.Start, span.Length);
}
internal sealed record NodeDto(string Kind, SpanDto FullSpan, SpanDto ContentSpan, int StartLine,
    int EndLine, int StartColumn, int EndColumn, string RawText, NodeDto[] Children,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? GroupId)
{
    internal static NodeDto From(ScriptCstNode node, int depth = 0)
    {
        // Each tree level adds an object and a children array to the wire envelope.
        if (depth > 240) throw RpcFault.Invalid("CST exceeds the JSON response nesting limit.");
        return new(node.Kind.ToString(), SpanDto.From(node.FullSpan), SpanDto.From(node.ContentSpan),
            node.StartLine, node.EndLine, node.StartColumn, node.EndColumn, node.RawText,
            node.Children.Select(child => From(child, depth + 1)).ToArray(),
            node.GroupId?.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
internal sealed record ParseResult(long DocVersion, string SourceSha256, string ProfileId, string SnapshotId,
    bool HasBom, string LineEnding, NodeDto[] Nodes);
internal sealed record FormatResult(long DocVersion, string SourceSha256, string ProfileId, string SnapshotId,
    string FormattedText, bool Changed, TextEdit[] Edits);
internal sealed record EditParams(string Text, long DocVersion, SpanDto Span, string ExpectedKind, string NewContent,
    string? BaseHash = null);
internal sealed record EditResult(long DocVersion, string SourceSha256, string ProfileId, string SnapshotId,
    string Status, TextEdit? Edit, string? UpdatedText, string? UpdatedSourceSha256);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false, MaxDepth = 512)]
[JsonSerializable(typeof(CompileReport))]
[JsonSerializable(typeof(DiffReport))]
[JsonSerializable(typeof(DiffParams))]
[JsonSerializable(typeof(StringItem[]))]
[JsonSerializable(typeof(ParseResult))]
[JsonSerializable(typeof(FormatResult))]
[JsonSerializable(typeof(EditParams))]
[JsonSerializable(typeof(EditResult))]
[JsonSerializable(typeof(Request))]
[JsonSerializable(typeof(DiagnosticParams))]
[JsonSerializable(typeof(TransitionParams))]
[JsonSerializable(typeof(BgmParams))]
[JsonSerializable(typeof(InitializeResult))]
[JsonSerializable(typeof(DiagnosticsResult))]
[JsonSerializable(typeof(TransitionResult))]
[JsonSerializable(typeof(TypeSupport))]
[JsonSerializable(typeof(BgmResult))]
[JsonSerializable(typeof(TablesResult))]
[JsonSerializable(typeof(ReloadResult))]
[JsonSerializable(typeof(Failure))]
[JsonSerializable(typeof(Success))]
[JsonSerializable(typeof(Notification))]
[JsonSerializable(typeof(JsonElement[]))]
internal partial class WireJson : JsonSerializerContext;

internal sealed class RpcFault(int code, string message, GenerationIds? ids = null) : Exception(message)
{
    public RpcError Error => new(code, Message, new(Message, ids?.ProfileId, ids?.SnapshotId));
    public static RpcFault Invalid(string message) => new(-32602, message);
}
