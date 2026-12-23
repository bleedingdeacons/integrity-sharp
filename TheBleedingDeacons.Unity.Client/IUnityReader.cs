// Copyright (c) The Bleeding Deacons. Licensed under the MIT license.

using TheBleedingDeacons.Unity.Models;

namespace TheBleedingDeacons.Unity.Client;

/// <summary>
/// Reads the lists a local copy of Unity's data is filled from.
/// </summary>
/// <remarks>
/// Every list is paged: <see cref="ApiResponse{T}.Meta"/> says how many pages
/// there are. Meetings have no method here because they come with their group,
/// when asked for with <c>expandMeetings</c>.
/// </remarks>
public interface IUnityReader
{
	/// <inheritdoc cref="UnityRestSharp.GetGroupsAsync"/>
	Task<ApiResponse<List<Group>>> GetGroupsAsync(
		int page = 1,
		int perPage = 100,
		string? search = null,
		int? districtId = null,
		bool expandMeetings = false,
		CancellationToken cancellationToken = default);

	/// <inheritdoc cref="UnityRestSharp.GetPositionsAsync"/>
	Task<ApiResponse<List<Position>>> GetPositionsAsync(
		int page = 1,
		int perPage = 100,
		string? search = null,
		CancellationToken cancellationToken = default);

	/// <inheritdoc cref="UnityRestSharp.GetMembersAsync"/>
	Task<ApiResponse<List<Member>>> GetMembersAsync(
		int page = 1,
		int perPage = 100,
		string? search = null,
		int? homeGroupId = null,
		bool expandHomeGroup = false,
		CancellationToken cancellationToken = default);

	/// <inheritdoc cref="UnityRestSharp.GetIntergroupMeetingsAsync"/>
	Task<ApiResponse<List<IntergroupMeeting>>> GetIntergroupMeetingsAsync(
		int page = 1,
		int perPage = 100,
		DateOnly? dateFrom = null,
		DateOnly? dateTo = null,
		CancellationToken cancellationToken = default);
}
