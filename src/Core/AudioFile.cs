using Microsoft.Win32.SafeHandles;
namespace OneMusic.Core;

// Readers keep the shared handle alive across LRU eviction and file replacement.
internal sealed class AudioFile
{
    public const int Threshold = 8 << 20;
    public int Length { get; }
    public byte[]? Memory { get; }
    public SafeFileHandle? Handle { get; }

    public AudioFile(byte[] bytes) { Length = bytes.Length; Memory = bytes; }
    public AudioFile(int size)
    {
        Length = size;
        if (size <= Threshold) Memory = GC.AllocateUninitializedArray<byte>(size);
        else Handle = Temp();
    }
    private static SafeFileHandle Temp() => File.OpenHandle(IOPath.Combine(IOPath.GetTempPath(), IOPath.GetRandomFileName()),
        FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, FileOptions.Asynchronous | FileOptions.RandomAccess | FileOptions.DeleteOnClose);
    private AudioFile(SafeFileHandle handle, int length) { Handle = handle; Length = length; }
    public static async Task<AudioFile> ReceiveUnknown(Stream input, CancellationToken ct)
    {
        var handle = Temp();
        try
        {
            var buffer = new byte[65536];
            int length = 0;
            int count;
            while ((count = await input.ReadAsync(buffer, ct)) > 0)
            {
                if (length > Array.MaxLength - count) throw new InvalidDataException("오디오 크기 초과");
                await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, count), length, ct);
                length += count;
            }
            if (length == 0) throw new InvalidDataException("빈 오디오 응답");
            return new(handle, length);
        }
        catch { handle.Dispose(); throw; }
    }

    public static async Task<AudioFile> Open(string path)
    {
        var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.Asynchronous);
        bool retained = false;
        try
        {
            int length = checked((int)RandomAccess.GetLength(h));
            if (length > Threshold) { retained = true; return new(h, length); }
            return new(await new AudioFile(h, length).Bytes());
        }
        finally { if (!retained) h.Dispose(); }
    }
    public Stream Stream()
    {
        if (Memory != null) return new MemoryStream(Memory, false);
        var buffer = new ProgressiveBuffer(this, [0, Length]);
        buffer.Publish(0);
        return buffer.Open();
    }
    public async Task<byte[]> Bytes()
    {
        if (Memory != null) return Memory;
        var data = new byte[Length];
        using var stream = Stream();
        await stream.ReadExactlyAsync(data).ConfigureAwait(false);
        return data;
    }
    public async Task Fill(Stream input, int offset, int size, CancellationToken ct)
    {
        if (Memory != null) { await input.ReadExactlyAsync(Memory.AsMemory(offset,size), ct); return; }
        var scratch = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            while (size > 0)
            {
                var block = scratch.AsMemory(0, Math.Min(size, 65536));
                await input.ReadExactlyAsync(block, ct);
                await RandomAccess.WriteAsync(Handle!, block, offset, ct);
                offset += block.Length;
                size -= block.Length;
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(scratch); }
    }

    public int Fix()
    {
        if (Memory != null) return Mp4Fix.NeutralizeEditLists(Memory);
        using var stream = Stream();
        var header = new byte[16];
        int edits = 0;
        void Scan(long end, int depth)
        {
            while (stream.Position <= end - 8)
            {
                var start = stream.Position;
                stream.ReadExactly(header,0,8);
                long size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(header);
                if (size == 1 && start <= end - 16)
                {
                    stream.ReadExactly(header,8,8);
                    size = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(8));
                }
                else if (size == 0) size = end - start;
                if (size < stream.Position - start || size > end - start) return;
                string type = System.Text.Encoding.ASCII.GetString(header,4,4);
                if (type == "edts") { RandomAccess.Write(Handle!, "free"u8, start+4); edits++; }
                else if (depth < 4 && type is "moov" or "trak") Scan(start+size, depth+1);
                if (depth == 0 && type == "moov") return;
                stream.Position = start+size;
            }
        }
        Scan(Length,0);
        return edits;
    }
}
