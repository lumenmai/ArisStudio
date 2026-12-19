using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Aris.Compiler.Cli;

internal static class RpcFraming
{
    private const int MaxBody = 128 * 1024 * 1024;

    public static byte[]? Read(Stream input)
    {
        var header = new List<byte>(32);
        while (header.Count < 8192)
        {
            int b = input.ReadByte();
            if (b < 0 && header.Count == 0) return null;
            if (b < 0 || b > 127) throw new InvalidDataException("Invalid or incomplete frame header.");
            header.Add((byte)b);
            if (header is [.., 13, 10, 13, 10]) break;
        }
        if (header is not [.., 13, 10, 13, 10]) throw new InvalidDataException("Oversized frame header.");
        int? length = null;
        foreach (var line in Encoding.ASCII.GetString(header.ToArray())[..^4].Split("\r\n"))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0) throw new InvalidDataException("Invalid frame header field.");
            if (!line[..colon].Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
            if (length.HasValue || !int.TryParse(line.AsSpan(colon + 1).Trim(), NumberStyles.None,
                    CultureInfo.InvariantCulture, out int bytes) || bytes > MaxBody)
                throw new InvalidDataException("Invalid Content-Length.");
            length = bytes;
        }
        int total = length ?? throw new InvalidDataException("Missing Content-Length.");
        const int StreamThreshold = 1024 * 1024;
        if (total <= StreamThreshold)
        {
            var body = new byte[total];
            input.ReadExactly(body);
            return body;
        }

        // Read large frames incrementally so an oversized header followed by immediate EOF
        // cannot trigger a 128 MB upfront allocation.
        using var ms = new MemoryStream(Math.Min(total, 65536));
        var chunk = new byte[65536];
        int remaining = total;
        while (remaining > 0)
        {
            int n = input.Read(chunk, 0, Math.Min(chunk.Length, remaining));
            if (n <= 0) throw new EndOfStreamException("Unable to read beyond the end of the stream.");
            ms.Write(chunk, 0, n);
            remaining -= n;
        }
        return ms.ToArray();
    }

    public static void Write(Stream output, ReadOnlySpan<byte> body)
    {
        output.Write(Encoding.ASCII.GetBytes(FormattableString.Invariant($"Content-Length: {body.Length}\r\n\r\n")));
        output.Write(body);
        output.Flush();
    }
}

internal sealed class RpcServer(CompilerService service)
{
    private static readonly JsonElement EmptyParams = JsonSerializer.Deserialize("{}"u8, WireJson.Default.JsonElement);

    public void Run(Stream stdin, Stream stdout)
    {
        using var input = new BufferedStream(stdin);
        while (!service.Stopped && RpcFraming.Read(input) is {} body)
        {
            var changes = new List<GenerationIds>();
            JsonElement? response;
            try
            {
                // The DOM can defer decoding strings. Validate the entire wire payload,
                // including unused fields, before dispatching a request with side effects.
                CompilerService.Utf8.GetCharCount(body);
                var message = JsonSerializer.Deserialize(body, WireJson.Default.JsonElement);
                if (message.ValueKind == JsonValueKind.Array && message.GetArrayLength() > 0)
                {
                    var replies = new List<JsonElement>();
                    foreach (var item in message.EnumerateArray())
                    {
                        if (service.Stopped)
                        {
                            if (item.ValueKind == JsonValueKind.Object && item.TryGetProperty("id", out var stoppedId))
                                replies.Add(Error(stoppedId, new(-32600, "Compiler service is shutting down.")));
                            continue;
                        }
                        if (Handle(item, changes) is {} reply) replies.Add(reply);
                    }
                    response = replies.Count == 0 ? null : JsonSerializer.SerializeToElement(replies.ToArray(), WireJson.Default.JsonElementArray);
                }
                else response = Handle(message, changes);
            }
            catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
            {
                response = Error(null, new(-32700, ex.Message));
            }
            if (response is {} result)
                RpcFraming.Write(stdout, JsonSerializer.SerializeToUtf8Bytes(result, WireJson.Default.JsonElement));
            foreach (var ids in changes)
                RpcFraming.Write(stdout, JsonSerializer.SerializeToUtf8Bytes(new Notification("2.0", "catalogChanged", ids), WireJson.Default.Notification));
        }
    }

    private static JsonElement Error(JsonElement? id, RpcFault fault) =>
        JsonSerializer.SerializeToElement(new Failure("2.0", id, fault.Error), WireJson.Default.Failure);

    private JsonElement? Handle(JsonElement message, List<GenerationIds> changes)
    {
        Request? req;
        try { req = message.Deserialize(WireJson.Default.Request); }
        catch (JsonException ex) { return Error(null, new(-32600, ex.Message)); }
        if (req == null || req.Jsonrpc != "2.0" || string.IsNullOrEmpty(req.Method))
            return Error(null, new(-32600, "Invalid JSON-RPC request."));
        bool notification = req.Id.ValueKind == JsonValueKind.Undefined;
        if (!notification && req.Id.ValueKind != JsonValueKind.String &&
            (req.Id.ValueKind != JsonValueKind.Number || !req.Id.TryGetInt64(out long n) ||
             n is < -CompilerService.MaxSafeInteger or > CompilerService.MaxSafeInteger))
            return Error(null, new(-32600, "Invalid request ID."));
        try
        {
            var p = req.Params.ValueKind == JsonValueKind.Undefined ? EmptyParams : req.Params;
            if (p.ValueKind != JsonValueKind.Object) throw RpcFault.Invalid("Expected named parameters.");
            var result = service.Call(req.Method, p);
            if (service.TakeChange() is {} ids) changes.Add(ids);
            return notification ? null :
                JsonSerializer.SerializeToElement(new Success("2.0", req.Id, result), WireJson.Default.Success);
        }
        catch (RpcFault ex) { return notification ? null : Error(req.Id, ex); }
        catch (Exception ex) when (ex is JsonException or DecoderFallbackException or EncoderFallbackException)
        {
            return notification ? null : Error(req.Id, RpcFault.Invalid(ex.Message));
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return notification ? null : Error(req.Id, new(-32603, "Internal compiler service error."));
        }
    }
}
