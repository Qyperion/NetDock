namespace NetDock.Images;

/// <summary>When <see cref="DockerEngine.CreateContainerAsync"/> and <see cref="DockerEngine.GetOrCreateContainerAsync"/> pull the
/// image.</summary>
public enum PullPolicy
{
    /// <summary>Only when the engine does not have it. An id that begins with <c>sha256:</c> is never pulled, because no registry
    /// finds an image by it.</summary>
    Missing,

    /// <summary>At every call, so a moved tag brings its newest image.</summary>
    Always,

    /// <summary>Never: an image that the engine does not have is an error.</summary>
    Never,
}
