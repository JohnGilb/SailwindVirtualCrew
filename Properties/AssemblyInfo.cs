using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// General Information about an assembly is controlled through the following
// set of attributes. Change these attribute values to modify the information
// associated with an assembly.
[assembly: AssemblyTitle("SailwindVirtualCrew")]
[assembly: AssemblyDescription("")]
[assembly: AssemblyConfiguration("")]
[assembly: AssemblyCompany("")]
[assembly: AssemblyProduct("SailwindVirtualCrew")]
[assembly: AssemblyCopyright("Copyright ©  2024")]
[assembly: AssemblyTrademark("")]
[assembly: AssemblyCulture("")]

// Setting ComVisible to false makes the types in this assembly not visible
// to COM components.  If you need to access a type in this assembly from
// COM, set the ComVisible attribute to true on that type.
[assembly: ComVisible(false)]

// The following GUID is for the ID of the typelib if this project is exposed to COM
[assembly: Guid("69e5372a-5fb1-419a-a499-6522c0400b82")]

// Version information for an assembly consists of the following four values:
//
//      Major Version
//      Minor Version
//      Build Number
//      Revision
//
// You can specify all the values or you can default the Build and Revision Numbers
// by using the '*' as shown below:
// [assembly: AssemblyVersion("1.0.*")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

// The crew model moved to SailwindVirtualCrew.Core (architecture step 6); saves written before step 8 name these
// types in this assembly, so their names resolve through these forwarders.
[assembly: TypeForwardedTo(typeof(SailwindVirtualCrew.ShipRole))]
[assembly: TypeForwardedTo(typeof(SailwindVirtualCrew.CrewShift))]
[assembly: TypeForwardedTo(typeof(SailwindVirtualCrew.StandingOrderWindState))]
[assembly: TypeForwardedTo(typeof(SailwindVirtualCrew.StandingOrderSailSaveData))]
[assembly: TypeForwardedTo(typeof(SailwindVirtualCrew.StandingOrderConditionSaveData))]
[assembly: TypeForwardedTo(typeof(SailwindVirtualCrew.NavigatorMapCoordinateAverageSaveData))]
[assembly: TypeForwardedTo(typeof(SailwindVirtualCrew.NavigatorShipLogEntrySaveData))]
[assembly: TypeForwardedTo(typeof(SailwindVirtualCrew.NavigatorIslandMapEntrySaveData))]
[assembly: TypeForwardedTo(typeof(SailwindVirtualCrew.NavigatorFixSaveData))]

// Lets the no-game unit tests (Tests/) reach internal logic. No effect on players.
[assembly: InternalsVisibleTo("SailwindVirtualCrew.Tests")]
