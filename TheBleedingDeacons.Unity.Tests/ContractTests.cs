using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using TheBleedingDeacons.Unity.Client;
using TheBleedingDeacons.Unity.Models;
using Xunit;

namespace TheBleedingDeacons.Unity.Tests;

/// <summary>
/// The client against the API as Integrity really answers it.
/// </summary>
/// <remarks>
/// Fixtures holds one JSON file per request: the request, and the whole
/// answer. The Integrity plugin commits the same files, and its tests compare
/// them with what its controllers send. So a field renamed there fails here
/// once the fixture is copied across. See "The API contract" in the README.
/// </remarks>
public sealed class ContractTests : IDisposable
{
	private const string BaseUrl = "https://test.example.com";

	/// <summary>
	/// Every call, by the fixture that answers it, with where the model and the
	/// answer part company today. A difference not listed fails, and so does a
	/// listed one that has gone.
	/// </summary>
	private static readonly Dictionary<string, Exchange> Exchanges = new(StringComparer.Ordinal)
	{
		["list-groups"] = Call(
			c => c.GetGroupsAsync(page: 1, perPage: 500, expandMeetings: true),
			"group_email: sent, not read",
			"meeting_ids: read, not sent"), // Sent in place of meetings when they are not expanded.
		["list-positions"] = Call(c => c.GetPositionsAsync(page: 1, perPage: 500)),
		["list-positions-page-2"] = Call(c => c.GetPositionsAsync(page: 2, perPage: 2)),
		["list-members"] = Call(c => c.GetMembersAsync(page: 1, perPage: 500), MemberGaps),
		["list-members-masked"] = Call(c => c.GetMembersAsync(page: 1, perPage: 500), MemberGaps),
		["list-intergroup-meetings"] = Call(
			c => c.GetIntergroupMeetingsAsync(page: 1, perPage: 500),
			"officers_attending.officer_id: read, not sent", // These three are left out when there is no attendance record.
			"officers_attending.officer_name: read, not sent",
			"officers_attending.position_name: read, not sent"),
		["create-member"] = Call(c => c.CreateMemberAsync(NewMember()), MemberGaps),
		["update-member"] = Call(
			c => c.UpdateMemberAsync(401, new UpdateMemberRequest
			{
				AnonymousName = "Alex Q",
				PersonalEmail = "alex.q@example.org",
				MobileNumber = "07700 900321",
				LandlineNumber = "0117 496 0321",
				PreferredContact = "Mobile",
				ShowAnonymousName = false,
				ShowMemberProfile = false,
				AnonymousProfile = "Away until autumn.",
				HomeGroupId = 0,
				IsGsr = false,
				IntergroupPositionId = 0,
				IntergroupPositionRotation = string.Empty,
			}),
			MemberGaps),
		["update-member-not-found"] = Call(c => c.UpdateMemberAsync(999, new UpdateMemberRequest { AnonymousName = "Nobody" })),
		["record-compliance"] = Call(
			c => c.RecordComplianceAsync(402, new RecordComplianceRequest
			{
				Accepted = true,
				AcceptedAt = "2026-07-01T18:30:00.0000000Z",
				Version = "2.1",
				Method = "register-app",
				PolicyId = 601,
			}),
			MemberGaps),
		["record-compliance-withdrawn"] = Call(
			c => c.RecordComplianceAsync(401, new RecordComplianceRequest { Accepted = false, AcceptedAt = "2026-07-01T18:45:00.0000000Z" }),
			MemberGaps),
		["register-group"] = Call(
			c => c.RegisterGroupAsync(502, groupId: 101, memberId: 401, gsrName: "Alex T", gsrProxy: true, gsrProxyName: "Pat P"),
			"meeting_label: read, not sent",
			"member_name: read, not sent"),
		["register-group-already-registered"] = Call(
			c => c.RegisterGroupAsync(501, groupId: 101, memberId: 401, gsrName: "Alex T")),
		["unregister-group"] = Call(
			c => c.UnregisterGroupAsync(501, groupId: 101),
			"gsr_name: read, not sent",
			"gsr_proxy: read, not sent",
			"gsr_proxy_name: read, not sent",
			"meeting_group: read, not sent",
			"meeting_label: read, not sent",
			"member_id: read, not sent",
			"member_name: read, not sent"),
		["register-officer"] = Call(
			c => c.RegisterOfficerAsync(502, officerId: 401, positionName: "Treasurer", officerName: "Alex T"),
			"meeting_label: read, not sent"),
		["register-officer-already-registered"] = Call(
			c => c.RegisterOfficerAsync(501, officerId: 401, positionName: "Treasurer", officerName: "Alex T")),
		["unregister-officer"] = Call(
			c => c.UnregisterOfficerAsync(501, officerId: 401),
			"meeting_label: read, not sent",
			"officer_name: read, not sent",
			"position_name: read, not sent"),
	};

	private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

	private readonly MockHttpMessageHandler _site = new();
	private readonly HttpClient _httpClient;
	private readonly UnityRestSharp _client;

	public ContractTests()
	{
		_httpClient = new HttpClient(_site);
		_client = new UnityRestSharp(BaseUrl, "test-api-key", _httpClient);
	}

	public static TheoryData<string> ExchangeNames => new(Exchanges.Keys);

	private static string[] MemberGaps =>
	[
		"email: read, not sent",
		"home_group: read, not sent",
		"private_name: read, not sent",
	];

	public void Dispose()
	{
		_client.Dispose();
		_httpClient.Dispose();
		_site.Dispose();
	}

	[Theory]
	[MemberData(nameof(ExchangeNames))]
	public async Task The_Client_Asks_And_Reads_As_The_Fixture_Says(string name)
	{
		var fixture = Load(name);
		var expected = fixture["response"]!["body"]!;
		Answer(fixture);

		var actual = await Exchanges[name].Send(_client);

		await AssertRequestAsync(fixture["request"]!);
		Assert.Equal((int)fixture["response"]!["status"]!, actual.StatusCode);
		Assert.Equal((bool)expected["success"]!, actual.Success);
		Assert.Equal([], Differences(expected["error"], actual.Error));
		Assert.Equal([], Differences(expected["meta"], actual.Meta));
		Assert.Equal(Exchanges[name].KnownGaps, Differences(expected["data"], actual.Data), StringComparer.Ordinal);
	}

	[Fact]
	public async Task A_Batch_Asks_And_Reads_As_The_Fixture_Says()
	{
		var fixture = Load("batch");
		Answer(fixture);

		var actual = await _client.CreateBatch()
			.CreateMember(NewMember())
			.RegisterGroup(502, groupId: 101, memberId: 401, gsrName: "Alex T", gsrProxy: true, gsrProxyName: "Pat P")
			.RegisterOfficer(501, officerId: 401, positionName: "Treasurer", officerName: "Alex T")
			.SendAsync();

		await AssertRequestAsync(fixture["request"]!);
		Assert.Equal((int)fixture["response"]!["status"]!, actual.StatusCode);

		string[][] knownGaps = [MemberGaps, Exchanges["register-group"].KnownGaps, []];
		var expected = fixture["response"]!["body"]!["responses"]!.AsArray();
		Assert.Equal(expected.Count, actual.Responses.Count);
		for (var i = 0; i < expected.Count; i++)
		{
			var item = actual.Responses[i]!;
			var body = expected[i]!["body"]!;
			Assert.Equal((int)expected[i]!["status"]!, item.StatusCode);
			Assert.Equal((bool)body["success"]!, item.Success);
			Assert.Equal((int)expected[i]!["headers"]!["X-RateLimit-Remaining"]!, item.RateLimit!.Remaining);
			Assert.Equal([], Differences(body["error"], item.Error));
			Assert.Equal(knownGaps[i], Differences(body["data"], item.Data), StringComparer.Ordinal);
		}
	}

	/// <summary>
	/// A refusal by the permission check is a WordPress error, not one in
	/// Integrity's envelope, and a single request does not read its code. A
	/// batch does. Recorded as it is, not as it should be.
	/// </summary>
	[Fact]
	public async Task A_Refused_Key_Is_Reported_Without_Its_Code()
	{
		var fixture = Load("missing-api-key");
		Answer(fixture);

		var actual = await _client.GetPositionsAsync(page: 1, perPage: 500);

		Assert.Equal((int)fixture["response"]!["status"]!, actual.StatusCode);
		Assert.Equal("missing_api_key", (string?)fixture["response"]!["body"]!["code"]);
		Assert.Equal("unknown_error", actual.Error!.Code);
	}

	[Fact]
	public void A_Batch_Holds_As_Many_As_Integrity_Takes()
	{
		Assert.Equal(IntegrityBatch.DefaultMaxSize, (int)Load("limits")["batch"]!);
	}

	[Fact]
	public void Every_Fixture_Is_Used()
	{
		var files = Directory.GetFiles(FixtureFolder, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)!);

		Assert.Equal(
			Exchanges.Keys.Concat(["batch", "limits", "missing-api-key"]).Order(StringComparer.Ordinal),
			files.Order(StringComparer.Ordinal));
	}

	/// <summary>
	/// The one check that the two copies are the same. It needs Integrity
	/// checked out beside this repository, so it is skipped in CI.
	/// </summary>
	[Fact]
	public void The_Fixtures_Are_Integritys()
	{
		var root = new DirectoryInfo(AppContext.BaseDirectory);
		while (root is not null && !File.Exists(Path.Combine(root.FullName, "TheBleedingDeacons.Unity.Client.sln")))
		{
			root = root.Parent;
		}

		var theirs = Path.Combine(root?.Parent?.FullName ?? string.Empty, "integrity", "tests", "fixtures", "contract");
		Assert.SkipUnless(Directory.Exists(theirs), "Integrity's fixtures are not checked out beside this repository.");

		Assert.Equal(Contents(theirs), Contents(FixtureFolder));
	}

	private static string FixtureFolder => Path.Combine(AppContext.BaseDirectory, "Fixtures");

	private static SortedDictionary<string, string> Contents(string folder)
	{
		return new(
			Directory.GetFiles(folder, "*.json").ToDictionary(
				f => Path.GetFileName(f)!,
				f => File.ReadAllText(f).ReplaceLineEndings("\n"),
				StringComparer.Ordinal),
			StringComparer.Ordinal);
	}

	private static JsonNode Load(string name)
	{
		return JsonNode.Parse(File.ReadAllText(Path.Combine(FixtureFolder, name + ".json")))!;
	}

	private static CreateMemberRequest NewMember()
	{
		return new CreateMemberRequest
		{
			AnonymousName = "Kim B",
			PersonalEmail = "kim@example.org",
			MobileNumber = "07700 900789",
			LandlineNumber = "0117 496 0789",
			PreferredContact = "Landline",
			HomeGroupId = 102,
			IsGsr = true,
			IntergroupPositionId = 302,
			IntergroupPositionRotation = "2029-07-01",
		};
	}

	private static Exchange Call<T>(Func<UnityRestSharp, Task<ApiResponse<T>>> send, params string[] knownGaps)
		where T : class
	{
		return new(
			async client =>
			{
				var response = await send(client).ConfigureAwait(false);
				return new Reply(response.StatusCode, response.Success, response.Data, response.Error, response.Meta);
			},
			knownGaps);
	}

	/// <summary>
	/// Writes what was read back out as JSON, and names every field that does
	/// not come back as it was sent.
	/// </summary>
	private static SortedSet<string> Differences(JsonNode? sent, object? read)
	{
		var found = new SortedSet<string>(StringComparer.Ordinal);
		Compare(sent, read is null ? null : JsonSerializer.SerializeToNode(read, read.GetType(), Wire), string.Empty, found);
		return found;
	}

	private static void Compare(JsonNode? sent, JsonNode? read, string path, SortedSet<string> found)
	{
		if (sent is JsonObject sentObject && read is JsonObject readObject)
		{
			foreach (var name in sentObject.Select(p => p.Key).Union(readObject.Select(p => p.Key), StringComparer.Ordinal))
			{
				var field = path.Length == 0 ? name : $"{path}.{name}";
				if (!readObject.ContainsKey(name))
				{
					found.Add($"{field}: sent, not read");
				}
				else if (!sentObject.ContainsKey(name))
				{
					found.Add($"{field}: read, not sent");
				}
				else
				{
					Compare(sentObject[name], readObject[name], field, found);
				}
			}
		}
		else if (sent is JsonArray sentArray && read is JsonArray readArray && sentArray.Count == readArray.Count)
		{
			for (var i = 0; i < sentArray.Count; i++)
			{
				Compare(sentArray[i], readArray[i], path, found);
			}
		}
		else if (!JsonNode.DeepEquals(sent, read) && !SameDate(sent, read))
		{
			found.Add($"{path}: sent {sent?.ToJsonString() ?? "null"}, read {read?.ToJsonString() ?? "null"}");
		}
	}

	/// <summary>The same moment written two ways, or no date, which Integrity sends as "".</summary>
	private static bool SameDate(JsonNode? sent, JsonNode? read)
	{
		if (sent?.GetValueKind() != JsonValueKind.String)
		{
			return false;
		}

		var text = sent.GetValue<string>();
		return read is null
			? text.Length == 0
			: read.GetValueKind() == JsonValueKind.String
				&& read.AsValue().TryGetValue<DateTime>(out var readDate)
				&& sent.AsValue().TryGetValue<DateTime>(out var sentDate)
				&& readDate == sentDate;
	}

	private void Answer(JsonNode fixture)
	{
		var response = fixture["response"]!;
		_site.SetupResponse(
			"/wp-json" + (string)fixture["request"]!["path"]!,
			(HttpStatusCode)(int)response["status"]!,
			response["body"]!.ToJsonString());
	}

	private async Task AssertRequestAsync(JsonNode expected)
	{
		var sent = Assert.Single(_site.CapturedRequests);
		Assert.Equal((string?)expected["method"], sent.Method.Method);
		Assert.Equal("/wp-json" + (string?)expected["path"], sent.RequestUri!.AbsolutePath);

		var query = expected["query"]?.AsObject().Select(p => $"{p.Key}={p.Value}") ?? [];
		Assert.Equal(
			query.Order(StringComparer.Ordinal),
			sent.RequestUri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));

		var body = sent.Content is null ? null : JsonNode.Parse(await sent.Content.ReadAsStringAsync().ConfigureAwait(false));
		Assert.True(JsonNode.DeepEquals(expected["body"], body), $"Expected {expected["body"]?.ToJsonString()}, sent {body?.ToJsonString()}.");
	}

	private sealed record Exchange(Func<UnityRestSharp, Task<Reply>> Send, string[] KnownGaps);

	private sealed record Reply(int StatusCode, bool Success, object? Data, ApiError? Error, ResponseMeta? Meta);
}
