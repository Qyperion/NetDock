using NetDock.Compose;
using NetDock.Containers;
using NetDock.Images;

using System.Text.Json.Nodes;

namespace NetDock.Tests;

/// <summary>Copies made with <c>with</c>. Their constructors are written by hand, and a new property is easily forgotten there.</summary>
public sealed class OptionsCopyTests
{
    // For every type of a property a value that is not its default.
    private static readonly Dictionary<Type, object> Values = new()
    {
        [typeof(string)] = "given",
        [typeof(bool)] = true,
        [typeof(PullPolicy)] = PullPolicy.Never,
        [typeof(IDictionary<string, string>)] = new Dictionary<string, string> { ["key"] = "given" },
        [typeof(IReadOnlyList<string>)] = new[] { "given" },
        [typeof(IReadOnlyList<PortBinding>)] = new[] { new PortBinding(80) },
        [typeof(IReadOnlyList<BindMount>)] = new[] { new BindMount("/srv", "/srv") },
        [typeof(IReadOnlyList<VolumeMount>)] = new[] { new VolumeMount("orders", "/data") },
        [typeof(IReadOnlyList<Ulimit>)] = new[] { new Ulimit("nofile", 1024, 1024) },
        [typeof(Action<JsonObject>)] = (Action<JsonObject>)(_ => { }),
    };

    public static TheoryData<Type, string> Properties =>
    [
        .. new[] { typeof(ContainerOptions), typeof(ContainerFilter), typeof(ExecuteOptions), typeof(ImageBuildOptions), typeof(ComposeOptions) }
            .SelectMany(t => t.GetProperties(), (t, p) => new TheoryDataRow<Type, string>(t, p.Name)),
    ];

    [Theory]
    [MemberData(nameof(Properties))]
    public void With_EveryProperty_IsInTheCopyAndNoDictionaryIsShared(Type type, string name)
    {
        // Arrange
        var property = type.GetProperty(name)!;
        var given = Values[property.PropertyType];
        var original = Activator.CreateInstance(type);
        property.SetValue(original, given);

        // Act: what the compiler makes of "original with { }".
        var copy = type.GetMethod("<Clone>$")!.Invoke(original, null);

        // Assert
        var copied = property.GetValue(copy);
        Assert.Equal(given, copied);
        if (given is IDictionary<string, string>)
            Assert.NotSame(given, copied);
    }
}
