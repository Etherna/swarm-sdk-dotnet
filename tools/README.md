# Use client generation tool

NSwag doesn't support multiple OpenAPI configuration files. They need to be merged into a single `bee-openapi.yaml`.

We are using `redocly` (https://github.com/Redocly/redocly-cli) to **bundle** the files:

```shell
npx @redocly/cli bundle ./bee-openapi/Swarm.yaml -o bee-openapi.yaml
```

Do **not** use a tool that *dereferences* (fully inlines) the spec, such as the
previously used `speccy resolve`. Dereferencing flattens every `$ref` and drops the
`components/schemas` section, so NSwag emits one anonymous class per occurrence
(hundreds of duplicated `ResponseN` types). `redocly bundle` merges the files into one
document while preserving `components` and the internal `$ref`s, so NSwag generates a
single, unified named DTO per schema (e.g. `ReferenceResponse`, `NewTagResponse`).

How to version bee-openapi/*.yaml:  
- copy *.yaml from official https://github.com/ethersphere/bee/tree/master/openapi in tools/original-open-api  
- merge tools/original-open-api in the new working branch
- update definition as required

# Use Nswag

Use Nswag to generate client code. Use NSwagStudio for Windows, or NSwag Cli with others.

NSwag Cli:

```shell
nswag run bee-api.nswag
nswag run beehive-api.nswag
```

# Re-apply the manual edits

`nswag run` overwrites `BeeGeneratedClient.cs` and `BeehiveGeneratedClient.cs`, and the checked-in files carry a few
edits the generator doesn't write. Re-apply them after every regeneration:

- the Native AOT fixes, in both clients: see "Constraint 3" of [docs/NativeAot.md](../docs/NativeAot.md);
- the edits listed here.

In `Clients/Bee/BeeGeneratedClient.cs`:

1. **`BzzGetAsync` and `BzzHeadAsync` of `bzz/{address}/{path}`** append the path as `path.TrimStart('/')`, where NSwag
   writes `Uri.EscapeDataString(…)`. The path has its own separators and opens with one: escaped,
   `/dir/page.html` is asked as `bzz/{address}/%2Fdir%2Fpage.html`.
2. **`BzzPostAsync`** sets the content type on the body,
   `MediaTypeHeaderValue.Parse(content_Type ?? "application/octet-stream")`, where NSwag writes a fixed
   `application/octet-stream` and adds `content_Type` to the headers of the request. `HttpClient` doesn't accept a
   content header there, so every upload would be sent as `application/octet-stream`, the tar of a directory included.

In `Clients/Beehive/BeehiveGeneratedClient.cs`:

3. **`BzzGetAsync` and `BzzHeadAsync` of `bzz/{address}`** append the address as `address.TrimStart('/')`, where NSwag
   writes `Uri.EscapeDataString(…)`. The address is a reference with its path: escaped, it is asked as
   `bzz/{reference}%2Fdir%2Fpage.html`.
4. **`BzzPostAsync`**, in the interface and in the class, has no `name` parameter: the query takes `body.FileName`, and
   the content type is `body.ContentType ?? "application/octet-stream"`. As NSwag writes it, the file name of the body is
   never sent, and an upload without a content type throws a `FormatException`.
5. **`PostageBatchDto.Utilization`** is a `uint`, as the `uint32` of the definition, where NSwag writes an `int`.
   Without it `SwarmClient` doesn't compile.

The paths of 1 and 3 are sent as the caller gives them, so a `?` or a `#` of a file name must come already escaped.

Only the last edit breaks the build when it is lost, and no test fails for the others: read `git diff` on the two files
after `nswag run`. With the same definition and the same NSwag version (it is in the header of the files), the diff is
exactly the Native AOT fixes plus this list. When an edit is added, removed or changed, update the list with it; and
before adding one, check that it can't live in `SwarmClient`, where a regeneration doesn't reach it.
