using System.Text.Json;

namespace DualPlay.Core.Contracts;

public enum IpcMessageKind
{
    Request = 0,
    Response = 1,
    Event = 2
}

public sealed record IpcEnvelope(
    string MessageId,
    IpcMessageKind Kind,
    string Name,
    bool Success,
    string? Error,
    string? PayloadJson,
    DateTimeOffset TimestampUtc)
{
    public static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public static IpcEnvelope CreateRequest<T>(string commandName, T payload)
    {
        return new IpcEnvelope(
            Guid.NewGuid().ToString("N"),
            IpcMessageKind.Request,
            commandName,
            true,
            null,
            JsonSerializer.Serialize(payload, SerializerOptions),
            DateTimeOffset.UtcNow);
    }

    public static IpcEnvelope CreateRequest(string commandName)
    {
        return new IpcEnvelope(
            Guid.NewGuid().ToString("N"),
            IpcMessageKind.Request,
            commandName,
            true,
            null,
            null,
            DateTimeOffset.UtcNow);
    }

    public static IpcEnvelope CreateResponse<T>(string messageId, string commandName, T payload)
    {
        return new IpcEnvelope(
            messageId,
            IpcMessageKind.Response,
            commandName,
            true,
            null,
            JsonSerializer.Serialize(payload, SerializerOptions),
            DateTimeOffset.UtcNow);
    }

    public static IpcEnvelope CreateError(string messageId, string commandName, string error)
    {
        return new IpcEnvelope(
            messageId,
            IpcMessageKind.Response,
            commandName,
            false,
            error,
            null,
            DateTimeOffset.UtcNow);
    }

    public static IpcEnvelope CreateEvent<T>(string eventName, T payload)
    {
        return new IpcEnvelope(
            Guid.NewGuid().ToString("N"),
            IpcMessageKind.Event,
            eventName,
            true,
            null,
            JsonSerializer.Serialize(payload, SerializerOptions),
            DateTimeOffset.UtcNow);
    }

    public T? DeserializePayload<T>()
    {
        if (string.IsNullOrWhiteSpace(PayloadJson))
        {
            return default;
        }

        return JsonSerializer.Deserialize<T>(PayloadJson, SerializerOptions);
    }
}
