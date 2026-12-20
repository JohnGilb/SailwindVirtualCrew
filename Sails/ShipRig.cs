using System.Collections.Generic;

namespace SailwindVirtualCrew
{
    /// <summary>
    /// One ship's sails and winches as <see cref="VesselScanner.Read"/> found them, in the order found. The flagship's go to
    /// the manager; a remote vessel's captain keeps its own (docs/Flotilla.md).
    /// </summary>
    internal sealed class ShipRig
    {
        internal readonly List<ICommonSailActions> Sails = new List<ICommonSailActions>();
        internal readonly List<GPButtonRopeWinch> AnchorWinches = new List<GPButtonRopeWinch>();
    }
}
