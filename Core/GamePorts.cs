namespace SailwindVirtualCrew
{
    /// <summary>
    /// Which of the game's ports are real. The game ships a leftover "Test Port" (port 7, on Neverdin) with a
    /// visible trader standing in the open and no mission office; crew neither wait nor trade there.
    /// </summary>
    internal static class GamePorts
    {
        internal const string TestPortName = "Test Port";

        internal static bool IsTestPortName(string portName) => portName == TestPortName;

        internal static bool IsTestPort(Port port) => port && IsTestPortName(port.GetPortName());

        /// <summary>A live port with a trader the crew may use: not the test port.</summary>
        internal static bool IsReal(Port port) => port && !IsTestPort(port);
    }
}
