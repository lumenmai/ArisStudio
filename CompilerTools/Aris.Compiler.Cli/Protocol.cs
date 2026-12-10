using System.Text.Json;
using System.Text.Json.Serialization;

namespace Aris.Compiler.Cli;

internal sealed record GenerationIds(string ProfileId, string SnapshotId);
internal sealed record InitializeResult(int ProtocolVersion, string CompilerVersion, string Phase, string[] Capabilities,
    string ProfileId, string SnapshotId, int TransitionCount, int BgmCount);
internal sealed record Diagnostic(string Severity, int? SourceLine, string Message);
internal sealed record DiagnosticsResult(string? DocId, long Revision, long DocVersion, string SourceSha256,
    string ProfileId, string SnapshotId, Diagnostic[] Diagnostics, List<string> ImplicitPreloads,
    int ExpandedLineCount, int BeatCount);
internal sealed record TransitionResult(string ProfileId, string SnapshotId, string IdToken, string Status,
    string FailedPhase, string? FailedType, string? CoverType, string? RevealType, float CoverSeconds, float RevealSeconds);
internal sealed record TypeSupport(string ProfileId, string SnapshotId, string Type, bool Supported);
internal sealed record BgmResult(string ProfileId, string SnapshotId, bool Found,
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

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false)]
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
