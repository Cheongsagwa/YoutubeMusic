namespace OneMusic.Core;

internal interface IBufferedAudio
{
    double BufferedFraction { get; }
}

// 검증한 조각만 공개한다. 각 재생기의 읽기 위치는 별도로 관리한다.
internal sealed class ProgressiveBuffer(AudioFile bytes, int[] offsets)
{
    private readonly TaskCompletionSource<bool>[] _ready = Enumerable.Range(0, offsets.Length - 1)
        .Select(_ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
    private readonly bool[] _started = new bool[offsets.Length - 1];
    private int _next = 1, _wanted = offsets.Length - 2;
    private long Length => bytes.Length;

    // 아직 요청하지 않은 곳으로 이동하면 다음 빈 연결을 거기에 먼저 쓴다.
    public int TakeNext()
    {
        lock (_started)
        {
            if (_wanted > 0 && !_started[_wanted])
            {
                _started[_wanted] = true;
                return _wanted;
            }
            while (_started[_next]) _next++;
            _started[_next] = true;
            return _next++;
        }
    }

    private int _contiguous;
    public void Publish(int index)
    {
        _ready[index].TrySetResult(true);
        lock (_started)
        {
            int n = _contiguous;
            while (n < _ready.Length && _ready[n].Task.IsCompletedSuccessfully && _ready[n].Task.Result) n++;
            Volatile.Write(ref _contiguous, n);
        }
    }
    private double Buffered => offsets[Volatile.Read(ref _contiguous)] / (double)Length;
    public void Fail()
    {
        foreach (var part in _ready) part.TrySetResult(false);
    }
    public Stream Open() => new Reader(this);

    private async ValueTask<int> ReadAt(long position, Memory<byte> destination, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (position >= bytes.Length || destination.IsEmpty) return 0;
        var start = (int)position;
        int index = Array.BinarySearch(offsets, start);
        if (index < 0) index = ~index - 1;
        var available = _ready[index].Task;
        if (!available.IsCompleted)
            lock (_started) _wanted = index;
        if (!await available.WaitAsync(ct).ConfigureAwait(false))
            throw new IOException("오디오 수신 중단");
        int size = Math.Min(destination.Length, offsets[index + 1] - start);
        if (bytes.Memory == null)
        {
            int read = await RandomAccess.ReadAsync(bytes.Handle!, destination[..size], start, ct).ConfigureAwait(false);
            return read > 0 ? read : throw new EndOfStreamException();
        }
        bytes.Memory.AsMemory(start, size).CopyTo(destination);
        return size;
    }

    private sealed class Reader(ProgressiveBuffer owner) : Stream, IBufferedAudio
    {
        public double BufferedFraction => owner.Buffered;
        private readonly SemaphoreSlim _reads = new(1, 1);
        private long _position;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => owner.Length;
        public override long Position
        {
            get => _position;
            set => _position = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }
        public override long Seek(long offset, SeekOrigin origin) => Position = checked(offset + (origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => Position,
            SeekOrigin.End => Length,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        }));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            // 한 스트림에 읽기가 겹쳐도 같은 위치에서 두 번 시작하지 않는다.
            await _reads.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                var start = Position;
                var since = Environment.TickCount64;
                var filled = 0;
                while (filled < buffer.Length && start + filled < Length)
                {
                    int n = await owner.ReadAt(start + filled, buffer[filled..], ct).ConfigureAwait(false);
                    if (n <= 0) throw new EndOfStreamException();
                    filled += n;
                }
                Interlocked.CompareExchange(ref _position, start + filled, start);
                var elapsed = Environment.TickCount64 - since;
                if (elapsed >= 150)
                    Log.Warn($"오디오 읽기 대기 {elapsed} ms / 위치 {start} / {filled} B");
                return filled;
            }
            finally { _reads.Release(); }
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
