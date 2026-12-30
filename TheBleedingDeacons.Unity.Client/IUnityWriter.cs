// Copyright (c) The Bleeding Deacons. Licensed under the MIT license.

namespace TheBleedingDeacons.Unity.Client;

/// <summary>
/// Sends a whole meeting's changes to one Unity site.
/// </summary>
/// <remarks>
/// For code that sends both kinds of change and must send them to the same
/// place. Two writers asked for separately could be for different sites, if the
/// settings changed in between. Code that sends only one kind should take
/// <see cref="IMemberWriter"/> or <see cref="IAttendanceWriter"/>.
/// </remarks>
public interface IUnityWriter : IMemberWriter, IAttendanceWriter
{
}
