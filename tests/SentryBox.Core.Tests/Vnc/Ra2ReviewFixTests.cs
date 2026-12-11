using System.Diagnostics;
using System.Security.Cryptography;
using SentryBox.Core.Vnc;

namespace SentryBox.Core.Tests.Vnc;

/// <summary>Canal cuyo write se suspende un tiempo variable antes de llegar al «cable».</summary>
internal sealed class SlowRfbStream : IRfbStream
{
    public MemoryRfbStream Mem { get; } = new();
    public Task<byte[]> Read(int n) => Mem.Read(n);
    public async Task Write(byte[] d)
    {
        await Task.Delay(TimeSpan.FromMicroseconds(Random.Shared.Next(0, 3001)));
        await Mem.Write(d);
    }
}

public sealed class Ra2ReviewFixTests
{
    /// <summary>#1: dos escritores a la vez no pueden intercalar mensajes ni invertir el orden de los nonces.</summary>
    [Fact]
    public async Task ConcurrentWritesStayWholeAndOrdered()
    {
        var io = new SlowRfbStream();
        byte[] a = [.. Enumerable.Repeat((byte)1, 16)], b = [.. Enumerable.Repeat((byte)2, 16)];
        var writer = new EaxRfbStream(io, b, a);
        byte[] big = [.. Enumerable.Repeat((byte)0xAA, 20_000)];
        var smalls = Enumerable.Range(0, 20).Select(i => Enumerable.Repeat((byte)i, 10).ToArray());
        var tasks = new List<Task> { Task.Run(() => writer.Write(big)) };
        tasks.AddRange(smalls.Select(s => Task.Run(() => writer.Write(s))));
        await Task.WhenAll(tasks);
        var reader = new EaxRfbStream(io.Mem, a, b);
        var all = await reader.Read(20_000 + 200);   // falla con «alterado» si los nonces llegan desordenados
        var start = Array.IndexOf(all, (byte)0xAA);
        Assert.True(all.AsSpan(start, 20_000).ToArray().All(x => x == 0xAA), "el mensaje grande llegó partido");
    }

    /// <summary>#2: la firma visible es la de RealVNC: 8 primeros bytes del SHA-1 de la clave, separados por «-».</summary>
    [Fact]
    public void DisplayFingerprintMatchesRealVncSignature()
    {
        using var pair = Ra2KeyPair.Generate(2048);
        var key = pair.PublicKey;
        var expected = string.Join("-", SHA1.HashData(key.Encoded)[..8].Select(x => x.ToString("x2")));
        Assert.Equal(expected, key.DisplayFingerprint);
    }

    /// <summary>#4: AES-EAX con un rendimiento usable (1 MB en menos de medio segundo, incluso sin optimizar).</summary>
    [Fact]
    public void EaxIsFastEnough()
    {
        byte[] key = [.. Enumerable.Repeat((byte)7, 32)];
        byte[] data = [.. Enumerable.Repeat((byte)3, 1 << 20)];
        var sw = Stopwatch.StartNew();
        var sealedData = Eax.Seal(key, new byte[16], [0, 1], data);
        Assert.Equal(data, Eax.Open(key, new byte[16], [0, 1], sealedData));
        Assert.True(sw.ElapsedMilliseconds < 500, $"{sw.ElapsedMilliseconds} ms");
    }
}
