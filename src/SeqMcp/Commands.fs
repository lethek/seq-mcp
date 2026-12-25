/// Shared command core: the actual work behind each capability, owned by neither
/// transport. Both the MCP tools (Tools.fs) and the CLI (Cli.fs) call these,
/// so behaviour and defaults stay identical across front-ends.
///
/// Every command takes the environment registry and a requested environment name
/// (blank selects the configured default), resolves it once here, and runs against
/// the chosen Seq. An unknown environment becomes the command's text, not an exception.
module SeqMcp.Commands

open System
open System.Globalization
open System.Threading.Tasks
open SeqMcp.SeqConfig

/// Parse an optional ISO-8601 bound. Blank is None; text that doesn't parse throws,
/// so a typo fails the command instead of silently falling back to the default window.
let private parseDate (name: string) (s: string) =
    if String.IsNullOrWhiteSpace s then
        None
    else
        match
            DateTime.TryParse(
                s,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal ||| DateTimeStyles.AdjustToUniversal
            )
        with
        | true, dt -> Some dt
        | _ -> failwith $"Invalid '{name}' value '{s}'. Use an ISO-8601 UTC time, e.g. 2026-01-02T03:04:05Z."

/// The [from, to] window: 'to' defaults to now, and 'from' to 24 hours before 'to'.
let private window (from: string) (to_: string) =
    let rangeEnd = parseDate "to" to_ |> Option.defaultValue DateTime.UtcNow
    let rangeStart = parseDate "from" from |> Option.defaultValue (rangeEnd.AddHours(-24.0))
    rangeStart, rangeEnd

let private optional (s: string) =
    if String.IsNullOrWhiteSpace s then None else Some s

/// Resolve the requested environment (blank → default), then run the call against it.
/// An unknown environment faults the task so each front-end surfaces it the way it
/// surfaces any other failure: the MCP tools as "Error: ..." text, the CLI on stderr
/// with a non-zero exit code.
let private inEnvironment (envs: SeqEnvironments) (environment: string) (call: SeqEnvironment -> Task<string>) : Task<string> =
    match resolve envs (optional environment) with
    | Ok env -> call env
    | Error msg -> Task.FromException<string>(System.Exception msg)

/// Run a Seq SQL query. Time window defaults to the 24 hours before 'to' (now);
/// pass ISO-8601 UTC 'from'/'to' to override. Optionally scope to a saved signal id.
let query (client: SeqClient) (envs: SeqEnvironments) (environment: string) (sql: string) (from: string) (to_: string) (signal: string) : Task<string> =
    inEnvironment envs environment (fun env ->
        task {
            let rangeStart, rangeEnd = window from to_
            let! r = client.QueryAsync(env, sql, optional signal, Some rangeStart, Some rangeEnd)
            return Render.result r
        })

/// Most recent Error and Fatal events (up to 20), newest first. Defaults to the
/// last 30 minutes.
let recentErrors (client: SeqClient) (envs: SeqEnvironments) (environment: string) (minutes: int) : Task<string> =
    inEnvironment envs environment (fun env ->
        task {
            let minutes = if minutes <= 0 then 30 else minutes
            let rangeStart = DateTime.UtcNow.AddMinutes(float -minutes)

            let! events =
                client.EventsAsync(env, "@Level = 'Error' or @Level = 'Fatal'", 20, None, Some rangeStart, Some DateTime.UtcNow)

            return Render.events events
        })

/// Search events by a Seq filter expression, newest first. Time window defaults
/// to the last 24 hours; pass ISO-8601 UTC 'from'/'to' to override. Optionally
/// scope to a saved signal id.
let searchEvents (client: SeqClient) (envs: SeqEnvironments) (environment: string) (filter: string) (count: int) (from: string) (to_: string) (signal: string) : Task<string> =
    inEnvironment envs environment (fun env ->
        task {
            let count = if count <= 0 || count > 100 then 30 else count

            let rangeStart, rangeEnd = window from to_
            let! events = client.EventsAsync(env, filter, count, optional signal, Some rangeStart, Some rangeEnd)
            return Render.events events
        })

/// Full detail for a single event by its id.
let getEvent (client: SeqClient) (envs: SeqEnvironments) (environment: string) (id: string) : Task<string> =
    inEnvironment envs environment (fun env ->
        task {
            let! e = client.GetEventAsync(env, id)
            return Render.eventDetail e
        })

/// List saved signals as Id · Title lines, optionally filtered by title substring.
let listSignals (client: SeqClient) (envs: SeqEnvironments) (environment: string) (nameFilter: string) : Task<string> =
    inEnvironment envs environment (fun env ->
        task {
            let! signals = client.ListSignalsAsync env
            return Render.signals nameFilter signals
        })

/// List configured alerts as Id · Title lines, optionally filtered by title substring.
let listAlerts (client: SeqClient) (envs: SeqEnvironments) (environment: string) (nameFilter: string) : Task<string> =
    inEnvironment envs environment (fun env ->
        task {
            let! alerts = client.ListAlertsAsync env
            return Render.alerts nameFilter alerts
        })

/// Full detail for a single alert by its id.
let getAlert (client: SeqClient) (envs: SeqEnvironments) (environment: string) (id: string) : Task<string> =
    inEnvironment envs environment (fun env ->
        task {
            let! a = client.GetAlertAsync(env, id)
            return Render.alertDetail a
        })

/// Current firing state of alerts, derived from each alert's embedded Activity
/// (readable with a plain read key, unlike /api/alertstate which needs Project).
let alertState (client: SeqClient) (envs: SeqEnvironments) (environment: string) : Task<string> =
    inEnvironment envs environment (fun env ->
        task {
            let! alerts = client.ListAlertsAsync env
            return Render.alertState alerts
        })
