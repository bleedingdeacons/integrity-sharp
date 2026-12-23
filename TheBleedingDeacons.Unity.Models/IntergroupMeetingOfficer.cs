// Copyright (c) The Bleeding Deacons. Licensed under the MIT license.

using System.Text.Json.Serialization;

namespace TheBleedingDeacons.Unity.Models
{
	/// <summary>
	/// Represents an officer attending an intergroup meeting.
	/// </summary>
	/// <remarks>
	/// Only <see cref="Id"/> is always sent. Integrity takes the rest from its
	/// attendance record, and leaves them out when it holds none.
	/// </remarks>
	public class IntergroupMeetingOfficer
	{
		/// <summary>
		/// Gets the identifier of the intergroup position attending.
		/// </summary>
		public int Id { get; init; }

		/// <summary>
		/// Gets the identifier on the attendance record, which is also the
		/// position's, or 0 when there is no record.
		/// </summary>
		public int OfficerId { get; init; }

		/// <summary>
		/// Gets the name of the officer, or an empty string when there is no
		/// attendance record.
		/// </summary>
		public string OfficerName { get; init; } = string.Empty;

		/// <summary>
		/// Gets the name of the position the officer attended as, or an empty
		/// string when there is no attendance record.
		/// </summary>
		public string PositionName { get; init; } = string.Empty;

		/// <summary>
		/// Gets the name of the officer: <see cref="OfficerName"/>, under the
		/// name a group attendee has it.
		/// </summary>
		[JsonIgnore]
		public string Name => OfficerName;
	}
}
