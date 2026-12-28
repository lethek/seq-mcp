module SeqMcp.Tests.WriteTests

open System.Net
open System.Net.Http
open System.Text
open System.Threading
open System.Threading.Tasks
open Xunit
open SeqMcp
open SeqMcp.SeqConfig

/// Records each request as "METHOD /path body" and answers with a fixed JSON body.
type private Recorder(reply: string) =
    inherit HttpMessageHandler()
    member val Requests: string list = [] with get, set

    override this.SendAsync(request: HttpRequestMessage, _: CancellationToken) : Task<HttpResponseMessage> =
        task {
            let! body =
                match request.Content with
                | null -> Task.FromResult ""
                | content -> content.ReadAsStringAsync()

            this.Requests <- this.Requests @ [ $"{request.Method} {request.RequestUri.AbsolutePath} {body}".Trim() ]
            let response = new HttpResponseMessage(HttpStatusCode.OK)
            response.Content <- new StringContent(reply, Encoding.UTF8, "application/json")
            return response
        }

let private envs =
    { ByName = Map.ofList [ "prod", { Name = "prod"; ServerUrl = "http://prod.seq"; ApiKey = None } ]
      Default = "prod" }

let private run (reply: string) (call: SeqWriteTools -> Task<string>) =
    let handler = new Recorder(reply)
    let tools = SeqWriteTools(new SeqClient(new HttpClient(handler)), envs)
    let text = (call tools).GetAwaiter().GetResult()
    handler.Requests, text

[<Fact>]
let ``create posts the JSON to the kind's collection and reports the new id`` () =
    let requests, text = run """{"Id":"sqlquery-7"}""" (fun t -> t.CreateEntity("query", """{"Title":"a"}""", null))
    Assert.Equal<string list>([ """POST /api/sqlqueries {"Title":"a"}""" ], requests)
    Assert.Equal("Created query sqlquery-7", text)

[<Fact>]
let ``update puts the JSON to the item`` () =
    let requests, _ = run "{}" (fun t -> t.UpdateEntity("dashboard", "dashboard-1", """{"Title":"a"}""", null))
    Assert.Equal<string list>([ """PUT /api/dashboards/dashboard-1 {"Title":"a"}""" ], requests)

[<Fact>]
let ``delete sends DELETE to the item`` () =
    let requests, text = run "" (fun t -> t.DeleteEntity("Signal", "signal-1", null))
    Assert.Equal<string list>([ "DELETE /api/signals/signal-1" ], requests)
    Assert.Equal("Deleted Signal signal-1", text)

[<Fact>]
let ``disabling an alert changes only IsDisabled`` () =
    let requests, _ =
        run """{"Id":"alert-1","Title":"a","IsDisabled":false}""" (fun t -> t.SetAlertEnabled("alert-1", false, null))

    Assert.Equal<string list>(
        [ "GET /api/alerts/alert-1"
          """PUT /api/alerts/alert-1 {"Id":"alert-1","Title":"a","IsDisabled":true}""" ],
        requests
    )

[<Fact>]
let ``kinds outside the list are refused without calling Seq`` () =
    let requests, text = run "{}" (fun t -> t.DeleteEntity("apikey", "apikey-1", null))
    Assert.Empty requests
    Assert.Contains("Unknown kind 'apikey'", text)

[<Fact>]
let ``list renders id and title, filtered by substring`` () =
    let _, text =
        run """[{"Id":"signal-1","Title":"Errors"},{"Id":"signal-2","Title":"Spans"}]""" (fun t ->
            t.ListEntities("signal", "err", null))

    Assert.Equal("signal-1 · Errors", text)
