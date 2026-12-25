module SeqMcp.Tests.ToolsTests

open System.Net
open System.Net.Http
open System.Threading
open System.Threading.Tasks
open Xunit
open SeqMcp
open SeqMcp.SeqConfig

type private RecordingHandler() =
    inherit HttpMessageHandler()
    member val Hosts: string list = [] with get, set

    override this.SendAsync(request: HttpRequestMessage, _: CancellationToken) : Task<HttpResponseMessage> =
        this.Hosts <- this.Hosts @ [ request.RequestUri.Host ]

        let response = new HttpResponseMessage(HttpStatusCode.OK)
        response.Content <- new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
        Task.FromResult response

let private envs =
    let make name url =
        { Name = name
          ServerUrl = url
          ApiKey = None }

    { ByName =
        Map.ofList
            [ "prod", make "prod" "http://prod.seq"
              "local", make "local" "http://local.seq" ]
      Default = "prod" }

let private seqQuery (environment: string) =
    let handler = new RecordingHandler()
    let tools = SeqTools(new SeqClient(new HttpClient(handler)), envs)
    let text = tools.SeqQuery("select 1", null, null, null, environment).GetAwaiter().GetResult()
    handler.Hosts, text

[<Fact>]
let ``no environment routes to the default`` () =
    Assert.Equal<string list>([ "prod.seq" ], fst (seqQuery null))

[<Fact>]
let ``named environment routes to that environment`` () =
    Assert.Equal<string list>([ "local.seq" ], fst (seqQuery "local"))

[<Fact>]
let ``environment name is case-insensitive`` () =
    Assert.Equal<string list>([ "local.seq" ], fst (seqQuery "LOCAL"))

[<Fact>]
let ``unknown environment returns the error text without calling Seq`` () =
    let hosts, text = seqQuery "stage"
    Assert.Empty hosts
    Assert.Contains("Unknown environment 'stage'", text)

/// Records each request's query string and answers with an empty event list.
type private QueryRecordingHandler() =
    inherit HttpMessageHandler()
    member val Queries: string list = [] with get, set

    override this.SendAsync(request: HttpRequestMessage, _: CancellationToken) : Task<HttpResponseMessage> =
        this.Queries <- this.Queries @ [ System.Uri.UnescapeDataString request.RequestUri.Query ]

        let response = new HttpResponseMessage(HttpStatusCode.OK)
        response.Content <- new StringContent("[]", System.Text.Encoding.UTF8, "application/json")
        Task.FromResult response

let private searchQuery (from: string) (``to``: string) =
    let handler = new QueryRecordingHandler()
    let tools = SeqTools(new SeqClient(new HttpClient(handler)), envs)
    tools.SearchEvents("@Level = 'Error'", 10, from, ``to``, null, null).GetAwaiter().GetResult() |> ignore
    List.exactlyOne handler.Queries

/// Pull a DateTime query parameter (e.g. fromDateUtc) out of a recorded query string.
let private dateParam (name: string) (query: string) =
    query.TrimStart('?').Split('&')
    |> Array.pick (fun kv ->
        match kv.Split('=', 2) with
        | [| k; v |] when k = name -> Some(System.DateTime.Parse(v, null, System.Globalization.DateTimeStyles.RoundtripKind))
        | _ -> None)

[<Fact>]
let ``search_events passes an explicit from/to to Seq`` () =
    let query = searchQuery "2026-01-02T03:04:05Z" "2026-01-03T00:00:00Z"
    Assert.Equal(System.DateTime(2026, 1, 2, 3, 4, 5, System.DateTimeKind.Utc), dateParam "fromDateUtc" query)
    Assert.Equal(System.DateTime(2026, 1, 3, 0, 0, 0, System.DateTimeKind.Utc), dateParam "toDateUtc" query)

[<Fact>]
let ``search_events defaults to the last 24 hours`` () =
    let before = System.DateTime.UtcNow
    let query = searchQuery null null
    let after = System.DateTime.UtcNow
    let from = dateParam "fromDateUtc" query
    let ``to`` = dateParam "toDateUtc" query
    Assert.InRange(``to``, before, after)
    Assert.InRange(from, before.AddHours -24.0, after.AddHours -24.0)

[<Fact>]
let ``search_events with only 'to' takes the 24 hours before it`` () =
    let query = searchQuery null "2026-01-03T00:00:00Z"
    Assert.Equal(System.DateTime(2026, 1, 2, 0, 0, 0, System.DateTimeKind.Utc), dateParam "fromDateUtc" query)
    Assert.Equal(System.DateTime(2026, 1, 3, 0, 0, 0, System.DateTimeKind.Utc), dateParam "toDateUtc" query)

[<Fact>]
let ``seq_query with only 'to' takes the 24 hours before it`` () =
    let handler = new QueryRecordingHandler()
    let tools = SeqTools(new SeqClient(new HttpClient(handler)), envs)
    tools.SeqQuery("select 1", null, "2026-01-03T00:00:00Z", null, null).GetAwaiter().GetResult() |> ignore
    let query = List.exactlyOne handler.Queries
    Assert.Equal(System.DateTime(2026, 1, 2, 0, 0, 0, System.DateTimeKind.Utc), dateParam "rangeStartUtc" query)

[<Fact>]
let ``search_events rejects an unparseable 'from' without calling Seq`` () =
    let handler = new QueryRecordingHandler()
    let tools = SeqTools(new SeqClient(new HttpClient(handler)), envs)
    let text = tools.SearchEvents("x", 10, "last tuesday", null, null, null).GetAwaiter().GetResult()
    Assert.Empty handler.Queries
    Assert.Contains("Invalid 'from' value 'last tuesday'", text)
