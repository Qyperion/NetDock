using NetDock.Logs;
using NetDock.Tests.Fakes;

using System.Text;

namespace NetDock.Tests.Logs;

public sealed class LogLineReaderTests
{
    [Fact]
    public async Task ReadLinesAsync_LineInThreeFrames_IsOneLine()
    {
        // Act
        var lines = await ReadAsync(Frame.Output("Ready "), Frame.Output("to accept "), Frame.Output("connections\n"));

        // Assert
        Assert.Equal([new LogLine(LogSource.Output, "Ready to accept connections")], lines);
    }

    [Fact]
    public async Task ReadLinesAsync_SourcesTakeTurnsInsideTheirLines_KeepThemApart()
    {
        // Act
        var lines = await ReadAsync(Frame.Output("Star"), Frame.Error("no "), Frame.Output("ted\nRea"), Frame.Error("license\n"), Frame.Output("dy\n"));

        // Assert
        Assert.Equal(
            [new LogLine(LogSource.Output, "Started"), new LogLine(LogSource.Error, "no license"), new LogLine(LogSource.Output, "Ready")], lines);
    }

    [Fact]
    public async Task ReadLinesAsync_CharacterCutByAFrame_IsWhole()
    {
        // Arrange
        const string text = "Привіт, € і 🚀";
        var bytes = Encoding.UTF8.GetBytes(text + "\n");

        for (var cut = 1; cut < bytes.Length; cut++)
        {
            // Act
            var lines = await ReadAsync(Frame.Of(1, bytes[..cut]), Frame.Error("between\n"), Frame.Of(1, bytes[cut..]));

            // Assert
            Assert.Equal([new LogLine(LogSource.Error, "between"), new LogLine(LogSource.Output, text)], lines);
        }
    }

    [Fact]
    public async Task ReadLinesAsync_EmptyFrame_DoesNotEndTheLog()
    {
        // Act
        var lines = await ReadAsync(Frame.Output(""), Frame.Output("one "), Frame.Output(""), Frame.Error(""), Frame.Output("line\n"));

        // Assert
        Assert.Equal([new LogLine(LogSource.Output, "one line")], lines);
    }

    [Fact]
    public async Task ReadLinesAsync_LineLongerThanAFrameOfTheEngine_IsOneLine()
    {
        // Arrange
        var text = string.Concat(Enumerable.Range(0, 10_000).Select(i => $"{i} "));
        var frames = Encoding.UTF8.GetBytes(text + "\n").Chunk(16 * 1024).Select(p => Frame.Of(1, p)).ToArray();

        // Act
        var lines = await ReadAsync(frames);

        // Assert
        Assert.Equal(3, frames.Length);
        Assert.Equal([new LogLine(LogSource.Output, text)], lines);
    }

    [Theory]
    [InlineData("a\nb\n", "a|b")]
    [InlineData("a\r\nb\r\n", "a|b")]
    [InlineData("a\n\n\nb\n", "a|||b")]
    [InlineData("10%\r20%\n", "10%\r20%")]
    [InlineData("a\nno line break at the end", "a|no line break at the end")]
    public async Task ReadLinesAsync_LineBreaks_EndLines(string log, string expected)
    {
        // Act
        var multiplexed = await ReadAsync(Frame.Output(log));
        var raw = await ReadAsync(isMultiplexed: false, Encoding.UTF8.GetBytes(log));

        // Assert
        Assert.Equal(expected, string.Join('|', multiplexed.Select(l => l.Text)));
        Assert.Equal(multiplexed, raw);
    }

    [Fact]
    public async Task ReadLinesAsync_UnfinishedLinesOfBothSources_AreReturnedAtTheEnd()
    {
        // Act
        var lines = await ReadAsync(Frame.Output("out"), Frame.Error("err"));

        // Assert
        Assert.Equal([new LogLine(LogSource.Output, "out"), new LogLine(LogSource.Error, "err")], lines);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(8)]
    [InlineData(1000)]
    public async Task ReadLinesAsync_BytesArriveInPiecesOfAnySize_GiveTheSameLines(int size)
    {
        // Arrange
        byte[] body =
        [
            .. Frame.Output("перший\r"),
            .. Frame.Error("помилка\n"),
            .. Frame.Output("\nдругий\r\nтре"),
            .. Frame.Output(""),
            .. Frame.Output("тій\n"),
        ];

        // Act
        var lines = await ReadAsync([.. body.Chunk(size)]);

        // Assert
        Assert.Equal(
            [
                new LogLine(LogSource.Error, "помилка"),
                new LogLine(LogSource.Output, "перший"),
                new LogLine(LogSource.Output, "другий"),
                new LogLine(LogSource.Output, "третій"),
            ],
            lines);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(10)]
    public async Task ReadLinesAsync_BodyEndsInsideAFrame_Throws(int length)
    {
        // Arrange
        var lines = new List<LogLine>();

        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => ReadIntoAsync(lines, isMultiplexed: true, Frame.Output("whole\n"), Frame.Output("cut\n")[..length]));

        // Assert
        Assert.Equal("Docker failed to read the log: The output ended in the middle of a frame.", exception.Message);
        Assert.Equal([new LogLine(LogSource.Output, "whole")], lines);
    }

    [Fact]
    public async Task ReadLinesAsync_EngineCannotReadTheLog_ThrowsItsReason()
    {
        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(
            () => ReadAsync(Frame.Output("first\n"), Frame.Of(3, "Error grabbing logs: invalid character\n"u8.ToArray())));

        // Assert
        Assert.Equal("Docker failed to read the log: Error grabbing logs: invalid character", exception.Message);
    }

    [Fact]
    public async Task ReadLinesAsync_FrameOfStandardInput_CountsAsOutput()
    {
        // Act
        var lines = await ReadAsync(Frame.Of(0, "typed "u8.ToArray()), Frame.Output("and answered\n"));

        // Assert
        Assert.Equal([new LogLine(LogSource.Output, "typed and answered")], lines);
    }

    [Fact]
    public async Task ReadLinesAsync_FrameOfAnUnknownStream_Throws()
    {
        // Act
        var exception = await Assert.ThrowsAsync<DockerException>(() => ReadAsync(Encoding.UTF8.GetBytes("Ready to accept connections\n")));

        // Assert
        Assert.Equal("Docker failed to read the log: The output has a frame of the unknown stream 82.", exception.Message);
    }

    [Fact]
    public async Task ReadLinesAsync_RawBytesThatLookLikeAFrame_StayAsTheyAre()
    {
        // Act
        var lines = await ReadAsync(isMultiplexed: false, Frame.Error("text\n"));

        // Assert
        Assert.Equal([new LogLine(LogSource.Output, "\u0002\0\0\0\0\0\0\u0005text")], lines);
    }

    private static Task<List<LogLine>> ReadAsync(params byte[][] pieces) => ReadAsync(isMultiplexed: true, pieces);

    private static async Task<List<LogLine>> ReadAsync(bool isMultiplexed, params byte[][] pieces)
    {
        var lines = new List<LogLine>();
        await ReadIntoAsync(lines, isMultiplexed, pieces);
        return lines;
    }

    private static async Task ReadIntoAsync(List<LogLine> lines, bool isMultiplexed, params byte[][] pieces)
    {
        await foreach (var line in new OutputReader(new PieceStream(pieces), isMultiplexed, "read the log").ReadLinesAsync(CancellationToken.None))
            lines.Add(line);
    }
}
