using NUnit.Framework;
using SailwindVirtualCrew.Core;

namespace SailwindVirtualCrew.Tests
{
    /// <summary>
    /// Crewmen ask the running mod for their role (step 6: <see cref="Crewman.Rules"/>). Outside the game the
    /// tests answer with the built-in roles and no panic or first officer effects.
    /// </summary>
    [SetUpFixture]
    public class TestSetup
    {
        private sealed class BuiltInRulesOnly : ICrewmanRules
        {
            public RoleDefinition Role(string roleId) => BuiltInRoles.Current.Get(roleId);
            public bool IsPanicBoosted(Crewman crewman) => false;
            public int StatModifier(Crewman crewman) => 0;
            public int PayPenalty(Crewman crewman) => 0;
        }

        [OneTimeSetUp]
        public void UseBuiltInRoles() => Crewman.Rules = new BuiltInRulesOnly();

        [OneTimeTearDown]
        public void Clear() => Crewman.Rules = null;
    }
}
