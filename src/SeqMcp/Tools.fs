namespace SeqMcp

open System.ComponentModel
open System.Runtime.InteropServices
open System.Threading.Tasks
open ModelContextProtocol.Server

/// MCP front-end: thin wrappers that expose Commands.* as discoverable tools.
/// The actual work and all defaults live in Commands.fs (shared with the CLI).
/// Every tool takes an optional `environment`; Commands resolves it (blank → the
/// configured default) against the registry injected here.
[<McpServerToolType>]
type SeqTools(client: SeqClient, envs: SeqConfig.SeqEnvironments) =

    /// Wrap a command in a catch-all so an exception becomes a readable tool result
    /// rather than a protocol error.
    let run (work: unit -> Task<string>) : Task<string> =
        task {
            try
                return! work ()
            with ex ->
                return sprintf "Error: %s" ex.Message
        }

    [<McpServerTool; Description("Run a Seq SQL query and return compact tabular results. Supports aggregates and grouping, e.g. \"select count(*) as Count from stream group by @Level\". Time window defaults to the last 24 hours; pass ISO-8601 UTC 'from'/'to' to override. Optionally scope to a saved signal id (from list_signals). Results are capped at 100 rows.")>]
    member _.SeqQuery
        (
            [<Description("Seq SQL query, e.g. 'select count(*) as Count from stream group by @Level'")>] sql: string,
            [<Description("Optional ISO-8601 UTC start of the time window. Defaults to 24h ago."); Optional; DefaultParameterValue(null: string)>] from: string,
            [<Description("Optional ISO-8601 UTC end of the time window. Defaults to now."); Optional; DefaultParameterValue(null: string)>] ``to``: string,
            [<Description("Optional saved signal id (e.g. 'signal-123') to scope the query to. From list_signals."); Optional; DefaultParameterValue(null: string)>] signal: string,
            [<Description("Which configured Seq environment to query (e.g. 'prod', 'local'). Defaults to the configured default."); Optional; DefaultParameterValue(null: string)>] environment: string
        ) : Task<string> =
        run (fun () -> Commands.query client envs environment sql from ``to`` signal)

    [<McpServerTool; Description("List the most recent Error and Fatal events (up to 20). Returns compact Id · Time · Level · Message lines, newest first; pass an Id to get_event for full detail. Defaults to the last 30 minutes.")>]
    member _.RecentErrors
        (
            [<Description("Look-back window in minutes. Defaults to 30."); Optional; DefaultParameterValue(30)>] minutes: int,
            [<Description("Which configured Seq environment to query (e.g. 'prod', 'local'). Defaults to the configured default."); Optional; DefaultParameterValue(null: string)>] environment: string
        ) : Task<string> =
        run (fun () -> Commands.recentErrors client envs environment minutes)

    [<McpServerTool; Description("Search log events with a Seq filter expression (e.g. \"@Exception like '%timeout%'\" or \"StatusCode = 500\"). Returns compact Id · Time · Level · Message lines, newest first; pass an Id to get_event for full detail. Optionally scope to a saved signal id (from list_signals). Time window defaults to the last 24 hours; pass ISO-8601 UTC 'from'/'to' to override.")>]
    member _.SearchEvents
        (
            [<Description("Seq filter expression, e.g. \"@Level = 'Warning' and Elapsed > 1000\"")>] filter: string,
            [<Description("Maximum number of events to return. Defaults to 30."); Optional; DefaultParameterValue(30)>] count: int,
            [<Description("Optional ISO-8601 UTC start of the time window. Defaults to 24h ago."); Optional; DefaultParameterValue(null: string)>] from: string,
            [<Description("Optional ISO-8601 UTC end of the time window. Defaults to now."); Optional; DefaultParameterValue(null: string)>] ``to``: string,
            [<Description("Optional saved signal id (e.g. 'signal-123') to scope the search to. From list_signals."); Optional; DefaultParameterValue(null: string)>] signal: string,
            [<Description("Which configured Seq environment to query (e.g. 'prod', 'local'). Defaults to the configured default."); Optional; DefaultParameterValue(null: string)>] environment: string
        ) : Task<string> =
        run (fun () -> Commands.searchEvents client envs environment filter count from ``to`` signal)

    [<McpServerTool; Description("Get full detail for a single event by its id (the Id field from recent_errors / search_events): rendered message, exception/stack trace, and all properties.")>]
    member _.GetEvent
        (
            [<Description("The event id, e.g. 'event-abc123...'")>] id: string,
            [<Description("Which configured Seq environment to query (e.g. 'prod', 'local'). Defaults to the configured default."); Optional; DefaultParameterValue(null: string)>] environment: string
        ) : Task<string> =
        run (fun () -> Commands.getEvent client envs environment id)

    [<McpServerTool; Description("List saved Seq signals (named, reusable filters) as Id · Title lines. Pass a name filter to narrow a large list; the returned Id can scope seq_query or search_events via their 'signal' parameter.")>]
    member _.ListSignals
        (
            [<Description("Optional case-insensitive substring to filter signal titles."); Optional; DefaultParameterValue(null: string)>] nameFilter: string,
            [<Description("Which configured Seq environment to query (e.g. 'prod', 'local'). Defaults to the configured default."); Optional; DefaultParameterValue(null: string)>] environment: string
        ) : Task<string> =
        run (fun () -> Commands.listSignals client envs environment nameFilter)

    [<McpServerTool; Description("List configured Seq alerts as Id · Title lines (with a [disabled] marker for disabled alerts). Pass a name filter to narrow a large list; the returned Id can be passed to get_alert for full detail.")>]
    member _.ListAlerts
        (
            [<Description("Optional case-insensitive substring to filter alert titles."); Optional; DefaultParameterValue(null: string)>] nameFilter: string,
            [<Description("Which configured Seq environment to query (e.g. 'prod', 'local'). Defaults to the configured default."); Optional; DefaultParameterValue(null: string)>] environment: string
        ) : Task<string> =
        run (fun () -> Commands.listAlerts client envs environment nameFilter)

    [<McpServerTool; Description("Get full detail for a single alert by its id (the Id from list_alerts): title, description, enabled/disabled, protected status, owner, condition (where/having/window/level), notification channels, and recent activity.")>]
    member _.GetAlert
        (
            [<Description("The alert id, e.g. 'alert-123'")>] id: string,
            [<Description("Which configured Seq environment to query (e.g. 'prod', 'local'). Defaults to the configured default."); Optional; DefaultParameterValue(null: string)>] environment: string
        ) : Task<string> =
        run (fun () -> Commands.getAlert client envs environment id)

    [<McpServerTool; Description("List Seq alerts that are currently firing as Id · Title · Status · Occurrences · Last check lines, derived from each alert's activity. Shows only alerts whose last evaluation triggered or that are suppressed after recently firing. Returns 'No alerts firing.' when none are active.")>]
    member _.AlertState
        (
            [<Description("Which configured Seq environment to query (e.g. 'prod', 'local'). Defaults to the configured default."); Optional; DefaultParameterValue(null: string)>] environment: string
        ) : Task<string> =
        run (fun () -> Commands.alertState client envs environment)

/// MCP write front-end, registered only when SEQ__ALLOWWRITES=true. Covers signals,
/// alerts, dashboards, saved queries and workspaces.
[<McpServerToolType>]
type SeqWriteTools(client: SeqClient, envs: SeqConfig.SeqEnvironments) =

    let run (work: unit -> Task<string>) : Task<string> =
        task {
            try
                return! work ()
            with ex ->
                return sprintf "Error: %s" ex.Message
        }

    [<McpServerTool(ReadOnly = true); Description("List signals, alerts, dashboards, saved queries or workspaces as Id · Title lines.")>]
    member _.ListEntities
        (
            [<Description("One of: signal, alert, dashboard, query, workspace.")>] kind: string,
            [<Description("Optional case-insensitive substring to filter titles."); Optional; DefaultParameterValue(null: string)>] nameFilter: string,
            [<Description("Which configured Seq environment to use. Defaults to the configured default."); Optional; DefaultParameterValue(null: string)>] environment: string
        ) : Task<string> =
        run (fun () -> Commands.listEntities client envs environment kind nameFilter)

    [<McpServerTool(ReadOnly = true); Description("Get the full JSON of one signal, alert, dashboard, saved query or workspace. Omit 'id' to get the template for a new one. Call this before create_entity or update_entity.")>]
    member _.GetEntity
        (
            [<Description("One of: signal, alert, dashboard, query, workspace.")>] kind: string,
            [<Description("Entity id, e.g. 'signal-123'. Omit for the new-entity template."); Optional; DefaultParameterValue(null: string)>] id: string,
            [<Description("Which configured Seq environment to use. Defaults to the configured default."); Optional; DefaultParameterValue(null: string)>] environment: string
        ) : Task<string> =
        run (fun () -> Commands.getEntity client envs environment kind id)

    [<McpServerTool(Destructive = false); Description("Create a signal, alert, dashboard, saved query or workspace from JSON. Start from get_entity with no id. Set OwnerId to null to share it, which is required when the server uses an API key.")>]
    member _.CreateEntity
        (
            [<Description("One of: signal, alert, dashboard, query, workspace.")>] kind: string,
            [<Description("The entity as a JSON object.")>] json: string,
            [<Description("Which configured Seq environment to change. Defaults to the configured default."); Optional; DefaultParameterValue(null: string)>] environment: string
        ) : Task<string> =
        run (fun () -> Commands.createEntity client envs environment kind json)

    [<McpServerTool(Destructive = true); Description("Replace a signal, alert, dashboard, saved query or workspace. Send the complete JSON from get_entity with your changes; omitted fields are reset.")>]
    member _.UpdateEntity
        (
            [<Description("One of: signal, alert, dashboard, query, workspace.")>] kind: string,
            [<Description("Entity id, e.g. 'signal-123'.")>] id: string,
            [<Description("The complete entity as a JSON object.")>] json: string,
            [<Description("Which configured Seq environment to change. Defaults to the configured default."); Optional; DefaultParameterValue(null: string)>] environment: string
        ) : Task<string> =
        run (fun () -> Commands.updateEntity client envs environment kind id json)

    [<McpServerTool(Destructive = true); Description("Permanently delete a signal, alert, dashboard, saved query or workspace.")>]
    member _.DeleteEntity
        (
            [<Description("One of: signal, alert, dashboard, query, workspace.")>] kind: string,
            [<Description("Entity id, e.g. 'signal-123'.")>] id: string,
            [<Description("Which configured Seq environment to change. Defaults to the configured default."); Optional; DefaultParameterValue(null: string)>] environment: string
        ) : Task<string> =
        run (fun () -> Commands.deleteEntity client envs environment kind id)

    [<McpServerTool(Destructive = true); Description("Enable or disable an alert without changing the rest of it.")>]
    member _.SetAlertEnabled
        (
            [<Description("The alert id, e.g. 'alert-123'.")>] id: string,
            [<Description("true to enable, false to disable.")>] enabled: bool,
            [<Description("Which configured Seq environment to change. Defaults to the configured default."); Optional; DefaultParameterValue(null: string)>] environment: string
        ) : Task<string> =
        run (fun () -> Commands.setAlertEnabled client envs environment id enabled)
