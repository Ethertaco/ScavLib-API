namespace ScavLib.bootstrap
{
    /// <summary>Entry point for an optional ScavLib feature module.</summary>
    /// <remarks>
    /// Implement this contract on a public class with a public parameterless constructor.
    /// The host creates an instance once during startup.
    /// </remarks>
    public interface IScavLibModule
    {
        /// <summary>Short stable name; used as the diagnostics key and in logs.</summary>
        string Name { get; }

        /// <summary>Init order, ascending. Core infrastructure is 0; feature modules sit above it.</summary>
        int Order { get; }

        /// <summary>Initializes the module after the core patch and command setup.</summary>
        /// <remarks>
        /// A module may defer scene-dependent work and report its outcome through
        /// <see cref="ScavLibModuleContext.ReportStatus"/>.
        /// </remarks>
        void Init(ScavLibModuleContext ctx);
    }
}