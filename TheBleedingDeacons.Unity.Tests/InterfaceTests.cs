using System.Reflection;
using TheBleedingDeacons.Unity.Client;
using Xunit;

namespace TheBleedingDeacons.Unity.Tests;

/// <summary>
/// The small interfaces the client is used through.
/// </summary>
public sealed class InterfaceTests
{
	/// <summary>
	/// A call takes its defaults from the type it is made through, so one that
	/// differed would ask the site for something else and still compile.
	/// </summary>
	[Theory]
	[InlineData(typeof(IUnityReader))]
	[InlineData(typeof(IMemberWriter))]
	[InlineData(typeof(IAttendanceWriter))]
	public void Defaults_Are_The_Clients_Own(Type contract)
	{
		var map = typeof(UnityRestSharp).GetInterfaceMap(contract);

		Assert.NotEmpty(map.InterfaceMethods);
		for (var i = 0; i < map.InterfaceMethods.Length; i++)
		{
			Assert.Equal(Parameters(map.TargetMethods[i]), Parameters(map.InterfaceMethods[i]));
		}
	}

	private static List<(string? Name, bool HasDefault, object? Default)> Parameters(MethodInfo method)
	{
		return method.GetParameters().Select(p => (p.Name, p.HasDefaultValue, p.DefaultValue)).ToList();
	}
}
