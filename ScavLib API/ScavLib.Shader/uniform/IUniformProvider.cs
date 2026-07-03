namespace ScavLib.shader.uniform
{
    /// <summary>
    /// Optional contract for a reusable bundle of uniform values a modder wants to
    /// register in one call instead of binding fields individually.
    /// </summary>
    /// <remarks>
    /// The library never ships an implementation that touches game types; a consumer
    /// mod implements this to expose, say, its own status effects. It is purely a
    /// convenience over the per-binding delegates on <see cref="core.ScreenPassBuilder"/>.
    /// </remarks>
    public interface IUniformProvider
    {
        /// <summary>
        /// Contributes bindings to a pass under construction. Called once at
        /// registration time; the delegates captured here run every frame.
        /// </summary>
        /// <param name="builder">The pass builder to add bindings to.</param>
        void Contribute(core.ScreenPassBuilder builder);
    }
}