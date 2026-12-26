using NetDock.Cli;

namespace NetDock.Tests.Cli;

public sealed class SecretMaskTests
{
    [Fact]
    public void Apply_ValueInsideALine_HidesOnlyTheValue()
    {
        // Act
        var text = new SecretMask(["t0ken"]).Apply("#5 RUN curl https://me:t0ken@feed/t0ken.json");

        // Assert
        Assert.Equal("#5 RUN curl https://me:***@feed/***.json", text);
    }

    [Theory]
    [InlineData("pass", "password1")]
    [InlineData("password1", "pass")]
    public void Apply_OneValueContainsAnother_LeavesNoRestOfTheLongerOne(string first, string second)
    {
        // Act
        var text = new SecretMask([first, second]).Apply("password1, then pass");

        // Assert
        Assert.Equal("***, then ***", text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("\r\n\n")]
    public void Apply_BlankValue_ChangesNothing(string value)
    {
        // Act
        var text = new SecretMask([value]).Apply("#5 RUN  echo\r\n");

        // Assert
        Assert.Equal("#5 RUN  echo\r\n", text);
    }

    [Fact]
    public void Apply_ValueOfSeveralLines_HidesEachLine()
    {
        // Act
        var text = new SecretMask(["-----BEGIN KEY-----\r\nMIIEvQ\nIBADAN\n"]).Apply("#6 0.2 MIIEvQ\n#6 0.2 IBADAN\n#6 0.3 -----BEGIN KEY-----");

        // Assert
        Assert.Equal("#6 0.2 ***\n#6 0.2 ***\n#6 0.3 ***", text);
    }

    [Fact]
    public void Apply_ValueThatDockerPutInQuotes_IsHidden()
    {
        // Act
        var text = new SecretMask(["a\"b\\c\td"]).Apply(
            """
            #4 [1/1] COPY a"b\c	d /
            #4 ERROR: "/a\"b\\c\td": not found
            """);

        // Assert
        Assert.Equal(
            """
            #4 [1/1] COPY *** /
            #4 ERROR: "/***": not found
            """,
            text);
    }
}
