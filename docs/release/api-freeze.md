# v1 API freeze

From `1.0.0-rc.1` the HTTP contract the web app and scripts use is frozen as
**v1**. The contract is the OpenAPI document the API generates, stored with
sorted keys in [`openapi-v1.json`](openapi-v1.json) (the `servers` entry is left
out — it is the address of whoever served it). `/api/info` names the contract a
build serves:

```json
{ "name": "venueflow-api", "version": "1.0.0-rc.1", "apiContract": "v1" }
```

The served document is only mapped in Development (`/openapi/v1.json`); the
snapshot in this folder is the published copy.

## What the freeze means

`Release/ApiContractFreezeTests.cs` builds the document in memory and compares
it with the snapshot on every test run:

| Change | Allowed in v1? | What to do |
|---|---|---|
| New route, new response status, new optional query/header parameter, new schema, new response property | yes | Rerun the tests with `VENUEFLOW_UPDATE_API_SNAPSHOT=1`, commit the new snapshot and list the addition in `CHANGELOG.md`. |
| Summary, description or tag wording | yes | Same as above. |
| Route or method removed, `operationId` renamed | no | — |
| Response status removed, or a response body's schema replaced | no | — |
| Parameter removed, its type changed, or it became required; new required parameter (e.g. a header) | no | — |
| Request body schema replaced or newly required | no | — |
| Schema removed; property removed, retyped, made nullable or made required; a required property made optional; allowed values changed | no | — |

The rules don't look at whether a schema is used for requests or responses, so
they are stricter than strictly needed (dropping an optional request field is
refused too). Breaking changes are refused even with the update variable set —
they need a v2 contract, served beside v1 under `/api/v2/…` until clients move.
`OpenApiContractTests.cs` pins each rule.

Routes stay at `/api/…` without a version segment: the v1 name belongs to the
contract, and moving every route under `/api/v1` now would itself be the first
breaking change.

The freeze covers what OpenAPI can describe. Behaviour behind the routes —
error codes in problem details, idempotency rules, authorization — is pinned by
the endpoint tests and [the authorization matrix](../security/authorization-matrix.md);
`ApiContractFreezeTests` also checks that every route in that matrix is in the
snapshot.
