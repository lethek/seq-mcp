module SeqMcp.Tests.HttpTests

open System
open System.Net
open System.Net.Http
open System.Text
open System.Threading.Tasks
open Microsoft.AspNetCore.Builder
open Xunit
open SeqMcp

let private token = "test-token"

let private args (authToken: string option) =
    [| yield "--Seq:ServerUrl=http://seq.invalid"
       match authToken with
       | Some t -> yield $"--MCP_AUTH_TOKEN={t}"
       | None -> yield "--MCP_AUTH_TOKEN=" |] // overrides any MCP_AUTH_TOKEN in the test's environment

/// Start the HTTP app on a free loopback port, run the test against its base URL, then stop it.
let private withServer (test: HttpClient -> Task) : Task =
    task {
        let app =
            match Program.buildHttpApp (args (Some token)) with
            | Ok app -> app
            | Error msg -> failwith msg

        app.Urls.Add "http://127.0.0.1:0"
        do! app.StartAsync()

        try
            use client = new HttpClient(BaseAddress = Uri(Seq.head app.Urls), Timeout = TimeSpan.FromSeconds 10.0)
            do! test client
        finally
            app.StopAsync().Wait(TimeSpan.FromSeconds 10.0) |> ignore
            (app :> IAsyncDisposable).DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds 10.0) |> ignore
    }

let private initialize (authorization: string option) =
    let body =
        """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}"""

    let request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
    request.Content <- new StringContent(body, Encoding.UTF8, "application/json")
    request.Headers.Accept.ParseAdd "application/json, text/event-stream"

    authorization
    |> Option.iter (fun a -> request.Headers.TryAddWithoutValidation("Authorization", a) |> ignore)

    request

[<Fact>]
let ``startup fails without MCP_AUTH_TOKEN`` () =
    match Program.buildHttpApp (args None) with
    | Error msg -> Assert.Contains("MCP_AUTH_TOKEN", msg)
    | Ok _ -> failwith "expected startup to fail without a token"

[<Fact>]
let ``startup fails with a blank MCP_AUTH_TOKEN`` () =
    match Program.buildHttpApp (args (Some " ")) with
    | Error msg -> Assert.Contains("MCP_AUTH_TOKEN", msg)
    | Ok _ -> failwith "expected startup to fail with a blank token"

[<Fact>]
let ``mcp without a token is 401`` () =
    withServer (fun client ->
        task {
            let! response = client.SendAsync(initialize None)
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode)
            Assert.Equal("Bearer", string response.Headers.WwwAuthenticate)
        })

[<Fact>]
let ``mcp with a wrong token is 401`` () =
    withServer (fun client ->
        task {
            let! response = client.SendAsync(initialize (Some "Bearer wrong-token"))
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode)
        })

[<Fact>]
let ``mcp with the token but not as a bearer scheme is 401`` () =
    withServer (fun client ->
        task {
            let! response = client.SendAsync(initialize (Some token))
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode)
        })

[<Fact>]
let ``extra spaces after Bearer are accepted`` () =
    withServer (fun client ->
        task {
            let! response = client.SendAsync(initialize (Some $"Bearer   {token}"))
            Assert.Equal(HttpStatusCode.OK, response.StatusCode)
        })

[<Fact>]
let ``mcp with the correct token initializes`` () =
    withServer (fun client ->
        task {
            let! response = client.SendAsync(initialize (Some $"Bearer {token}"))
            let! body = response.Content.ReadAsStringAsync()
            Assert.Equal(HttpStatusCode.OK, response.StatusCode)
            Assert.Contains("\"serverInfo\"", body)
        })

[<Fact>]
let ``healthz answers without a token`` () =
    withServer (fun client ->
        task {
            let! response = client.GetAsync "/healthz"
            Assert.Equal(HttpStatusCode.OK, response.StatusCode)
        })

[<Fact>]
let ``mcp is no longer served at the root`` () =
    withServer (fun client ->
        task {
            let request = initialize (Some $"Bearer {token}")
            request.RequestUri <- Uri("/", UriKind.Relative)
            let! response = client.SendAsync request
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode)
        })

/// The tool names a server started with these extra args offers.
let private toolList (extra: string[]) =
    task {
        let app =
            match Program.buildHttpApp (Array.append (args (Some token)) extra) with
            | Ok app -> app
            | Error msg -> failwith msg

        app.Urls.Add "http://127.0.0.1:0"
        do! app.StartAsync()

        try
            use client = new HttpClient(BaseAddress = Uri(Seq.head app.Urls), Timeout = TimeSpan.FromSeconds 10.0)
            let request = initialize (Some $"Bearer {token}")

            request.Content <-
                new StringContent("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""", Encoding.UTF8, "application/json")

            let! response = client.SendAsync request
            return! response.Content.ReadAsStringAsync()
        finally
            app.StopAsync().Wait(TimeSpan.FromSeconds 10.0) |> ignore
            (app :> IAsyncDisposable).DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds 10.0) |> ignore
    }

let private writeToolNames =
    [ "list_entities"; "get_entity"; "create_entity"; "update_entity"; "delete_entity"; "set_alert_enabled" ]

[<Fact>]
let ``write tools are not offered by default`` () : Task =
    task {
        let! body = toolList [| "--Seq:AllowWrites=" |]
        Assert.Contains("\"seq_query\"", body)

        for name in writeToolNames do
            Assert.DoesNotContain($"\"{name}\"", body)
    }

[<Fact>]
let ``write tools are offered when writes are allowed`` () : Task =
    task {
        let! body = toolList [| "--Seq:AllowWrites=true" |]

        for name in writeToolNames do
            Assert.Contains($"\"{name}\"", body)
    }

[<Fact>]
let ``startup fails on an unrecognised AllowWrites value`` () =
    match Program.buildHttpApp (Array.append (args (Some token)) [| "--Seq:AllowWrites=yes" |]) with
    | Error msg -> Assert.Contains("SEQ__ALLOWWRITES", msg)
    | Ok _ -> failwith "expected startup to fail"
