namespace SailwindVirtualCrew
{
    public static class ShipRoleExtensions
    {
        /// <summary>The built-in role's display name, from the role registry (step 7).</summary>
        public static string DisplayName(this ShipRole role) => BuiltInRoles.Current.Get(role.ToString()).DisplayName;
    }
}
