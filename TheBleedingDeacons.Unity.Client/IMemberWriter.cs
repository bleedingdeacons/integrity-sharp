// Copyright (c) The Bleeding Deacons. Licensed under the MIT license.

using TheBleedingDeacons.Unity.Models;

namespace TheBleedingDeacons.Unity.Client;

/// <summary>
/// Creates and changes members, and records their consent.
/// </summary>
public interface IMemberWriter
{
	/// <inheritdoc cref="UnityRestSharp.CreateMemberAsync"/>
	Task<ApiResponse<Member>> CreateMemberAsync(
		CreateMemberRequest request,
		CancellationToken cancellationToken = default);

	/// <inheritdoc cref="UnityRestSharp.UpdateMemberAsync"/>
	Task<ApiResponse<Member>> UpdateMemberAsync(
		int id,
		UpdateMemberRequest request,
		CancellationToken cancellationToken = default);

	/// <inheritdoc cref="UnityRestSharp.RecordComplianceAsync"/>
	Task<ApiResponse<Member>> RecordComplianceAsync(
		int id,
		RecordComplianceRequest request,
		CancellationToken cancellationToken = default);
}
