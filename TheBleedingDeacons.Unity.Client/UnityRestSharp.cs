// Copyright (c) The Bleeding Deacons. Licensed under the MIT license.

using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using TheBleedingDeacons.Unity.Models;

namespace TheBleedingDeacons.Unity.Client;

/// <summary>
/// Client for the Integrity WordPress API.
/// Provides secure access to Groups, Meetings, Positions, Members, and Intergroup Meetings from the Unity plugin.
/// </summary>
public sealed class UnityRestSharp : IUnityReader, IUnityWriter, IDisposable
{
	private readonly HttpClient _httpClient;
	private readonly string _baseUrl;
	private readonly string _apiKey;
	private readonly string _hostHeader;
	private readonly JsonSerializerOptions _jsonOptions;
	private bool _disposed;
	private readonly bool _httpClientSupplied;
	private readonly ILogger<UnityRestSharp> _logger;

	// Retry configuration for transient failures (network errors, 5xx, 429, 408,
	// and WAF-style HTML 403s served by the host's web server rather than the API).
	private const int MaxRetryAttempts = 5;
	private static readonly TimeSpan InitialRetryDelay = TimeSpan.FromMilliseconds(500);
	private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(8);

	/// <summary>
	/// Creates a new Integrity API client.
	/// </summary>
	/// <param name="baseUrl">The WordPress site URL (e.g., "https://example.com"). Must be absolute and HTTPS.</param>
	/// <param name="apiKey">Your Integrity API key.</param>
	/// <param name="httpClient">Optional HttpClient instance for dependency injection.</param>
	/// <param name="logger">Optional ILogger instance for structured logging.</param>
	/// <param name="allowInsecureBaseUrl">
	/// Permit a plaintext <c>http://</c> base. False by default, and worth
	/// leaving that way: the API key goes out on every request twice, as an
	/// Authorization Bearer header and as X-API-Key, so an http:// base puts
	/// it on the wire in the clear. Set this only for local development
	/// against a site that has no certificate.
	/// </param>
	/// <exception cref="ArgumentException">
	/// <paramref name="baseUrl"/> is not an absolute URL, or is not HTTPS and
	/// <paramref name="allowInsecureBaseUrl"/> was not set.
	/// </exception>
	public UnityRestSharp(
		string baseUrl,
		string apiKey,
		HttpClient? httpClient = null,
		ILogger<UnityRestSharp>? logger = null,
		bool allowInsecureBaseUrl = false)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
		ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);

		_logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<UnityRestSharp>.Instance;

		if (httpClient != null) _httpClientSupplied = true;

		_baseUrl = baseUrl.TrimEnd('/');
		_apiKey = apiKey;
		_httpClient = httpClient ?? new HttpClient();

		// The base URL is parsed here and the result gates construction.
		//
		// It used to be parsed only to derive the Host header, and what came
		// back was never checked: a file://, ftp:// or plain http:// base was
		// accepted and used to build every request URL. That is what let the
		// bundled example ship an API key over cleartext without anything in
		// this library objecting. A configuration that cannot be secure is now
		// a startup error rather than a quiet downgrade.
		if (!Uri.TryCreate(_baseUrl, UriKind.Absolute, out var baseUri))
		{
			throw new ArgumentException(
				$"Base URL must be an absolute URL, e.g. \"https://example.com\". Got: \"{baseUrl}\".",
				nameof(baseUrl));
		}

		// Uri.Scheme is always lower-cased by the parser, so Ordinal is the
		// right comparison here.
		var insecure = allowInsecureBaseUrl
			&& string.Equals(baseUri.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal);

		if (!string.Equals(baseUri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal) && !insecure)
		{
			throw new ArgumentException(
				$"Base URL must be HTTPS. Got scheme \"{baseUri.Scheme}\". "
				+ "Pass allowInsecureBaseUrl: true to permit http:// for local development.",
				nameof(baseUrl));
		}

		if (insecure)
		{
			_logger.LogWarning(
				"Integrity API client configured against a plaintext base URL ({BaseUrl}). "
				+ "The API key is sent in the clear on every request.",
				_baseUrl);
		}

		// All request headers — Authorization, X-API-Key, Accept, User-Agent
		// and Host — are stamped onto every outgoing HttpRequestMessage via
		// ApplyRequestHeaders() rather than set as defaults on the HttpClient.
		// This guarantees that constructing UnityRestSharp against a shared
		// HttpClient is idempotent and that headers cannot accumulate or
		// conflict across constructions.
		//
		// Host is no longer the exception it used to be. Some WAFs want it set
		// explicitly rather than auto-derived, which is the reason it is set at
		// all — but DefaultRequestHeaders.Host pins the value for every request
		// that client makes for the rest of its life, including requests issued
		// by unrelated components handed the same injected instance. Construct
		// two clients against different base URLs on one shared HttpClient and
		// the last one constructed silently wins for both, intermittently and
		// according to DI registration order. So it is resolved once here and
		// applied per-request, scoped to calls this client actually makes.
		_hostHeader = baseUri.IsDefaultPort
			? baseUri.Host
			: $"{baseUri.Host}:{baseUri.Port}";

		// Configure JSON options
		_jsonOptions = new JsonSerializerOptions
		{
			PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
			PropertyNameCaseInsensitive = true,
			DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
		};

		_logger.LogDebug("Integrity API client initialized for {BaseUrl}", _baseUrl);
	}

	#region Groups

	/// <summary>
	/// Gets all groups with optional filtering.
	/// </summary>
	/// <param name="page">Page number (default: 1).</param>
	/// <param name="perPage">Results per page (default: 100, max: 500).</param>
	/// <param name="search">Search term to filter groups.</param>
	/// <param name="districtId">Filter by district ID.</param>
	/// <param name="expandMeetings">When true, includes full meeting data instead of just IDs.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<List<Group>>> GetGroupsAsync(
		int page = 1,
		int perPage = 100,
		string? search = null,
		int? districtId = null,
		bool expandMeetings = false,
		CancellationToken cancellationToken = default)
	{
		var queryParams = new List<string>
		{
			$"page={page}",
			$"per_page={perPage}"
		};

		if (!string.IsNullOrEmpty(search))
			queryParams.Add($"search={Uri.EscapeDataString(search)}");

		if (districtId.HasValue)
			queryParams.Add($"district_id={districtId.Value}");

		if (expandMeetings)
			queryParams.Add("expand=meetings");

		var url = $"{_baseUrl}/wp-json/integrity/v1/groups?{string.Join("&", queryParams)}";
		return await GetAsync<List<Group>>(url, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Gets a single group by ID.
	/// </summary>
	/// <param name="id">Group ID.</param>
	/// <param name="expandMeetings">When true, includes full meeting data instead of just IDs.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<Group>> GetGroupAsync(
		int id,
		bool expandMeetings = false,
		CancellationToken cancellationToken = default)
	{
		var url = $"{_baseUrl}/wp-json/integrity/v1/groups/{id}";

		if (expandMeetings)
			url += "?expand=meetings";

		return await GetAsync<Group>(url, cancellationToken).ConfigureAwait(false);
	}

	#endregion

	#region Meetings

	/// <summary>
	/// Gets all meetings with optional filtering.
	/// </summary>
	/// <param name="page">Page number (default: 1).</param>
	/// <param name="perPage">Results per page (default: 100, max: 500).</param>
	/// <param name="dayOfWeek">Filter by day of week (Sunday=0, Monday=1, etc.)</param>
	/// <param name="online">Filter by online (true) or in-person (false) meetings.</param>
	/// <param name="groupId">Filter by group ID.</param>
	/// <param name="search">Search term to filter meetings.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<List<Meeting>>> GetMeetingsAsync(
		int page = 1,
		int perPage = 100,
		DayOfWeek? dayOfWeek = null,
		bool? online = null,
		int? groupId = null,
		string? search = null,
		CancellationToken cancellationToken = default)
	{
		var queryParams = new List<string>
		{
			$"page={page}",
			$"per_page={perPage}"
		};

		if (dayOfWeek.HasValue)
			queryParams.Add($"day={(int)dayOfWeek.Value}");

		if (online.HasValue)
			queryParams.Add($"online={online.Value.ToString().ToLowerInvariant()}");

		if (groupId.HasValue)
			queryParams.Add($"group_id={groupId.Value}");

		if (!string.IsNullOrEmpty(search))
			queryParams.Add($"search={Uri.EscapeDataString(search)}");

		var url = $"{_baseUrl}/wp-json/integrity/v1/meetings?{string.Join("&", queryParams)}";
		return await GetAsync<List<Meeting>>(url, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Gets a single meeting by ID.
	/// </summary>
	public async Task<ApiResponse<Meeting>> GetMeetingAsync(int id, CancellationToken cancellationToken = default)
	{
		var url = $"{_baseUrl}/wp-json/integrity/v1/meetings/{id}";
		return await GetAsync<Meeting>(url, cancellationToken).ConfigureAwait(false);
	}

	#endregion

	#region Positions

	/// <summary>
	/// Gets all positions with optional filtering.
	/// </summary>
	/// <param name="page">Page number (default: 1).</param>
	/// <param name="perPage">Results per page (default: 100, max: 500).</param>
	/// <param name="search">Search term to filter positions.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<List<Position>>> GetPositionsAsync(
		int page = 1,
		int perPage = 100,
		string? search = null,
		CancellationToken cancellationToken = default)
	{
		var queryParams = new List<string>
		{
			$"page={page}",
			$"per_page={perPage}"
		};

		if (!string.IsNullOrEmpty(search))
			queryParams.Add($"search={Uri.EscapeDataString(search)}");

		var url = $"{_baseUrl}/wp-json/integrity/v1/positions?{string.Join("&", queryParams)}";
		return await GetAsync<List<Position>>(url, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Gets a single position by ID.
	/// </summary>
	/// <param name="id">Position ID.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<Position>> GetPositionAsync(
		int id,
		CancellationToken cancellationToken = default)
	{
		var url = $"{_baseUrl}/wp-json/integrity/v1/positions/{id}";
		return await GetAsync<Position>(url, cancellationToken).ConfigureAwait(false);
	}

	#endregion

	#region Members

	/// <summary>
	/// Gets all members with optional filtering.
	/// </summary>
	/// <param name="page">Page number (default: 1).</param>
	/// <param name="perPage">Results per page (default: 100, max: 500).</param>
	/// <param name="search">Search term to filter members.</param>
	/// <param name="homeGroupId">Filter by home group ID.</param>
	/// <param name="expandHomeGroup">When true, includes full home group data instead of just ID.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<List<Member>>> GetMembersAsync(
		int page = 1,
		int perPage = 100,
		string? search = null,
		int? homeGroupId = null,
		bool expandHomeGroup = false,
		CancellationToken cancellationToken = default)
	{
		var queryParams = new List<string>
		{
			$"page={page}",
			$"per_page={perPage}"
		};

		if (!string.IsNullOrEmpty(search))
			queryParams.Add($"search={Uri.EscapeDataString(search)}");

		if (homeGroupId.HasValue)
			queryParams.Add($"home_group_id={homeGroupId.Value}");

		if (expandHomeGroup)
			queryParams.Add("expand=home_group");

		var url = $"{_baseUrl}/wp-json/integrity/v1/members?{string.Join("&", queryParams)}";
		return await GetAsync<List<Member>>(url, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Gets a single member by ID.
	/// </summary>
	/// <param name="id">Member ID.</param>
	/// <param name="expandHomeGroup">When true, includes full home group data instead of just ID.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<Member>> GetMemberAsync(
		int id,
		bool expandHomeGroup = false,
		CancellationToken cancellationToken = default)
	{
		var url = $"{_baseUrl}/wp-json/integrity/v1/members/{id}";

		if (expandHomeGroup)
			url += "?expand=home_group";

		return await GetAsync<Member>(url, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Creates a new member.
	/// Requires the members:write permission.
	/// </summary>
	/// <param name="request">The member data to create.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<Member>> CreateMemberAsync(
		CreateMemberRequest request,
		CancellationToken cancellationToken = default)
	{
		var url = $"{_baseUrl}/wp-json/integrity/v1/members/create";
		return await PostAsync<Member>(url, request, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Updates a member. Only the fields set on the request object will be changed (partial update).
	/// Requires the members:write permission.
	/// </summary>
	/// <param name="id">Member ID to update.</param>
	/// <param name="request">Fields to update.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<Member>> UpdateMemberAsync(
		int id,
		UpdateMemberRequest request,
		CancellationToken cancellationToken = default)
	{
		var url = $"{_baseUrl}/wp-json/integrity/v1/members/{id}/update";
		return await PostAsync<Member>(url, request, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Records a member's GDPR compliance state — either an acceptance or
	/// a revocation. Maps to <c>POST /members/{id}/compliance</c>.
	/// Requires the <c>members:write</c> permission.
	/// </summary>
	/// <remarks>
	/// Returns the full member with the updated <c>gdpr_compliance</c>
	/// sub-object populated, so the caller can verify the persisted state
	/// without a follow-up <c>GET</c>. The endpoint is idempotent at the
	/// repository layer: posting the current state is a no-op.
	/// </remarks>
	/// <param name="id">Member ID to record compliance against.</param>
	/// <param name="request">The compliance action to record.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<Member>> RecordComplianceAsync(
		int id,
		RecordComplianceRequest request,
		CancellationToken cancellationToken = default)
	{
		var url = $"{_baseUrl}/wp-json/integrity/v1/members/{id}/compliance";
		return await PostAsync<Member>(url, request, cancellationToken).ConfigureAwait(false);
	}

	#endregion

	#region Intergroup Meetings

	/// <summary>
	/// Gets all intergroup meetings with optional filtering.
	/// </summary>
	/// <param name="page">Page number (default: 1).</param>
	/// <param name="perPage">Results per page (default: 100, max: 500).</param>
	/// <param name="dateFrom">Filter meetings on or after this date (format: yyyy-MM-dd).</param>
	/// <param name="dateTo">Filter meetings on or before this date (format: yyyy-MM-dd).</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<List<IntergroupMeeting>>> GetIntergroupMeetingsAsync(
		int page = 1,
		int perPage = 100,
		DateOnly? dateFrom = null,
		DateOnly? dateTo = null,
		CancellationToken cancellationToken = default)
	{
		var queryParams = new List<string>
		{
			$"page={page}",
			$"per_page={perPage}"
		};

		if (dateFrom.HasValue)
			queryParams.Add($"date_from={dateFrom.Value:yyyy-MM-dd}");

		if (dateTo.HasValue)
			queryParams.Add($"date_to={dateTo.Value:yyyy-MM-dd}");

		var url = $"{_baseUrl}/wp-json/integrity/v1/intergroup-meetings?{string.Join("&", queryParams)}";
		return await GetAsync<List<IntergroupMeeting>>(url, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Gets a single intergroup meeting by ID.
	/// </summary>
	/// <param name="id">Intergroup meeting ID.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<IntergroupMeeting>> GetIntergroupMeetingAsync(
		int id,
		CancellationToken cancellationToken = default)
	{
		var url = $"{_baseUrl}/wp-json/integrity/v1/intergroup-meetings/{id}";
		return await GetAsync<IntergroupMeeting>(url, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Registers a group as an attendee of an intergroup meeting.
	/// </summary>
	/// <param name="intergroupMeetingId">The intergroup meeting ID.</param>
	/// <param name="groupId">The group CPT post ID to register.</param>
	/// <param name="memberId">The member ID of the GSR (optional, 0 if not applicable).</param>
	/// <param name="gsrName">The GSR name (plain text).</param>
	/// <param name="gsrProxy">Whether a proxy attended in place of the GSR.</param>
	/// <param name="gsrProxyName">The proxy name when a proxy attended.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<IntergroupMeetingGroupRegistration>> RegisterGroupAsync(
		int intergroupMeetingId,
		int groupId,
		int memberId,
		string gsrName,
		bool gsrProxy = false,
		string? gsrProxyName = null,
		CancellationToken cancellationToken = default)
	{
		var url = $"{_baseUrl}/wp-json/integrity/v1/intergroup-meetings/{intergroupMeetingId}/register-group";
		var payload = new
		{
			group_id = groupId,
			member_id = memberId,
			gsr_name = gsrName,
			gsr_proxy = gsrProxy,
			gsr_proxy_name = gsrProxyName ?? string.Empty
		};
		return await PostAsync<IntergroupMeetingGroupRegistration>(url, payload, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Unregisters a group from an intergroup meeting.
	/// </summary>
	/// <param name="intergroupMeetingId">The intergroup meeting ID.</param>
	/// <param name="groupId">The group CPT post ID to unregister.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<IntergroupMeetingGroupRegistration>> UnregisterGroupAsync(
		int intergroupMeetingId,
		int groupId,
		CancellationToken cancellationToken = default)
	{
		var url = $"{_baseUrl}/wp-json/integrity/v1/intergroup-meetings/{intergroupMeetingId}/unregister-group";
		var payload = new { group_id = groupId };
		return await PostAsync<IntergroupMeetingGroupRegistration>(url, payload, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Registers an officer as an attendee of an intergroup meeting.
	/// </summary>
	/// <param name="intergroupMeetingId">The intergroup meeting ID.</param>
	/// <param name="officerId">The officer (member) ID to register.</param>
	/// <param name="positionName">The position name (plain text).</param>
	/// <param name="officerName">The officer name (plain text).</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<IntergroupMeetingOfficerRegistration>> RegisterOfficerAsync(
		int intergroupMeetingId,
		int officerId,
		string positionName,
		string officerName,
		CancellationToken cancellationToken = default)
	{
		var url = $"{_baseUrl}/wp-json/integrity/v1/intergroup-meetings/{intergroupMeetingId}/register-officer";
		var payload = new
		{
			officer_id = officerId,
			position_name = positionName,
			officer_name = officerName
		};
		return await PostAsync<IntergroupMeetingOfficerRegistration>(url, payload, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Unregisters an officer from an intergroup meeting.
	/// </summary>
	/// <param name="intergroupMeetingId">The intergroup meeting ID.</param>
	/// <param name="officerId">The officer (member) ID to unregister.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	public async Task<ApiResponse<IntergroupMeetingOfficerRegistration>> UnregisterOfficerAsync(
		int intergroupMeetingId,
		int officerId,
		CancellationToken cancellationToken = default)
	{
		var url = $"{_baseUrl}/wp-json/integrity/v1/intergroup-meetings/{intergroupMeetingId}/unregister-officer";
		var payload = new { officer_id = officerId };
		return await PostAsync<IntergroupMeetingOfficerRegistration>(url, payload, cancellationToken).ConfigureAwait(false);
	}

	#endregion

	#region Batch

	/// <summary>
	/// Starts a batch of write requests to send in one HTTP call through
	/// WordPress core's <c>/wp-json/batch/v1</c>. See <see cref="IntegrityBatch"/>.
	/// Requires the Integrity plugin's batch support (2.1+); batches of more than
	/// 25 requests need 2.2+, which raises WordPress core's limit to 256.
	/// </summary>
	/// <param name="requireAllValid">
	/// Run nothing unless every request passes the server's argument validation.
	/// </param>
	/// <param name="maxSize">
	/// The site's batch limit. Integrity sets 256; lower this only if the site
	/// overrides that with the <c>rest_get_max_batch_size</c> filter.
	/// </param>
	/// <returns>An empty batch bound to this client.</returns>
	public IntegrityBatch CreateBatch(bool requireAllValid = false, int maxSize = IntegrityBatch.DefaultMaxSize)
	{
		return new IntegrityBatch(this, requireAllValid, maxSize);
	}

	#endregion

	#region Health

	/// <summary>
	/// Checks the API health status.
	/// </summary>
	public async Task<HealthResponse?> CheckHealthAsync(CancellationToken cancellationToken = default)
	{
		var url = $"{_baseUrl}/wp-json/integrity/v1/health";

		try
		{
			_logger.LogDebug("Health check GET {Url}", url);
			using var response = await SendWithRetryAsync(
				() => ApplyRequestHeaders(new HttpRequestMessage(HttpMethod.Get, url)),
				"GET", url, cancellationToken).ConfigureAwait(false);
			if (!response.IsSuccessStatusCode)
			{
				var statusCode = (int)response.StatusCode;
				_logger.LogWarning("Health check returned HTTP {StatusCode} for {Url}", statusCode, url);
				if (statusCode == 403)
				{
					var errBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
					var headers = FormatHeaders(response.Headers);
					var contentHeaders = FormatHeaders(response.Content.Headers);
					_logger.LogWarning("403 Forbidden on GET {Url}. Response headers:\n{Headers}\nContent headers:\n{ContentHeaders}\nBody:\n{Body}",
						url, headers, contentHeaders, TruncateForLog(errBody));
				}

				return null;
			}

			var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
			var result = JsonSerializer.Deserialize<HealthResponse>(body, _jsonOptions);
			_logger.LogDebug("Health check completed: {Status}", result?.Status ?? "null");
			return result;
		}
		catch (Exception ex)
		{
			_logger.LogWarning(ex, "Health check failed for {Url}", url);
			return null;
		}
	}

	#endregion

	#region Private Methods

	private async Task<ApiResponse<T>> GetAsync<T>(string url, CancellationToken cancellationToken) where T : class
	{
		int statusCode = 0;
		string? contentSnippet = null;

		_logger.LogDebug("GET {Url}", url);

		try
		{
			using var response = await SendWithRetryAsync(
				() => ApplyRequestHeaders(new HttpRequestMessage(HttpMethod.Get, url)),
				"GET", url, cancellationToken).ConfigureAwait(false);
			statusCode = (int)response.StatusCode;
			var content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
			contentSnippet = content.Length > 500 ? content[..500] : content;

			// Parse rate limit headers
			var rateLimit = new RateLimitInfo
			{
				Limit = GetHeaderInt(response, "X-RateLimit-Limit"),
				Remaining = GetHeaderInt(response, "X-RateLimit-Remaining"),
				Reset = GetHeaderLong(response, "X-RateLimit-Reset")
			};

			if (!response.IsSuccessStatusCode)
			{
				// Dump full details on 400 / 409 / 422 to help diagnose payload-rejection
				// failures (bad request, conflict, unprocessable entity). GET has no
				// request body, so we log the request URL (which includes query
				// parameters) along with the response headers and body.
				if (statusCode is 400 or 409 or 422)
				{
					var requestHeaders = FormatHeaders(response.RequestMessage?.Headers);
					var headers = FormatHeaders(response.Headers);
					var contentHeaders = FormatHeaders(response.Content.Headers);
					_logger.LogWarning(
						"HTTP {StatusCode} ({ReasonPhrase}) on GET {Url}.\nRequest headers:\n{RequestHeaders}\nResponse headers:\n{Headers}\nContent headers:\n{ContentHeaders}\nResponse body:\n{Body}",
						statusCode, response.ReasonPhrase, url, requestHeaders, headers, contentHeaders, content);
				}

				// Dump full details on 403 to help diagnose server-side blocking
				if (statusCode == 403)
				{
					var headers = FormatHeaders(response.Headers);
					var contentHeaders = FormatHeaders(response.Content.Headers);
					_logger.LogWarning("403 Forbidden on GET {Url}. Response headers:\n{Headers}\nContent headers:\n{ContentHeaders}\nBody:\n{Body}",
						url, headers, contentHeaders, content);
				}

				// Dump full details on 401 to help diagnose auth failures
				if (statusCode == 401)
				{
					var headers = FormatHeaders(response.Headers);
					var contentHeaders = FormatHeaders(response.Content.Headers);
					_logger.LogWarning("401 Unauthorized on GET {Url}. Response headers:\n{Headers}\nContent headers:\n{ContentHeaders}\nBody:\n{Body}",
						url, headers, contentHeaders, content);
				}

				// If the response doesn't look like JSON, return the body snippet directly
				var trimmed = content.TrimStart();
				if (trimmed.Length > 0 && trimmed[0] != '{' && trimmed[0] != '[')
				{
					return new ApiResponse<T>
					{
						Success = false,
						Error = new ApiError
						{
							Code = "unexpected_response",
							Message = $"HTTP {statusCode} from GET {url} — expected JSON but response starts with: {contentSnippet}"
						},
						StatusCode = statusCode,
						RateLimit = rateLimit
					};
				}

				var errorResponse = JsonSerializer.Deserialize<ApiErrorResponse>(content, _jsonOptions);
				return new ApiResponse<T>
				{
					Success = false,
					Error = errorResponse?.Error ?? new ApiError
					{
						Code = "unknown_error",
						Message = $"HTTP {statusCode}: {response.ReasonPhrase}"
					},
					StatusCode = statusCode,
					RateLimit = rateLimit
				};
			}

			var apiResponse = JsonSerializer.Deserialize<ApiDataResponse<T>>(content, _jsonOptions);

			_logger.LogDebug("GET {Url} completed with HTTP {StatusCode}", url, statusCode);

			return new ApiResponse<T>
			{
				Success = apiResponse?.Success ?? false,
				Data = apiResponse?.Data,
				Meta = apiResponse?.Meta,
				StatusCode = statusCode,
				RateLimit = rateLimit
			};
		}
		catch (HttpRequestException ex)
		{
			_logger.LogError(ex, "Network error on GET {Url}", url);
			return new ApiResponse<T>
			{
				Success = false,
				Error = new ApiError { Code = "network_error", Message = $"GET {url} failed: {ex.Message}" },
				StatusCode = 0
			};
		}
		catch (JsonException ex)
		{
			_logger.LogError(ex, "JSON parse error on GET {Url}, HTTP {StatusCode}", url, statusCode);
			return new ApiResponse<T>
			{
				Success = false,
				Error = new ApiError
				{
					Code = "parse_error",
					Message = $"GET {url} returned HTTP {statusCode} — JSON parse failed: {ex.Message}. Response starts with: {contentSnippet}"
				},
				StatusCode = statusCode
			};
		}
	}

	private async Task<ApiResponse<T>> PostAsync<T>(string url, object payload, CancellationToken cancellationToken) where T : class
	{
		int statusCode = 0;
		string? contentSnippet = null;

		_logger.LogDebug("POST {Url}", url);

		try
		{
			var serializedPayload = JsonSerializer.Serialize(payload, _jsonOptions);

			using var response = await SendWithRetryAsync(
				() => ApplyRequestHeaders(new HttpRequestMessage(HttpMethod.Post, url)
				{
					Content = new StringContent(serializedPayload, System.Text.Encoding.UTF8, "application/json")
				}),
				"POST", url, cancellationToken).ConfigureAwait(false);
			statusCode = (int)response.StatusCode;
			var content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
			contentSnippet = content.Length > 500 ? content[..500] : content;

			// Parse rate limit headers
			var rateLimit = new RateLimitInfo
			{
				Limit = GetHeaderInt(response, "X-RateLimit-Limit"),
				Remaining = GetHeaderInt(response, "X-RateLimit-Remaining"),
				Reset = GetHeaderLong(response, "X-RateLimit-Reset")
			};

			if (!response.IsSuccessStatusCode)
			{
				_logger.LogWarning("HTTP {StatusCode} on POST {Url}: {ReasonPhrase}", statusCode, url, response.ReasonPhrase);

				// Dump full details on 400 / 409 / 422 to help diagnose payload-rejection
				// failures (bad request, conflict, unprocessable entity). For POST this
				// includes the serialized request payload, which is almost always the
				// root cause.
				if (statusCode is 400 or 409 or 422)
				{
					var requestHeaders = FormatHeaders(response.RequestMessage?.Headers);
					var headers = FormatHeaders(response.Headers);
					var contentHeaders = FormatHeaders(response.Content.Headers);
					_logger.LogWarning(
						"HTTP {StatusCode} ({ReasonPhrase}) on POST {Url}.\nRequest headers:\n{RequestHeaders}\nRequest body:\n{RequestBody}\nResponse headers:\n{Headers}\nContent headers:\n{ContentHeaders}\nResponse body:\n{Body}",
						statusCode, response.ReasonPhrase, url, requestHeaders, serializedPayload, headers, contentHeaders, content);
				}

				// Dump full details on 403 to help diagnose server-side blocking
				if (statusCode == 403)
				{
					var headers = FormatHeaders(response.Headers);
					var contentHeaders = FormatHeaders(response.Content.Headers);
					_logger.LogWarning("403 Forbidden on POST {Url}. Response headers:\n{Headers}\nContent headers:\n{ContentHeaders}\nBody:\n{Body}",
						url, headers, contentHeaders, content);
				}

				// Dump full details on 401 to help diagnose auth failures
				if (statusCode == 401)
				{
					var headers = FormatHeaders(response.Headers);
					var contentHeaders = FormatHeaders(response.Content.Headers);
					_logger.LogWarning("401 Unauthorized on POST {Url}. Response headers:\n{Headers}\nContent headers:\n{ContentHeaders}\nBody:\n{Body}",
						url, headers, contentHeaders, content);
				}

				// If the response doesn't look like JSON, return the body snippet directly
				var trimmed = content.TrimStart();
				if (trimmed.Length > 0 && trimmed[0] != '{' && trimmed[0] != '[')
				{
					return new ApiResponse<T>
					{
						Success = false,
						Error = new ApiError
						{
							Code = "unexpected_response",
							Message = $"HTTP {statusCode} from POST {url} — expected JSON but response starts with: {contentSnippet}"
						},
						StatusCode = statusCode,
						RateLimit = rateLimit
					};
				}

				var errorResponse = JsonSerializer.Deserialize<ApiErrorResponse>(content, _jsonOptions);
				return new ApiResponse<T>
				{
					Success = false,
					Error = errorResponse?.Error ?? new ApiError
					{
						Code = "unknown_error",
						Message = $"HTTP {statusCode}: {response.ReasonPhrase}"
					},
					StatusCode = statusCode,
					RateLimit = rateLimit
				};
			}

			var apiResponse = JsonSerializer.Deserialize<ApiDataResponse<T>>(content, _jsonOptions);

			_logger.LogDebug("POST {Url} completed with HTTP {StatusCode}", url, statusCode);

			return new ApiResponse<T>
			{
				Success = apiResponse?.Success ?? false,
				Data = apiResponse?.Data,
				Meta = apiResponse?.Meta,
				StatusCode = statusCode,
				RateLimit = rateLimit
			};
		}
		catch (HttpRequestException ex)
		{
			_logger.LogError(ex, "Network error on POST {Url}", url);
			return new ApiResponse<T>
			{
				Success = false,
				Error = new ApiError { Code = "network_error", Message = $"POST {url} failed: {ex.Message}" },
				StatusCode = 0
			};
		}
		catch (JsonException ex)
		{
			_logger.LogError(ex, "JSON parse error on POST {Url}, HTTP {StatusCode}", url, statusCode);
			return new ApiResponse<T>
			{
				Success = false,
				Error = new ApiError
				{
					Code = "parse_error",
					Message = $"POST {url} returned HTTP {statusCode} — JSON parse failed: {ex.Message}. Response starts with: {contentSnippet}"
				},
				StatusCode = statusCode
			};
		}
	}

	/// <summary>
	/// Sends queued batch operations to <c>/wp-json/batch/v1</c>. Called by
	/// <see cref="IntegrityBatch.SendAsync"/>.
	/// </summary>
	/// <param name="operations">The queued requests, in order.</param>
	/// <param name="requireAllValid">Ask core to run nothing unless every request validates.</param>
	/// <param name="cancellationToken">Cancellation token.</param>
	/// <returns>The per-request results.</returns>
	internal async Task<BatchResponse> SendBatchAsync(
		IReadOnlyList<BatchOperation> operations,
		bool requireAllValid,
		CancellationToken cancellationToken)
	{
		if (operations.Count == 0)
			return new BatchResponse { Success = true };

		var url = $"{_baseUrl}/wp-json/batch/v1";
		int statusCode = 0;
		string? contentSnippet = null;

		_logger.LogDebug("POST {Url} with {Count} batched request(s)", url, operations.Count);

		try
		{
			// Core builds each sub-request from this body alone. The API key
			// travels once, on the batch itself, and the server applies it to
			// every sub-request that does not name its own.
			var payload = new
			{
				validation = requireAllValid ? "require-all-validate" : "normal",
				requests = operations.Select(op => new
				{
					method = "POST",
					path = "/integrity/v1" + op.Path,
					body = JsonSerializer.SerializeToElement(op.Payload, op.Payload.GetType(), _jsonOptions),
				}).ToList(),
			};

			var serializedPayload = JsonSerializer.Serialize(payload, _jsonOptions);

			using var response = await SendWithRetryAsync(
				() => ApplyRequestHeaders(new HttpRequestMessage(HttpMethod.Post, url)
				{
					Content = new StringContent(serializedPayload, System.Text.Encoding.UTF8, "application/json")
				}),
				"POST", url, cancellationToken).ConfigureAwait(false);
			statusCode = (int)response.StatusCode;
			var content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
			contentSnippet = content.Length > 500 ? content[..500] : content;

			var trimmed = content.TrimStart();
			if (trimmed.Length == 0 || trimmed[0] != '{')
			{
				return new BatchResponse
				{
					Success = false,
					StatusCode = statusCode,
					Error = new ApiError
					{
						Code = "unexpected_response",
						Message = $"HTTP {statusCode} from POST {url} — expected JSON but response starts with: {contentSnippet}"
					}
				};
			}

			using var document = JsonDocument.Parse(content);
			var root = document.RootElement;

			// Anything but a 207 with a responses array means the batch as a
			// whole was refused (e.g. more requests than the server's limit).
			if (root.ValueKind != JsonValueKind.Object
				|| !root.TryGetProperty("responses", out var responsesElement)
				|| responsesElement.ValueKind != JsonValueKind.Array)
			{
				_logger.LogWarning(
					"HTTP {StatusCode} on POST {Url}: batch refused. Body:\n{Body}",
					statusCode, url, TruncateForLog(content));

				return new BatchResponse
				{
					Success = false,
					StatusCode = statusCode,
					Error = ReadError(root) ?? new ApiError
					{
						Code = "unknown_error",
						Message = $"HTTP {statusCode}: {response.ReasonPhrase}"
					}
				};
			}

			var validationFailed = root.TryGetProperty("failed", out var failed)
				&& failed.ValueKind == JsonValueKind.String
				&& string.Equals(failed.GetString(), "validation", StringComparison.Ordinal);

			var responseCount = responsesElement.GetArrayLength();
			var items = new List<BatchItemResponse?>(operations.Count);
			var allSucceeded = !validationFailed;

			for (var i = 0; i < operations.Count; i++)
			{
				var item = i < responseCount
					? ParseBatchItem(responsesElement[i], operations[i].DataType)
					: null;
				allSucceeded = allSucceeded && item is { Success: true };
				items.Add(item);
			}

			_logger.LogDebug(
				"POST {Url} completed with HTTP {StatusCode}: {Succeeded}/{Count} succeeded",
				url, statusCode, items.Count(r => r is { Success: true }), operations.Count);

			return new BatchResponse
			{
				Success = allSucceeded,
				ValidationFailed = validationFailed,
				Responses = items,
				StatusCode = statusCode
			};
		}
		catch (HttpRequestException ex)
		{
			_logger.LogError(ex, "Network error on POST {Url}", url);
			return new BatchResponse
			{
				Success = false,
				Error = new ApiError { Code = "network_error", Message = $"POST {url} failed: {ex.Message}" },
				StatusCode = 0
			};
		}
		catch (JsonException ex)
		{
			_logger.LogError(ex, "JSON parse error on POST {Url}, HTTP {StatusCode}", url, statusCode);
			return new BatchResponse
			{
				Success = false,
				Error = new ApiError
				{
					Code = "parse_error",
					Message = $"POST {url} returned HTTP {statusCode} — JSON parse failed: {ex.Message}. Response starts with: {contentSnippet}"
				},
				StatusCode = statusCode
			};
		}
	}

	/// <summary>
	/// Reads one entry of a batch's <c>responses</c> array — core's envelope of
	/// <c>{ body, status, headers }</c> — into a <see cref="BatchItemResponse"/>.
	/// </summary>
	private BatchItemResponse? ParseBatchItem(JsonElement item, Type dataType)
	{
		if (item.ValueKind != JsonValueKind.Object)
			return null;

		var status = item.TryGetProperty("status", out var statusElement) && statusElement.TryGetInt32(out var parsedStatus)
			? parsedStatus
			: 0;

		var rateLimit = item.TryGetProperty("headers", out var headers) && headers.ValueKind == JsonValueKind.Object
			? ReadBatchRateLimit(headers)
			: null;

		if (!item.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Object)
		{
			return new BatchItemResponse
			{
				Success = false,
				StatusCode = status,
				RateLimit = rateLimit,
				Error = new ApiError
				{
					Code = "unexpected_response",
					Message = $"Batched request returned HTTP {status} without a JSON object body"
				}
			};
		}

		var success = body.TryGetProperty("success", out var successElement)
			&& successElement.ValueKind == JsonValueKind.True;

		if (!success)
		{
			return new BatchItemResponse
			{
				Success = false,
				StatusCode = status,
				RateLimit = rateLimit,
				Error = ReadError(body) ?? new ApiError { Code = "unknown_error", Message = $"HTTP {status}" }
			};
		}

		var data = body.TryGetProperty("data", out var dataElement) && dataElement.ValueKind != JsonValueKind.Null
			? dataElement.Deserialize(dataType, _jsonOptions)
			: null;

		return new BatchItemResponse
		{
			Success = true,
			Data = data,
			StatusCode = status,
			RateLimit = rateLimit
		};
	}

	/// <summary>
	/// Reads an error from either shape the server uses: Integrity's own
	/// <c>{ success, error: { code, message } }</c>, or WordPress's
	/// <c>{ code, message, data }</c> — which is what a permission refusal and
	/// any error raised by core inside a batch look like.
	/// </summary>
	private static ApiError? ReadError(JsonElement body)
	{
		if (body.ValueKind != JsonValueKind.Object)
			return null;

		var source = body.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object
			? error
			: body;

		var code = ReadString(source, "code");
		var message = ReadString(source, "message");

		if (code is null && message is null)
			return null;

		return new ApiError { Code = code ?? "unknown_error", Message = message ?? string.Empty };
	}

	private static string? ReadString(JsonElement element, string propertyName)
	{
		return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
			? value.GetString()
			: null;
	}

	/// <summary>
	/// Reads the rate-limit headers carried in a batch entry. Core serializes a
	/// sub-response's headers as a JSON object whose values may be numbers,
	/// strings or arrays, so each is read leniently.
	/// </summary>
	private static RateLimitInfo? ReadBatchRateLimit(JsonElement headers)
	{
		long? limit = null;
		long? remaining = null;
		long? reset = null;

		foreach (var header in headers.EnumerateObject())
		{
			if (string.Equals(header.Name, "X-RateLimit-Limit", StringComparison.OrdinalIgnoreCase))
				limit = ReadHeaderNumber(header.Value);
			else if (string.Equals(header.Name, "X-RateLimit-Remaining", StringComparison.OrdinalIgnoreCase))
				remaining = ReadHeaderNumber(header.Value);
			else if (string.Equals(header.Name, "X-RateLimit-Reset", StringComparison.OrdinalIgnoreCase))
				reset = ReadHeaderNumber(header.Value);
		}

		if (limit is null)
			return null;

		return new RateLimitInfo
		{
			Limit = (int)limit.Value,
			Remaining = (int)(remaining ?? 0),
			Reset = reset ?? 0
		};
	}

	private static long? ReadHeaderNumber(JsonElement value)
	{
		switch (value.ValueKind)
		{
			case JsonValueKind.Number:
				return value.TryGetInt64(out var number) ? number : null;
			case JsonValueKind.String:
				return long.TryParse(value.GetString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
					? parsed
					: null;
			case JsonValueKind.Array:
				return value.GetArrayLength() > 0 ? ReadHeaderNumber(value[0]) : null;
			default:
				return null;
		}
	}

	/// <summary>
	/// Stamps Authorization, X-API-Key, Accept, and User-Agent headers onto the
	/// given request. Called from every request factory so that every outgoing
	/// request carries the correct headers regardless of HttpClient
	/// default-header state — this means UnityRestSharp can be constructed
	/// repeatedly against a shared HttpClient without any header accumulation.
	/// </summary>
	private HttpRequestMessage ApplyRequestHeaders(HttpRequestMessage request)
	{
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);

		// Remove any pre-existing X-API-Key (e.g. from a shared HttpClient) before adding ours.
		request.Headers.Remove("X-API-Key");
		request.Headers.Add("X-API-Key", _apiKey);

		request.Headers.Host = _hostHeader;

		request.Headers.Accept.Clear();
		request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
		request.Headers.UserAgent.Clear();
		request.Headers.UserAgent.Add(new ProductInfoHeaderValue("IntegrityClient", "1.0"));
		return request;
	}

	/// <summary>
	/// Sends an HTTP request with retries for transient failures including:
	/// network exceptions, timeouts, HTTP 5xx, 408, 429, and HTML 403 responses
	/// from an upstream WAF / web server (as opposed to legitimate API JSON 403s).
	/// Uses exponential backoff with jitter, honouring Retry-After when present.
	/// The factory is invoked once per attempt because HttpRequestMessage cannot be reused.
	/// </summary>
	private async Task<HttpResponseMessage> SendWithRetryAsync(
		Func<HttpRequestMessage> requestFactory,
		string method,
		string url,
		CancellationToken cancellationToken)
	{
		Exception? lastException = null;

		for (int attempt = 1; attempt <= MaxRetryAttempts; attempt++)
		{
			HttpResponseMessage? response = null;
			bool shouldRetry = false;
			TimeSpan? retryAfter = null;
			string retryReason = string.Empty;

			_logger.LogDebug(
				"{Method} {Url} attempt {Attempt}/{Max} starting",
				method, url, attempt, MaxRetryAttempts);

			try
			{
				var request = requestFactory();
				response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

				int status = (int)response.StatusCode;
				_logger.LogDebug(
					"{Method} {Url} attempt {Attempt}/{Max} received HTTP {StatusCode}",
					method, url, attempt, MaxRetryAttempts, status);

				// 5xx, 408, 429 are always transient.
				if (status >= 500 || status == 408 || status == 429)
				{
					shouldRetry = true;
					retryReason = $"HTTP {status}";
					retryAfter = GetRetryAfter(response);
				}

				// 403 from a WAF / upstream web server typically returns HTML, not JSON.
				// A real API 403 (auth/permission) returns JSON and should NOT be retried.
				else if (status == 403 && IsLikelyWafHtml(response))
				{
					shouldRetry = true;
					retryReason = "HTTP 403 (HTML body — likely WAF)";
					retryAfter = GetRetryAfter(response);

					// Read and log the HTML body so we can diagnose what the WAF is saying.
					// Safe to read here because we're about to dispose the response anyway.
					try
					{
						var htmlBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
						var headers = FormatHeaders(response.Headers);
						var contentHeaders = FormatHeaders(response.Content.Headers);
						_logger.LogWarning(
							"403 HTML response on {Method} {Url} attempt {Attempt}/{Max}. Response headers:\n{Headers}\nContent headers:\n{ContentHeaders}\nBody:\n{Body}",
							method, url, attempt, MaxRetryAttempts, headers, contentHeaders, TruncateForLog(htmlBody));
					}
					catch (Exception bodyEx)
					{
						_logger.LogWarning(bodyEx, "Failed to read 403 HTML body for {Method} {Url}", method, url);
					}
				}

				if (!shouldRetry)
				{
					if (attempt > 1)
					{
						_logger.LogInformation(
							"{Method} {Url} succeeded on attempt {Attempt}/{Max} (HTTP {StatusCode}) after {PriorFailures} prior failure(s)",
							method, url, attempt, MaxRetryAttempts, status, attempt - 1);
					}

					return response;
				}
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				response?.Dispose();
				throw;
			}
			catch (HttpRequestException ex)
			{
				lastException = ex;
				shouldRetry = true;
				retryReason = $"network error: {ex.Message}";
			}
			catch (TaskCanceledException ex)
			{
				// Caller cancellation handled above; this is a request timeout.
				lastException = ex;
				shouldRetry = true;
				retryReason = "request timeout";
			}

			// Out of attempts — throw RestApiRequestFailed so callers can handle retry exhaustion explicitly.
			if (attempt == MaxRetryAttempts)
			{
				int? lastStatus = response != null ? (int)response.StatusCode : null;
				_logger.LogError(lastException,
					"{Method} {Url} giving up after {Attempts} attempts ({Reason})",
					method, url, attempt, retryReason);
				response?.Dispose();
				throw new RestApiRequestFailed(method, url, attempt, lastStatus, retryReason, lastException);
			}

			response?.Dispose();

			var delay = retryAfter ?? ComputeBackoff(attempt);
			_logger.LogWarning(
				"{Method} {Url} attempt {Attempt}/{Max} failed ({Reason}); retrying in {DelayMs}ms",
				method, url, attempt, MaxRetryAttempts, retryReason, (int)delay.TotalMilliseconds);

			try
			{
				await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
				throw;
			}
		}

		// Unreachable — loop either returns or throws.
		throw new RestApiRequestFailed(method, url, MaxRetryAttempts, null, "retry loop exited unexpectedly", lastException);
	}

	// Header names whose VALUES must be redacted in any header dump. Names are
	// matched case-insensitively. Authorization and X-API-Key carry the API
	// credentials we send out; Cookie / Set-Cookie / Proxy-Authorization are
	// included defensively in case the WAF or upstream ever attaches them.
	private static readonly HashSet<string> RedactedHeaderNames = new(StringComparer.OrdinalIgnoreCase)
	{
		"Authorization",
		"X-API-Key",
		"Cookie",
		"Set-Cookie",
		"Proxy-Authorization",
	};

	/// <summary>
	/// Formats a header collection into the same multi-line indented shape used
	/// by the previous inline string.Join calls, but redacts the values of any
	/// header listed in <see cref="RedactedHeaderNames"/>. Returns an empty
	/// string for a null collection so call sites don't need to null-check.
	/// </summary>
	private static string FormatHeaders(System.Net.Http.Headers.HttpHeaders? headers)
	{
		if (headers is null) return string.Empty;
		return string.Join("\n", headers.Select(h =>
		{
			var value = RedactedHeaderNames.Contains(h.Key)
				? "***REDACTED***"
				: string.Join(", ", h.Value);
			return $"  {h.Key}: {value}";
		}));
	}

	// Whether a 403 came from a WAF or upstream web server rather than the API
	// itself. A WAF block page is HTML and is worth retrying; a real API 403 is
	// an auth or permission answer, is JSON, and must not be.
	//
	// A missing Content-Type used to return true, on the reasoning that an
	// absent header is suspicious. That is the expensive way to be wrong: it
	// classified a genuine permission failure served without a Content-Type as
	// a WAF page, so the client retried it five times, with backoff, and wrote
	// its body to the log on every attempt. Fail fast instead — a WAF that
	// serves no Content-Type at all loses one retry it would probably not have
	// been helped by.
	private static bool IsLikelyWafHtml(HttpResponseMessage response)
	{
		var contentType = response.Content.Headers.ContentType?.MediaType;
		if (string.IsNullOrEmpty(contentType)) return false;
		if (contentType.Contains("html", StringComparison.OrdinalIgnoreCase)) return true;
		if (contentType.Contains("json", StringComparison.OrdinalIgnoreCase)) return false;
		return true;
	}

	// Error bodies are logged to diagnose what a WAF or an API is saying, and
	// both can be arbitrarily long. Header redaction keeps credentials out of
	// the log; this keeps the volume down, which matters because the retry path
	// logs the same body once per attempt.
	private const int MaxLoggedBodyChars = 1024;

	private static string TruncateForLog(string body)
	{
		if (string.IsNullOrEmpty(body) || body.Length <= MaxLoggedBodyChars)
		{
			return body;
		}

		return string.Concat(
			body.AsSpan(0, MaxLoggedBodyChars),
			$"… [truncated, {body.Length} chars total]");
	}

	private static TimeSpan? GetRetryAfter(HttpResponseMessage response)
	{
		var ra = response.Headers.RetryAfter;
		if (ra == null) return null;
		if (ra.Delta.HasValue) return ra.Delta.Value;
		if (ra.Date.HasValue)
		{
			var delta = ra.Date.Value - DateTimeOffset.UtcNow;
			if (delta > TimeSpan.Zero) return delta;
		}

		return null;
	}

	private static TimeSpan ComputeBackoff(int attempt)
	{
		// Exponential backoff: 0.5s, 1s, 2s, 4s, 8s — capped — plus 0–250ms jitter.
		var exp = InitialRetryDelay.TotalMilliseconds * Math.Pow(2, attempt - 1);
		var capped = Math.Min(exp, MaxRetryDelay.TotalMilliseconds);

		// Random.Shared rather than a shared instance behind a lock. The old
		// arrangement was correct — every read was inside lock (RetryJitter) —
		// but Random.Shared is thread-safe in its own right, so the lock was
		// buying nothing except contention on the one code path that runs when
		// the server is already struggling.
		var jitter = Random.Shared.Next(0, 250);

		return TimeSpan.FromMilliseconds(capped + jitter);
	}

	private static int GetHeaderInt(HttpResponseMessage response, string headerName)
	{
		if (response.Headers.TryGetValues(headerName, out var values))
		{
			var value = values.FirstOrDefault();
			if (int.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var result))
				return result;
		}

		return 0;
	}

	private static long GetHeaderLong(HttpResponseMessage response, string headerName)
	{
		if (response.Headers.TryGetValues(headerName, out var values))
		{
			var value = values.FirstOrDefault();
			if (long.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var result))
				return result;
		}

		return 0;
	}

	#endregion

	#region IDisposable

	/// <inheritdoc/>
	public void Dispose()
	{
		if (!_disposed)
		{
			if (!_httpClientSupplied) _httpClient.Dispose();
			_disposed = true;
		}
	}

	#endregion
}
