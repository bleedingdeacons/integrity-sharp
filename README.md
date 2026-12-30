# Integrity C# Client (`integrity-sharp`)

[![CI](https://github.com/bleedingdeacons/integrity-sharp/actions/workflows/ci.yml/badge.svg)](https://github.com/bleedingdeacons/integrity-sharp/actions/workflows/ci.yml)
[![Semgrep](https://github.com/bleedingdeacons/integrity-sharp/actions/workflows/semgrep.yml/badge.svg?branch=main)](https://github.com/bleedingdeacons/integrity-sharp/actions/workflows/semgrep.yml)
[![Coverage Status](https://coveralls.io/repos/github/bleedingdeacons/integrity-sharp/badge.svg?branch=main)](https://coveralls.io/github/bleedingdeacons/integrity-sharp?branch=main)

A C# client library for the [Integrity](https://github.com/bleedingdeacons/integrity)
WordPress REST API — secure, authenticated access to Unity intergroup Groups,
Meetings and member data.

This repository was extracted from `integrity/client/sharp/` so the client can
be versioned, built and packaged independently of the WordPress plugin.

## Projects

| Project | Target | Purpose |
| --- | --- | --- |
| `TheBleedingDeacons.Unity.Client` | net9.0 | The client (`UnityRestSharp`). Packaged as **`Integrity.Client`**. |
| `TheBleedingDeacons.Unity.Models` | net9.0 | Request/response models (Group, Meeting, Member, GDPR, …). Ships bundled inside `Integrity.Client`. |
| `TheBleedingDeacons.Unity.Tests`  | net10.0 | xUnit v3 unit tests (Microsoft.Testing.Platform). |
| `example/Integrity-cli`           | net10.0 | Runnable example console app. |

## Installing

Releases are published to **GitHub Packages** as `Integrity.Client`. The
`TheBleedingDeacons.Unity.Models` assembly ships bundled inside that package, so
it is the only reference you need.

GitHub Packages requires authentication even for public repositories. Create a
[classic personal access token](https://github.com/settings/tokens) with the
`read:packages` scope, then add a `nuget.config` next to your solution:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <add key="bleedingdeacons" value="https://nuget.pkg.github.com/bleedingdeacons/index.json" />
  </packageSources>
  <packageSourceCredentials>
    <bleedingdeacons>
      <add key="Username" value="YOUR_GITHUB_USERNAME" />
      <add key="ClearTextPassword" value="%GITHUB_PACKAGES_TOKEN%" />
    </bleedingdeacons>
  </packageSourceCredentials>
</configuration>
```

Keep the token in the `GITHUB_PACKAGES_TOKEN` environment variable rather than in
the file, and don't commit a `nuget.config` containing a literal token. Then:

```bash
dotnet add package Integrity.Client
```

Alternatively, every release also attaches the `.nupkg` to its
[GitHub Release](https://github.com/bleedingdeacons/integrity-sharp/releases).
Download it into a folder and add that folder as a package source — no token
required.

## Interfaces

`UnityRestSharp` does everything. Code that uses only part of it can ask for that
part, and be tested with a small fake:

| Interface | For |
| --- | --- |
| `IUnityReader` | Reading the lists a local copy is filled from |
| `IMemberWriter` | Creating and changing members, and recording consent |
| `IAttendanceWriter` | Registering groups and officers at an intergroup meeting |
| `IUnityWriter` | Both writers as one, so that everything goes to the same site |

## Releasing

`ci.yml` runs on every push and PR to `main`. `release.yml` runs on a version tag:
it repeats the full CI gate (build, `dotnet format`, analyzers, tests) and
publishes only if all of it passes.

```powershell
./scripts/release.ps1 1.10.4
```

That bumps `<Version>` in the client csproj, commits it as `release: v1.10.4`,
tags, and pushes both — the tag push is what starts the workflow. It refuses to
run unless the working tree is clean, `HEAD` is `main` and in sync with `origin`,
and the tag doesn't already exist, since a published version can never be reused.
Add `-WhatIf` to see what it would do without touching anything.

The csproj therefore carries the *last released* version between releases; the
script moves it as part of the release commit. Doing it by hand is equivalent:

```bash
git tag v1.10.4 && git push origin v1.10.4
```

The tag drives the package version (`v1.10.4` → `1.10.4`), overriding `<Version>`
in the csproj, so a tag and a published package can never disagree. Tags with a
prerelease suffix (`v1.11.0-rc.1`) are marked as prereleases. Nothing publishes
from a plain push to `main`.

Publishing requires a repository secret named **`PACKAGES_TOKEN`** — a classic
PAT with the `repo` and `write:packages` scopes. The built-in `GITHUB_TOKEN`
cannot be used: the `bleedingdeacons` organization disables write permissions for
workflow tokens, which overrides the `permissions:` block in the workflow, so
both the package push and the release creation would fail with `403`. The
workflow checks the secret is present before running the build gate.

| Secret | Scope | Used for | On expiry |
| --- | --- | --- | --- |
| `PACKAGES_TOKEN` | `repo`, `write:packages` | Pushing the package and creating the Release | The release run fails within seconds at *Check publishing credentials* |

Consumers need their own **read-only** token (`read:packages`) — see
[Installing](#installing). Don't hand out `PACKAGES_TOKEN`; it can publish.
[register](https://github.com/bleedingdeacons/register) holds one as
`PACKAGES_READ_TOKEN`.

## Usage

```csharp
using TheBleedingDeacons.Unity.Client;

using var client = new UnityRestSharp("https://your-site.example/", "int_your_api_key");

var health = await client.CheckHealthAsync();
Console.WriteLine($"Unity available: {health?.UnityAvailable}");

var groups = await client.GetGroupsAsync(expandMeetings: true);
if (groups.Success && groups.Data != null)
{
    foreach (var group in groups.Data)
        Console.WriteLine($"{group.Title} — {group.Meetings.Count} meetings");
}
```

The constructor also accepts an optional `HttpClient` and
`ILogger<UnityRestSharp>` for custom transport and logging.

### Batching writes

The write calls (member create / update / compliance and the intergroup
register / unregister calls) can be sent together in one HTTP call through
WordPress core's `/wp-json/batch/v1`. Requires the Integrity plugin's batch
support (2.1+); batches of more than 25 requests need 2.2+, which raises core's
limit to 256.

```csharp
var result = await client.CreateBatch()
    .UpdateMember(5, new UpdateMemberRequest { MobileNumber = "07700 900123" })
    .RegisterGroup(7, groupId: 12, memberId: 0, gsrName: "John D.")
    .RegisterOfficer(7, officerId: 3, positionName: "Chair", officerName: "Ann B.")
    .SendAsync(cancellationToken);

foreach (var (index, failed) in result.Failures())
    Console.WriteLine($"Request {index}: {failed.Error?.Code} — {failed.Error?.Message}");

var member = result.Responses[0]?.DataAs<Member>();
```

- `Responses` holds one `BatchItemResponse` per request, in queue order, with
  its own status, error, rate limit and typed `Data`.
- `CreateBatch(requireAllValid: true)` runs nothing unless every request passes
  the server's validation; `ValidationFailed` is then true and only the failing
  requests carry a response.
- A batch holds at most 256 requests (the limit Integrity sets on the site);
  queueing past it throws `InvalidOperationException`. Pass `maxSize:` if the
  site overrides that limit.
- Reads (`GET`) can't be batched — WordPress core doesn't allow it.
- The client retries a whole batch on transient failures, so a batch may run
  more than once. Updates, compliance records and registrations give the same
  result when repeated; a create does not, unless it carries a
  `ClientReference` (below).

### Repeating a create safely

Set `CreateMemberRequest.ClientReference` to a `Guid` generated once, when the
new member is first recorded, and send the same value on every attempt. A
server that has already created a member under that reference returns it
(HTTP 200) instead of creating another, so a retry after a lost response
can't duplicate the member. If another copy of the same create is still
running on the server, the call fails with HTTP 409 `create_in_progress`;
try again shortly. Requires the Integrity plugin 2.3+; older servers ignore the
field.

```csharp
var request = new CreateMemberRequest
{
    AnonymousName = "Fay H.",
    ClientReference = member.ClientReference, // stored when the member was entered
};
```

## Build & test

```bash
# Build the library
dotnet build TheBleedingDeacons.Unity.Client.sln -c Release

# Run the tests
dotnet test --project TheBleedingDeacons.Unity.Tests/TheBleedingDeacons.Unity.Tests.csproj

# Build & run the example CLI
dotnet run --project example/Integrity-cli/Integrity-cli.csproj
```

### The API contract

`TheBleedingDeacons.Unity.Tests/Fixtures` holds one JSON file per request: the
request, and Integrity's whole answer. The files are copied from
`tests/fixtures/contract` in the
[plugin](https://github.com/bleedingdeacons/integrity), whose own tests compare
them with what its controllers send. `ContractTests` checks that the client
sends each request, and that every field of the answer is read. Where the
models and the answers differ today is listed in the test, so a new difference
fails, and so does fixing an old one without taking it off the list.

Do not edit the files here: change them in the plugin and copy the folder over.
One test compares the two copies. It needs the plugin checked out beside this
repository (`../integrity`), so it is skipped in CI.

## License

MIT © The Bleeding Deacons
