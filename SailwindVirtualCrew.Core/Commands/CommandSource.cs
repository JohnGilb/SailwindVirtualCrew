namespace SailwindVirtualCrew.Core
{
    [Api.PublicApi]
    public enum CommandSourceKind
    {
        /// <summary>The player, through a window, a hotkey or (later) an in-world item.</summary>
        Player,
        /// <summary>The first officer's standing orders.</summary>
        StandingOrders,
        /// <summary>The first officer's automatic trim.</summary>
        AutoTrim,
        /// <summary>A crewman acting on their own role (pilot, steward, quartermaster, maintenance).</summary>
        Crew,
        /// <summary>The mod itself (load, shift changes, cleanup).</summary>
        System,
        /// <summary>Another mod, named in <see cref="CommandSource.Detail"/>.</summary>
        Mod,
        /// <summary>The validation harness.</summary>
        Harness,
    }

    /// <summary>Who asked for a command. Recorded with every command in the trace.</summary>
    [Api.PublicApi]
    public struct CommandSource
    {
        public readonly CommandSourceKind Kind;
        /// <summary>Optional: the window, hotkey, role or mod id.</summary>
        public readonly string Detail;

        public CommandSource(CommandSourceKind kind, string detail = null)
        {
            Kind = kind;
            Detail = detail;
        }

        public static CommandSource Player(string via = null) => new CommandSource(CommandSourceKind.Player, via);
        public static CommandSource StandingOrders => new CommandSource(CommandSourceKind.StandingOrders);
        public static CommandSource AutoTrim => new CommandSource(CommandSourceKind.AutoTrim);
        public static CommandSource Crew(string role) => new CommandSource(CommandSourceKind.Crew, role);
        public static CommandSource System(string what = null) => new CommandSource(CommandSourceKind.System, what);
        public static CommandSource Mod(string modId) => new CommandSource(CommandSourceKind.Mod, modId);
        public static CommandSource Harness => new CommandSource(CommandSourceKind.Harness);

        public override string ToString() => Detail == null ? Kind.ToString() : Kind + ":" + Detail;
    }
}
