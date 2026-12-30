// Copyright (c) The Bleeding Deacons. Licensed under the MIT license.

using TheBleedingDeacons.Unity.Models;

namespace TheBleedingDeacons.Unity.Client;

/// <summary>
/// Records which groups and officers attended an intergroup meeting.
/// </summary>
/// <remarks>
/// Registering one that is registered already is answered with a 409 and the
/// code <c>already_registered</c>.
/// </remarks>
public interface IAttendanceWriter
{
	/// <inheritdoc cref="UnityRestSharp.RegisterGroupAsync"/>
	Task<ApiResponse<IntergroupMeetingGroupRegistration>> RegisterGroupAsync(
		int intergroupMeetingId,
		int groupId,
		int memberId,
		string gsrName,
		bool gsrProxy = false,
		string? gsrProxyName = null,
		CancellationToken cancellationToken = default);

	/// <inheritdoc cref="UnityRestSharp.UnregisterGroupAsync"/>
	Task<ApiResponse<IntergroupMeetingGroupRegistration>> UnregisterGroupAsync(
		int intergroupMeetingId,
		int groupId,
		CancellationToken cancellationToken = default);

	/// <inheritdoc cref="UnityRestSharp.RegisterOfficerAsync"/>
	Task<ApiResponse<IntergroupMeetingOfficerRegistration>> RegisterOfficerAsync(
		int intergroupMeetingId,
		int officerId,
		string positionName,
		string officerName,
		CancellationToken cancellationToken = default);

	/// <inheritdoc cref="UnityRestSharp.UnregisterOfficerAsync"/>
	Task<ApiResponse<IntergroupMeetingOfficerRegistration>> UnregisterOfficerAsync(
		int intergroupMeetingId,
		int officerId,
		CancellationToken cancellationToken = default);
}
