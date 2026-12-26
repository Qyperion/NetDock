using System.ComponentModel;

namespace NetDock.Tests.PublicApi;

public sealed class PublicApiSnapshotTests
{
    [Fact]
    public void RenderType_ClassWithEveryKindOfMember_HasTheDetailsThatAffectCompatibility()
    {
        // Act
        var text = PublicApiSnapshot.RenderType(typeof(SnapshotFixture));

        // Assert
        Assert.Equal(
            """
            public abstract class NetDock.Tests.PublicApi.SnapshotFixture : Component, IAsyncDisposable
              ValueTask DisposeAsync()
              [Obsolete("Use Title.")] string? Caption { get; init; }
              abstract ValueTask<int[]?> RunAsync(string? name, params int[] values)
              const int Limit = 3
              event EventHandler<Mode>? ModeChanged
              protected ctor(int seed = 2, Mode mode = Mode.B)
              protected virtual void OnMode(in Mode mode, out string? text, ref int counter)
              required int Seed { get; set; }
              static readonly IReadOnlyDictionary<string, object?> Empty
              string Title { get; set; }
              string? Name { get; protected set; }
            """,
            text);
    }

    [Fact]
    public void RenderType_Enum_HasTheTypeAndTheValuesOfItsNumbers()
    {
        // Act
        var text = PublicApiSnapshot.RenderType(typeof(Mode));

        // Assert
        Assert.Equal(
            """
            public enum NetDock.Tests.PublicApi.Mode : byte
              A = 0
              B = 2
            """,
            text);
    }

    [Fact]
    public void RenderType_Record_IsNoOrdinaryClass()
    {
        // Act
        var text = PublicApiSnapshot.RenderType(typeof(SnapshotRecord));

        // Assert: without what the compiler adds to every record.
        string[] added = ["Equals", "GetHashCode", "ToString", "op_", "Deconstruct"];
        Assert.Equal(
            [
                "public sealed record class NetDock.Tests.PublicApi.SnapshotRecord : IEquatable<SnapshotRecord>",
                "  ctor(string? Value)",
                "  string? Value { get; init; }",
            ],
            text.Split('\n').Where(l => !added.Any(l.Contains)));
    }

    [Fact]
    public void RenderType_ReadOnlyStruct_HasItsModifierAndItsConstraint()
    {
        // Act
        var text = PublicApiSnapshot.RenderType(typeof(SnapshotValue<>));

        // Assert
        Assert.Equal(
            """
            public readonly struct NetDock.Tests.PublicApi.SnapshotValue<T> where T : class
              T? Value { get; }
            """,
            text);
    }

    [Fact]
    public void RenderType_Delegate_IsItsSignature()
    {
        // Act
        var text = PublicApiSnapshot.RenderType(typeof(SnapshotHandler));

        // Assert
        Assert.Equal("public delegate ValueTask NetDock.Tests.PublicApi.SnapshotHandler(string? value)", text);
    }

    [Fact]
    public void RenderType_GenericClass_TellsWhichValuesCanBeNull()
    {
        // Act
        var text = PublicApiSnapshot.RenderType(typeof(SnapshotGeneric<>));

        // Assert
        Assert.Equal(
            """
            public sealed class NetDock.Tests.PublicApi.SnapshotGeneric<T>
              IReadOnlyList<T> Items { get; }
              IReadOnlyList<T?> MaybeItems { get; }
              T Plain { get; }
              T? Maybe { get; }
              U Map<U>(Func<T, U> map, U? fallback) where U : notnull
              bool TryGet(out T value)
              ctor()
              static SnapshotGeneric<T> One(T value)
            """,
            text);
    }

    [Fact]
    public void RenderType_StaticClass_MarksItsExtensionMethods()
    {
        // Act
        var text = PublicApiSnapshot.RenderType(typeof(SnapshotExtensions));

        // Assert
        Assert.Equal(
            """
            public static class NetDock.Tests.PublicApi.SnapshotExtensions
              static bool TryRead(this IReadOnlyList<int?> values, out int? first)
            """,
            text);
    }
}

public enum Mode : byte { A = 0, B = 2 }

public sealed record SnapshotRecord(string? Value);

public readonly struct SnapshotValue<T> where T : class
{
    public T? Value { get; }
}

public delegate ValueTask SnapshotHandler(string? value);

public sealed class SnapshotGeneric<T>
{
    public T Plain { get; } = default!;
    public T? Maybe { get; }
    public IReadOnlyList<T> Items { get; } = [];
    public IReadOnlyList<T?> MaybeItems { get; } = [];

    public static SnapshotGeneric<T> One(T value) => new();

    public bool TryGet(out T value)
    {
        value = Plain;
        return true;
    }

    public U Map<U>(Func<T, U> map, U? fallback) where U : notnull => map(Plain);
}

public static class SnapshotExtensions
{
    public static bool TryRead(this IReadOnlyList<int?> values, out int? first)
    {
        first = values.Count > 0 ? values[0] : null;
        return first is not null;
    }
}

public abstract class SnapshotFixture : Component, IAsyncDisposable
{
    public const int Limit = 3;
    public static readonly IReadOnlyDictionary<string, object?> Empty = new Dictionary<string, object?>();

    protected SnapshotFixture(int seed = 2, Mode mode = Mode.B) { }

    public string Title { get; set; } = "";
    [Obsolete("Use Title.")] public string? Caption { get; init; }
    public required int Seed { get; set; }
    public string? Name { get; protected set; }
    internal int Hidden { get; set; }
    [EditorBrowsable(EditorBrowsableState.Never)] private protected int PrivateProtected { get; set; }

    public event EventHandler<Mode>? ModeChanged;

    public abstract ValueTask<int[]?> RunAsync(string? name, params int[] values);

    protected virtual void OnMode(in Mode mode, out string? text, ref int counter)
    {
        text = null;
        ModeChanged?.Invoke(this, mode);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
