using System.Buffers;
using System.Buffers.Text;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Super.Diagnostics.Activities.Tests;

public sealed class TransitionRingTests
{
    [Fact]
    public void CountLimitKeepsNewestTransitionsAndWritingASuffixDoesNotConsumeThem()
    {
        var ring = new TransitionRing(2, 256);
        Assert.Equal("[]", Render(ring));
        Assert.True(ring.Append("""{"id":1}"""u8));
        Assert.True(ring.Append("""{"id":2}"""u8));
        Assert.True(ring.Append("""{"id":3}"""u8));
        Assert.Equal(2, ring.Count);
        Assert.Equal(24, ring.BytesUsed);
        Assert.Equal(1, ring.Dropped);
        Assert.Equal("[]", Render(ring, int.MinValue));
        Assert.Equal("[]", Render(ring, 0));
        Assert.Equal("""[{"id":3}]""", Render(ring, 1));
        Assert.Equal("""[{"id":2},{"id":3}]""", Render(ring, 50));
        Assert.Equal(Render(ring, 2), Render(ring));
        Assert.Equal(1, ring.Dropped);
    }

    [Fact]
    public void ExactByteLimitIncludesHeadersAndCanRequireMultipleEvictions()
    {
        var ring = new TransitionRing(20, 20);
        for (int i = 0; i < 4; i++) Assert.True(ring.Append("1"u8));
        Assert.Equal(20, ring.BytesUsed);
        Assert.Equal(0, ring.Dropped);
        Assert.True(ring.Append("\"123456789\""u8));
        Assert.Equal(3, ring.Dropped);
        Assert.Equal(2, ring.Count);
        Assert.Equal(20, ring.BytesUsed);
        Assert.Equal("""[1,"123456789"]""", Render(ring));
    }

    [Fact]
    public void EmptyAndOversizedFramesLeaveHistoryIntact()
    {
        var ring = new TransitionRing(1, 8);
        Assert.True(ring.Append("null"u8));
        Assert.False(ring.Append([]));
        Assert.False(ring.Append("\"☕\""u8));
        Assert.Equal(1, ring.Count);
        Assert.Equal(8, ring.BytesUsed);
        Assert.Equal(2, ring.Dropped);
        Assert.Equal("[null]", Render(ring));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 0)]
    [InlineData(5, 4)]
    [InlineData(0, 100)]
    public void LimitsTooSmallForOneFrameDropWithoutReadingTheBuffer(int count, int bytes)
    {
        var ring = new TransitionRing(count, bytes);
        Assert.False(ring.Append("0"u8));
        Assert.Equal(0, ring.Count);
        Assert.Equal(0, ring.BytesUsed);
        Assert.Equal(1, ring.Dropped);
        Assert.Equal("[]", Render(ring));
    }

    [Fact]
    public void NegativeLimitsAreInvalid()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TransitionRing(-1, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TransitionRing(1, -1));
    }

    [Theory]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    public void WrappedLengthPrefixCanBeReadAndEvicted(int bytes)
    {
        var ring = new TransitionRing(10, bytes);
        Assert.True(ring.Append("0"u8));
        Assert.True(ring.Append("1"u8));
        // The next length starts at offset 10, leaving one to three bytes.
        Assert.True(ring.Append("2"u8));
        Assert.Equal("[1,2]", Render(ring));
        Assert.True(ring.Append("3"u8));
        Assert.Equal("[2,3]", Render(ring));
        Assert.True(ring.Append("4"u8));
        Assert.Equal("[3,4]", Render(ring));
        Assert.Equal(3, ring.Dropped);
    }

    [Fact]
    public void AUnicodeScalarCanStraddleTheEndOfTheBuffer()
    {
        var ring = new TransitionRing(5, 16);
        Assert.True(ring.Append("12345"u8));
        // Offset 9 + header + quote leaves exactly two bytes for a four-byte scalar.
        Assert.True(ring.Append("\"🌏\""u8));
        Assert.True(ring.Append("0"u8));
        Assert.Equal(15, ring.BytesUsed);
        Assert.Equal("""["🌏",0]""", Render(ring));
        Assert.Equal("[0]", Render(ring, 1));
        Assert.Equal(1, ring.Dropped);
    }

    [Fact]
    public void ClearWipesAllStorageIncludingEvictedDataAndAllowsReuse()
    {
        var ring = new TransitionRing(1, 32);
        var bytes = Storage(ring);
        Assert.True(ring.Append("\"discarded transition\""u8));
        Assert.True(ring.Append("false"u8));
        Assert.Equal(1, ring.Dropped);
        ring.Clear();
        Assert.Same(bytes, Storage(ring));
        Assert.All(bytes, value => Assert.Equal(0, value));
        Assert.Equal(0, ring.Dropped);
        Assert.Equal(0, ring.Count);
        Assert.Equal(0, ring.BytesUsed);
        Assert.Equal("[]", Render(ring));
        Assert.True(ring.Append("true"u8));
        Assert.Equal("[true]", Render(ring));
    }

    [Theory]
    [InlineData(1, 31)]
    [InlineData(5, 89)]
    [InlineData(20, 512)]
    public void RandomizedWritesMatchAQueueOfCompleteRecords(int count, int bytes)
    {
        var random = new Random(4567);
        var ring = new TransitionRing(count, bytes);
        var expected = new Queue<string>();
        int used = 0;
        long dropped = 0;
        for (int i = 0; i < 2000; i++)
        {
            string json = random.Next(12) switch
            {
                0 => "",
                1 => "true",
                2 => "\"🌏\"",
                _ => JsonSerializer.Serialize(new { i, text = new string('a', random.Next(bytes / 2)) })
            };
            var frame = Encoding.UTF8.GetBytes(json);
            int size = 4 + frame.Length;
            bool accepted = frame.Length != 0 && size <= bytes;
            if (accepted)
            {
                while (expected.Count == count || used + size > bytes)
                {
                    used -= 4 + Encoding.UTF8.GetByteCount(expected.Dequeue());
                    dropped++;
                }
                expected.Enqueue(json);
                used += size;
            }
            else dropped++;

            Assert.Equal(accepted, ring.Append(frame));
            Array.Clear(frame);
            Assert.Equal(used, ring.BytesUsed);
            Assert.Equal(expected.Count, ring.Count);
            Assert.Equal(dropped, ring.Dropped);
            int last = random.Next(count + 3);
            Assert.Equal("[" + string.Join(",", expected.TakeLast(last)) + "]", Render(ring, last));
        }
    }

    [Fact]
    public void HundredThousandAppendsRetainOnlyTheOriginalBuffer()
    {
        var ring = new TransitionRing(512, 4099);
        var bytes = Storage(ring);
        Assert.Equal(4099, bytes.Length);
        Span<byte> frame = stackalloc byte[6];
        for (int i = 100_000; i < 200_000; i++)
        {
            Assert.True(Utf8Formatter.TryFormat(i, frame, out _));
            Assert.True(ring.Append(frame));
        }
        Assert.Same(bytes, Storage(ring));
        Assert.Equal(409, ring.Count);
        Assert.Equal(4090, ring.BytesUsed);
        Assert.Equal(100_000 - 409, ring.Dropped);
        Assert.Equal("[199997,199998,199999]", Render(ring, 3));
    }

    // Check retained storage directly. Process-wide GC counters also include unrelated test work.
    private static byte[] Storage(TransitionRing ring)
    {
        var fields = typeof(TransitionRing).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        var buffer = Assert.Single(fields, field => !field.FieldType.IsValueType);
        return Assert.IsType<byte[]>(buffer.GetValue(ring));
    }

    private static string Render(TransitionRing ring, int last = int.MaxValue)
    {
        var output = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(output);
        if (last == int.MaxValue) ring.WriteTo(writer);
        else ring.WriteTo(writer, last);
        writer.Flush();
        return Encoding.UTF8.GetString(output.WrittenSpan);
    }
}
