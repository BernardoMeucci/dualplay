using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using DualPlay.Core.Contracts;

namespace DualPlay.Core.Ipc;

/// <summary>
/// Framing binário length-prefixed (4 bytes little-endian + UTF-8 JSON) sobre streams Named Pipe.
/// </summary>
public static class PipeMessageFraming
{
    public static async Task WriteEnvelopeAsync(Stream stream, IpcEnvelope envelope, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(envelope);

        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(envelope, IpcEnvelope.SerializerOptions);
        if (jsonBytes.Length > IpcConstants.MaxMessageSizeBytes)
        {
            throw new InvalidOperationException(
                $"Mensagem IPC excede o limite de {IpcConstants.MaxMessageSizeBytes} bytes ({jsonBytes.Length} bytes).");
        }

        var lengthPrefix = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lengthPrefix, jsonBytes.Length);

        await stream.WriteAsync(lengthPrefix, ct).ConfigureAwait(false);
        await stream.WriteAsync(jsonBytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public static async Task<IpcEnvelope?> ReadEnvelopeAsync(Stream stream, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var lengthPrefix = new byte[4];
        var headerRead = await ReadExactOrEofAsync(stream, lengthPrefix, ct).ConfigureAwait(false);
        if (headerRead == 0)
        {
            return null;
        }

        if (headerRead < 4)
        {
            throw new EndOfStreamException("Stream encerrada no meio do cabeçalho de tamanho IPC.");
        }

        var payloadLength = BinaryPrimitives.ReadInt32LittleEndian(lengthPrefix);
        if (payloadLength <= 0 || payloadLength > IpcConstants.MaxMessageSizeBytes)
        {
            throw new InvalidDataException($"Tamanho de frame IPC inválido: {payloadLength} bytes.");
        }

        var payloadBytes = new byte[payloadLength];
        var bodyRead = await ReadExactOrEofAsync(stream, payloadBytes, ct).ConfigureAwait(false);
        if (bodyRead < payloadLength)
        {
            throw new EndOfStreamException("Stream encerrada antes do término do payload IPC.");
        }

        var json = Encoding.UTF8.GetString(payloadBytes);
        return JsonSerializer.Deserialize<IpcEnvelope>(json, IpcEnvelope.SerializerOptions)
            ?? throw new InvalidDataException("Envelope IPC desserializado como nulo.");
    }

    private static async Task<int> ReadExactOrEofAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var totalRead = 0;
        while (totalRead < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(totalRead, buffer.Length - totalRead), ct).ConfigureAwait(false);
            if (read == 0)
            {
                return totalRead;
            }

            totalRead += read;
        }

        return totalRead;
    }
}
