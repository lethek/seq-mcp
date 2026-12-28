module SeqMcp.Program

open System
open System.Security.Cryptography
open System.Text
open System.Threading.Tasks
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.Http
open Microsoft.Extensions.Configuration
open Microsoft.Extensions.DependencyInjection
open Microsoft.Extensions.Hosting
open Microsoft.Extensions.Logging
open SeqMcp

/// Build the environment registry from configuration and register it with the typed Seq
/// HTTP client. The client carries no base address or default headers, so each request is
/// routed and authenticated per environment. Shared by both the HTTP and stdio hosts.
/// Returns whether the write tools should be registered too.
let private tryConfigureSeq (services: IServiceCollection) (config: IConfiguration) : Result<bool, string> =
    SeqConfig.parse config
    |> Result.bind (fun envs ->
        services.AddSingleton<SeqConfig.SeqEnvironments>(envs) |> ignore
        services.AddHttpClient<SeqClient>() |> ignore
        SeqConfig.allowWrites config)

/// Config errors go to stderr (stdout is the JSON-RPC stream) and exit non-zero before the host is built.
let private failConfig (msg: string) =
    eprintfn "%s" msg
    1

/// stdio transport: the MCP client (e.g. Claude Code) launches this process and speaks
/// JSON-RPC over stdin/stdout. Logs MUST go to stderr so they don't corrupt the protocol
/// stream on stdout.
let private runStdio (args: string[]) =
    let builder = Host.CreateApplicationBuilder(args)

    builder.Logging.AddConsole(fun o -> o.LogToStandardErrorThreshold <- LogLevel.Trace)
    |> ignore

    match tryConfigureSeq builder.Services builder.Configuration with
    | Error msg -> failConfig msg
    | Ok writes ->
        let mcp =
            builder.Services
                .AddMcpServer()
                .WithStdioServerTransport()
                .WithTools<SeqTools>()

        if writes then
            mcp.WithTools<SeqWriteTools>() |> ignore

        builder.Build().Run()
        0

/// True when the Authorization header is "Bearer <expected>". Both sides are hashed first,
/// so the fixed-time comparison doesn't leak the token's length.
let private bearerMatches (expected: string) (header: string) =
    let prefix = "Bearer "
    let hash (s: string) = SHA256.HashData(Encoding.UTF8.GetBytes s)

    not (isNull header)
    && header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
    && CryptographicOperations.FixedTimeEquals(hash (header.Substring(prefix.Length).Trim()), hash expected)

/// Build the HTTP (Streamable HTTP) app: MCP at /mcp behind a shared bearer token
/// (MCP_AUTH_TOKEN), and an unauthenticated /healthz for probes. Fails without a token.
/// Stateless, so no session state is kept between requests.
let buildHttpApp (args: string[]) : Result<WebApplication, string> =
    let builder = WebApplication.CreateBuilder(args)

    match builder.Configuration["MCP_AUTH_TOKEN"] with
    | token when String.IsNullOrWhiteSpace token ->
        Error "MCP_AUTH_TOKEN is required in HTTP mode. Set it to the bearer token clients must send."
    | token ->
        let token = token.Trim()

        tryConfigureSeq builder.Services builder.Configuration
        |> Result.map (fun writes ->
            let mcp =
                builder.Services
                    .AddMcpServer()
                    .WithHttpTransport(fun o -> o.Stateless <- true)
                    .WithTools<SeqTools>()

            if writes then
                mcp.WithTools<SeqWriteTools>() |> ignore

            let app = builder.Build()

            app.Use(
                Func<HttpContext, RequestDelegate, Task>(fun ctx next ->
                    if ctx.Request.Path = PathString "/healthz"
                       || bearerMatches token (string ctx.Request.Headers.Authorization) then
                        next.Invoke ctx
                    else
                        ctx.Response.StatusCode <- StatusCodes.Status401Unauthorized
                        ctx.Response.Headers.WWWAuthenticate <- "Bearer"
                        Task.CompletedTask)
            )
            |> ignore

            app.MapGet("/healthz", Func<string>(fun () -> "ok")) |> ignore
            app.MapMcp("/mcp") |> ignore
            app)

/// HTTP transport: long-running server the MCP client connects to by URL.
let private runHttp (args: string[]) =
    match buildHttpApp args with
    | Error msg -> failConfig msg
    | Ok app ->
        // Default the listen address to :5250 for local/dev use; respect an explicit
        // ASPNETCORE_URLS when the host sets one.
        match Environment.GetEnvironmentVariable "ASPNETCORE_URLS" with
        | null
        | "" -> app.Run "http://localhost:5250"
        | _ -> app.Run()

        0

[<EntryPoint>]
let main args =
    // Transport selection:
    //   --stdio  → MCP over stdio (for `claude mcp add ... -- seq-mcp --stdio`)
    //   --http   → MCP over HTTP (for Claude Desktop and other URL clients)
    //   neither  → run as a CLI (see Cli.specs / `seq-mcp --help`)
    if Array.contains "--stdio" args then runStdio args
    elif Array.contains "--http" args then runHttp args
    else Cli.run args
